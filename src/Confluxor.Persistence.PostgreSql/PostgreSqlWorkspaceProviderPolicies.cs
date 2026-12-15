using System.Collections.Immutable;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IWorkspaceProviderPolicies
{
    public Task<WorkspaceProviderPolicyResult> ReadWorkspaceProviderPolicyAsync(Guid workspace, Guid actor,
        Func<bool> current, CancellationToken token) =>
        UseAsync<WorkspaceProviderPolicyResult>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var db = new Session(connection, transaction);
            await db.ExecuteAsync("SET TRANSACTION READ ONLY", ct);
            await CheckSchedulingFormatAsync(db, false, ct);
            if (!current() || !await IsProviderPolicyAdminAsync(db, workspace, actor, ct))
                return new(404);
            var policy = await ReadProviderPolicyAsync(db, workspace, ct);
            return current() ? new(200, policy) : new(404);
        }, token);

    public Task<WorkspaceProviderPolicyResult> SetWorkspaceProviderPolicyAsync(Guid workspace, Guid actor, Guid deployment,
        string grantRevision, string installationRevision, ImmutableArray<string> installationProviders,
        WorkspaceProviderChange change, Func<bool> current, CancellationToken token) =>
        UseAsync<WorkspaceProviderPolicyResult>(async (connection, markCommitting, ct) =>
        {
            if (workspace == Guid.Empty || actor == Guid.Empty || deployment == Guid.Empty || change.Operation == Guid.Empty ||
                change.ExpectedRevision is < 0 or long.MaxValue || !WorkspaceProviderPolicy.ValidProviders(change.AllowedProviderRefs) ||
                change.RoutingLimit?.Valid == false ||
                change.PreserveProviderEligibility && (change.SubscriptionInputLimitOverrides.IsDefault || change.RoutingLimit is not null) ||
                !change.SubscriptionInputLimitOverrides.IsDefault && !WorkspaceSubscriptionInputLimit.ValidOverrides(change.SubscriptionInputLimitOverrides) ||
                !WorkspaceSubscriptionInputLimit.ValidOverrides(change.InstallationSubscriptionInputCeilings) ||
                !WorkspaceProviderPolicy.ValidRevision(change.ExpectedInstallationRevision) ||
                !WorkspaceProviderPolicy.ValidRevision(installationRevision) || !WorkspaceProviderPolicy.ValidRevision(grantRevision))
                throw new ArgumentException("Invalid delegated provider policy mutation.");
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            // The same lock serializes membership changes, admission, claims and dispatch.
            await CheckSchedulingFormatAsync(db, true, ct);
            var now = await DirectoryClockAsync(db, ct);
            var allowed = change.AllowedProviderRefs.Order(StringComparer.Ordinal).ToImmutableArray();
            var overrides = change.SubscriptionInputLimitOverrides.IsDefault ? default :
                change.SubscriptionInputLimitOverrides.OrderBy(item => item.Provider, StringComparer.Ordinal).ToImmutableArray();
            var routing = change.RoutingLimit is { } requested
                ? requested with
                {
                    ModelRevisionRefs = requested.ModelRevisionRefs.Order(StringComparer.Ordinal).ToImmutableArray(),
                    FundingClasses = requested.FundingClasses.Order(StringComparer.Ordinal).ToImmutableArray()
                } : null;
            if (!current() || !await IsProviderPolicyAdminAsync(db, workspace, actor, ct))
                return await Finish(404, GovernanceOutcome.Denied);
            var replay = await ReadProviderPolicyEventAsync(db, workspace, change.Operation, ct);
            if (replay is { } prior)
                return prior.Actor == actor && prior.Deployment == deployment &&
                    prior.Policy.Revision == change.ExpectedRevision + 1 &&
                    prior.Policy.InstallationRevision == change.ExpectedInstallationRevision &&
                    (change.PreserveProviderEligibility
                        ? prior.SubscriptionInput?.PreservedProviderRefs is { } priorRefs && priorRefs.SequenceEqual(allowed)
                        : prior.SubscriptionInput?.PreservedProviderRefs is null && prior.Policy.AllowedProviderRefs.SequenceEqual(allowed)) &&
                    (overrides.IsDefault ? prior.SubscriptionInput?.Explicit != true :
                        prior.SubscriptionInput is { Explicit: true } priorInput && priorInput.Overrides.SequenceEqual(overrides)) &&
                    (routing is null ? !prior.ExplicitLimit : prior.ExplicitLimit &&
                        prior.Policy.RoutingLimit is { } old && old.MaximumFallbacks == routing.MaximumFallbacks &&
                        old.ModelRevisionRefs.SequenceEqual(routing.ModelRevisionRefs) && old.FundingClasses.SequenceEqual(routing.FundingClasses))
                    ? await Finish(200, GovernanceOutcome.Replayed, prior.Policy)
                    : await Finish(409, GovernanceOutcome.Conflict);
            var existing = await ReadProviderPolicyAsync(db, workspace, ct);
            if (change.ExpectedInstallationRevision != installationRevision || (existing?.Revision ?? 0) != change.ExpectedRevision)
                return await Finish(409, GovernanceOutcome.Conflict);
            var inheritsEligibility = change.PreserveProviderEligibility && existing is not { InheritsProviderEligibility: false };
            var currentEligible = existing is { InheritsProviderEligibility: false }
                ? installationProviders.Intersect(existing.AllowedProviderRefs, StringComparer.Ordinal) : installationProviders;
            if (change.PreserveProviderEligibility && !allowed.SequenceEqual(currentEligible.Order(StringComparer.Ordinal)))
                return await Finish(409, GovernanceOutcome.Conflict);
            if (allowed.Any(provider => !installationProviders.Contains(provider, StringComparer.Ordinal)) ||
                !overrides.IsDefault && overrides.Any(item => !allowed.Contains(item.Provider, StringComparer.Ordinal) ||
                    !change.InstallationSubscriptionInputCeilings.Any(ceiling => ceiling.Provider == item.Provider && item.Limits.Within(ceiling.Limits))) ||
                routing is not null && routing.ModelRevisionRefs.Any(reference =>
                    !change.InstallationModels.Any(model => model.Reference == reference && allowed.Contains(model.Provider, StringComparer.Ordinal))))
                return await Finish(422, GovernanceOutcome.Denied);
            if (!overrides.IsDefaultOrEmpty)
            {
                var currentCeilings = await ReadInputCeilings(db, deployment, ct);
                if (overrides.Any(item => currentCeilings.Ceilings.Any(ceiling =>
                    ceiling.Provider == item.Provider && !item.Limits.Within(ceiling.Limits))))
                    return await Finish(422, GovernanceOutcome.Denied);
            }
            var selected = new WorkspaceProviderPolicy(workspace, checked(change.ExpectedRevision + 1),
                change.Operation, inheritsEligibility ? [] : change.PreserveProviderEligibility ? existing!.AllowedProviderRefs : allowed,
                installationRevision)
            {
                RoutingLimit = routing ?? existing?.RoutingLimit,
                InheritsProviderEligibility = inheritsEligibility,
                SubscriptionInputLimitOverrides = overrides.IsDefault ? existing?.SubscriptionInputLimitOverrides ?? [] : overrides
            };
            if (!overrides.IsDefault || !selected.SubscriptionInputLimitOverrides.IsEmpty || inheritsEligibility)
            {
                var payload = new WorkspaceSubscriptionInputEvent(selected.SubscriptionInputLimitOverrides, !overrides.IsDefault,
                    change.PreserveProviderEligibility ? allowed : null);
                await RequireOneAsync(db, """
                    INSERT INTO orchestration.workspace_provider_policy_events
                        (workspace_id,revision,operation_id,actor_id,deployment_id,grant_revision,installation_revision,allowed_providers,recorded_at,
                         subscription_input_limits,inherits_provider_eligibility)
                    VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11)
                    """, ct, Uuid(workspace), Big(selected.Revision), Uuid(change.Operation), Uuid(actor), Uuid(deployment),
                    Text(grantRevision), Text(installationRevision), ProviderRefs(selected.AllowedProviderRefs), Time(now),
                    Param(NpgsqlDbType.Jsonb, JsonSerializer.Serialize(payload, WorkspaceSubscriptionInputJson.Default.WorkspaceSubscriptionInputEvent)), Bool(inheritsEligibility));
            }
            else await RequireOneAsync(db, """
                INSERT INTO orchestration.workspace_provider_policy_events
                    (workspace_id,revision,operation_id,actor_id,deployment_id,grant_revision,installation_revision,allowed_providers,recorded_at)
                VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9)
                """, ct, Uuid(workspace), Big(selected.Revision), Uuid(change.Operation), Uuid(actor), Uuid(deployment),
                Text(grantRevision), Text(installationRevision), ProviderRefs(selected.AllowedProviderRefs), Time(now));
            if (selected.RoutingLimit is { } limit)
                await RequireOneAsync(db, """
                    INSERT INTO orchestration.workspace_routing_policy_limits
                        (workspace_id,revision,model_refs,maximum_fallbacks,explicit_limit,funding_classes)
                    VALUES ($1,$2,$3,$4,$5,$6)
                    """, ct, Uuid(workspace), Big(selected.Revision), ProviderRefs(limit.ModelRevisionRefs),
                    Int(limit.MaximumFallbacks), Bool(routing is not null), ProviderRefs(limit.FundingClasses));
            await AdvanceSchedulingVersionAsync(db, now, ct);
            return await Finish(200, GovernanceOutcome.Changed, selected);

            async Task<WorkspaceProviderPolicyResult> Finish(int status, GovernanceOutcome outcome, WorkspaceProviderPolicy? policy = null)
            {
                var canonical = FormattableString.Invariant(
                    $"workspace-provider-policy-v1\n{workspace:D}\n{change.Operation:D}\n{change.ExpectedRevision}\n{change.ExpectedInstallationRevision}\n{string.Join('\n', allowed)}");
                if (routing is not null)
                    canonical += FormattableString.Invariant($"\nmodel-revisions-v1\n{routing.MaximumFallbacks}\n{string.Join(',', routing.FundingClasses)}\n{string.Join('\n', routing.ModelRevisionRefs)}");
                if (!overrides.IsDefault)
                    canonical += $"\nsubscription-input-limits-v1\n{(change.PreserveProviderEligibility ? "preserve" : "replace")}\n" +
                        string.Join('\n', overrides.Select(item =>
                            FormattableString.Invariant($"{item.Provider},{item.MaximumWords},{item.MaximumSerializedBytes}")));
                var artifact = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
                var decision = new GovernanceAttribution(GovernanceRule.RouteScope, outcome, change.Operation, actor,
                    artifact, grantRevision, Deployment: deployment) { Workspace = status == 404 ? null : workspace };
                Task Append(Session session, GovernanceAttribution attribution) => AppendOperationalEventsAsync(session,
                    [SecurityEvent(attribution.Outcome is GovernanceOutcome.Changed or GovernanceOutcome.Replayed
                        ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorizationDenied,
                        null, null, null, null, null, now) with { Governance = attribution }], ct);
                await Append(db, decision);
                if (status != 404 && !current())
                {
                    await transaction.RollbackAsync(ct);
                    await using var denial = await connection.BeginTransactionAsync(ct);
                    await Append(new Session(connection, denial), decision with { Outcome = GovernanceOutcome.Denied, Workspace = null });
                    ct.ThrowIfCancellationRequested();
                    markCommitting();
                    await denial.CommitAsync(ct);
                    return new(404);
                }
                ct.ThrowIfCancellationRequested();
                markCommitting();
                await transaction.CommitAsync(ct);
                return new(status, policy);
            }
        }, token);

    private static async Task<bool> IsProviderPolicyAdminAsync(Session db, Guid workspace, Guid actor, CancellationToken token) =>
        await CurrentMembershipAsync(db, workspace, actor, token) is
            { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator };

    private static NpgsqlParameter ProviderRefs(IEnumerable<string> providers) =>
        Param(NpgsqlDbType.Array | NpgsqlDbType.Text, providers.ToArray());

    private sealed record WorkspaceSubscriptionInputEvent(ImmutableArray<WorkspaceSubscriptionInputLimit> Overrides,
        bool Explicit, ImmutableArray<string>? PreservedProviderRefs);

    [JsonSerializable(typeof(WorkspaceSubscriptionInputEvent))]
    private sealed partial class WorkspaceSubscriptionInputJson : JsonSerializerContext;

    private const string ProviderPolicyColumns =
        "p.workspace_id,p.revision,p.operation_id,p.allowed_providers,p.installation_revision,r.model_refs,r.maximum_fallbacks,r.funding_classes," +
        "to_jsonb(p)->>'subscription_input_limits',COALESCE((to_jsonb(p)->>'inherits_provider_eligibility')::boolean,false)";

    private static WorkspaceSubscriptionInputEvent? ReadSubscriptionInputEvent(NpgsqlDataReader reader) => reader.IsDBNull(8)
        ? null : JsonSerializer.Deserialize(reader.GetString(8), WorkspaceSubscriptionInputJson.Default.WorkspaceSubscriptionInputEvent)
            ?? throw new InvalidOperationException("Invalid workspace subscription input policy.");
    private const string ProviderPolicyTables = "orchestration.workspace_provider_policy_events p " +
        "LEFT JOIN orchestration.workspace_routing_policy_limits r USING (workspace_id,revision)";

    private static WorkspaceProviderPolicy ReadProviderPolicy(NpgsqlDataReader reader)
    {
        var policy = new WorkspaceProviderPolicy(reader.GetGuid(0), reader.GetInt64(1), reader.GetGuid(2),
            reader.GetFieldValue<string[]>(3).ToImmutableArray(), reader.GetString(4))
        {
            RoutingLimit = reader.IsDBNull(5) ? null : new(reader.GetFieldValue<string[]>(5).ToImmutableArray(), reader.GetInt32(6), reader.GetFieldValue<string[]>(7).ToImmutableArray()),
            SubscriptionInputLimitOverrides = ReadSubscriptionInputEvent(reader)?.Overrides ?? [],
            InheritsProviderEligibility = reader.GetBoolean(9)
        };
        return policy.Valid ? policy : throw new InvalidOperationException("Invalid workspace provider policy.");
    }

    private static async Task<WorkspaceProviderPolicy?> ReadProviderPolicyAsync(Session db, Guid workspace,
        CancellationToken token)
    {
        using var command = db.Command($"SELECT {ProviderPolicyColumns} FROM {ProviderPolicyTables} " +
            "WHERE p.workspace_id=$1 ORDER BY p.revision DESC LIMIT 1", Uuid(workspace));
        await using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token) ? ReadProviderPolicy(reader) : null;
    }

    private static async Task<(WorkspaceProviderPolicy Policy, Guid Actor, Guid Deployment, bool ExplicitLimit, WorkspaceSubscriptionInputEvent? SubscriptionInput)?> ReadProviderPolicyEventAsync(
        Session db, Guid workspace, Guid operation, CancellationToken token)
    {
        using var command = db.Command($"SELECT {ProviderPolicyColumns},p.actor_id,p.deployment_id,COALESCE(r.explicit_limit,false) FROM {ProviderPolicyTables} " +
            "WHERE p.workspace_id=$1 AND p.operation_id=$2", Uuid(workspace), Uuid(operation));
        await using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token) ? (ReadProviderPolicy(reader), reader.GetGuid(10), reader.GetGuid(11), reader.GetBoolean(12), ReadSubscriptionInputEvent(reader)) : null;
    }

    private static async Task<ImmutableArray<WorkspaceProviderPolicy>> ReadProviderPoliciesAsync(Session db,
        Guid[] workspaces, CancellationToken token)
    {
        if (workspaces.Length == 0) return [];
        using var command = db.Command($"""
            SELECT DISTINCT ON (p.workspace_id) {ProviderPolicyColumns}
            FROM {ProviderPolicyTables} WHERE p.workspace_id=ANY($1)
            ORDER BY p.workspace_id, p.revision DESC
            """, Ids(workspaces));
        await using var reader = await command.ExecuteReaderAsync(token);
        var policies = ImmutableArray.CreateBuilder<WorkspaceProviderPolicy>();
        while (await reader.ReadAsync(token)) policies.Add(ReadProviderPolicy(reader));
        return policies.ToImmutable();
    }
}
