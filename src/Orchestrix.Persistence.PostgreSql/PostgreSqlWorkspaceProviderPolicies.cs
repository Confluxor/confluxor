using System.Collections.Immutable;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using NpgsqlTypes;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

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
                !WorkspaceProviderPolicy.ValidRevision(change.ExpectedInstallationRevision) ||
                !WorkspaceProviderPolicy.ValidRevision(installationRevision) || !WorkspaceProviderPolicy.ValidRevision(grantRevision))
                throw new ArgumentException("Invalid delegated provider policy mutation.");
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            // The same lock serializes membership changes, admission, claims and dispatch.
            await CheckSchedulingFormatAsync(db, true, ct);
            var now = await DirectoryClockAsync(db, ct);
            var allowed = change.AllowedProviderRefs.Order(StringComparer.Ordinal).ToImmutableArray();
            if (!current() || !await IsProviderPolicyAdminAsync(db, workspace, actor, ct))
                return await Finish(404, GovernanceOutcome.Denied);
            var replay = await ReadProviderPolicyEventAsync(db, workspace, change.Operation, ct);
            if (replay is { } prior)
                return prior.Actor == actor && prior.Deployment == deployment &&
                    prior.Policy.Revision == change.ExpectedRevision + 1 &&
                    prior.Policy.InstallationRevision == change.ExpectedInstallationRevision &&
                    prior.Policy.AllowedProviderRefs.SequenceEqual(allowed)
                    ? await Finish(200, GovernanceOutcome.Replayed, prior.Policy)
                    : await Finish(409, GovernanceOutcome.Conflict);
            var existing = await ReadProviderPolicyAsync(db, workspace, ct);
            if (change.ExpectedInstallationRevision != installationRevision || (existing?.Revision ?? 0) != change.ExpectedRevision)
                return await Finish(409, GovernanceOutcome.Conflict);
            if (allowed.Any(provider => !installationProviders.Contains(provider, StringComparer.Ordinal)))
                return await Finish(422, GovernanceOutcome.Denied);
            var selected = new WorkspaceProviderPolicy(workspace, checked(change.ExpectedRevision + 1),
                change.Operation, allowed, installationRevision);
            await RequireOneAsync(db, """
                INSERT INTO orchestration.workspace_provider_policy_events
                    (workspace_id,revision,operation_id,actor_id,deployment_id,grant_revision,installation_revision,allowed_providers,recorded_at)
                VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9)
                """, ct, Uuid(workspace), Big(selected.Revision), Uuid(change.Operation), Uuid(actor), Uuid(deployment),
                Text(grantRevision), Text(installationRevision), ProviderRefs(allowed), Time(now));
            await AdvanceSchedulingVersionAsync(db, now, ct);
            return await Finish(200, GovernanceOutcome.Changed, selected);

            async Task<WorkspaceProviderPolicyResult> Finish(int status, GovernanceOutcome outcome, WorkspaceProviderPolicy? policy = null)
            {
                var artifact = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
                    $"workspace-provider-policy-v1\n{workspace:D}\n{change.Operation:D}\n{change.ExpectedRevision}\n{change.ExpectedInstallationRevision}\n{string.Join('\n', allowed)}"))));
                await AppendOperationalEventsAsync(db, [SecurityEvent(status == 200 ? SecurityDecision.AuthorityAllowed :
                    SecurityDecision.AuthorizationDenied, null, null, null, null, null, now) with
                {
                    Governance = new(GovernanceRule.RouteScope, outcome, change.Operation, actor, artifact, grantRevision,
                        Deployment: deployment) { Workspace = status == 404 ? null : workspace }
                }], ct);
                // Either the mutation and its decision commit together, or withdrawal rolls both back.
                if (status != 404 && !current()) return new(404);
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

    private const string ProviderPolicyColumns =
        "workspace_id,revision,operation_id,allowed_providers,installation_revision";

    private static WorkspaceProviderPolicy ReadProviderPolicy(NpgsqlDataReader reader)
    {
        var policy = new WorkspaceProviderPolicy(reader.GetGuid(0), reader.GetInt64(1), reader.GetGuid(2),
            reader.GetFieldValue<string[]>(3).ToImmutableArray(), reader.GetString(4));
        return policy.Valid ? policy : throw new InvalidOperationException("Invalid workspace provider policy.");
    }

    private static async Task<WorkspaceProviderPolicy?> ReadProviderPolicyAsync(Session db, Guid workspace,
        CancellationToken token)
    {
        using var command = db.Command($"SELECT {ProviderPolicyColumns} FROM orchestration.workspace_provider_policy_events " +
            "WHERE workspace_id=$1 ORDER BY revision DESC LIMIT 1", Uuid(workspace));
        await using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token) ? ReadProviderPolicy(reader) : null;
    }

    private static async Task<(WorkspaceProviderPolicy Policy, Guid Actor, Guid Deployment)?> ReadProviderPolicyEventAsync(
        Session db, Guid workspace, Guid operation, CancellationToken token)
    {
        using var command = db.Command($"SELECT {ProviderPolicyColumns},actor_id,deployment_id FROM orchestration.workspace_provider_policy_events " +
            "WHERE workspace_id=$1 AND operation_id=$2", Uuid(workspace), Uuid(operation));
        await using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token) ? (ReadProviderPolicy(reader), reader.GetGuid(5), reader.GetGuid(6)) : null;
    }

    private static async Task<ImmutableArray<WorkspaceProviderPolicy>> ReadProviderPoliciesAsync(Session db,
        Guid[] workspaces, CancellationToken token)
    {
        if (workspaces.Length == 0) return [];
        using var command = db.Command($"""
            SELECT DISTINCT ON (workspace_id) {ProviderPolicyColumns}
            FROM orchestration.workspace_provider_policy_events WHERE workspace_id=ANY($1)
            ORDER BY workspace_id, revision DESC
            """, Ids(workspaces));
        await using var reader = await command.ExecuteReaderAsync(token);
        var policies = ImmutableArray.CreateBuilder<WorkspaceProviderPolicy>();
        while (await reader.ReadAsync(token)) policies.Add(ReadProviderPolicy(reader));
        return policies.ToImmutable();
    }
}
