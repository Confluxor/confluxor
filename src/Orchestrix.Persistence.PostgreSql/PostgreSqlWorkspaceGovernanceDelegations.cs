using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IWorkspaceGovernanceDelegations
{
    public Task<WorkspaceGovernanceAdministration?> ReadGovernanceDelegationAsync(Guid workspace, Guid actor, Guid principal,
        Guid rule, Func<bool> current, CancellationToken token) =>
        ReadAsync<WorkspaceGovernanceAdministration?>(async (db, ct) =>
        {
            if (!current() || !await IsGovernanceDelegationAdminAsync(db, workspace, actor, principal, ct) ||
                await GovernanceBindingAsync(db, workspace, rule, ct) is not { } policy) return null;
            var read = await LookupGovernanceGrantAsync(db, workspace, principal, rule, null, ct);
            return current() ? new(policy, read?.Grant) : null;
        }, token);

    public Task<WorkspaceGovernanceChangeResult> ChangeGovernanceDelegationAsync(Guid deployment, Guid workspace, Guid actor,
        Guid principal, Guid rule, Guid activation, string activationRevision, DateTimeOffset? outerExpiry,
        WorkspaceGovernanceChange change, Func<bool> current, CancellationToken token)
    {
        var command = change.Authority;
        if (deployment == Guid.Empty || workspace == Guid.Empty || actor == Guid.Empty || principal == Guid.Empty || actor == principal ||
            rule == Guid.Empty || activation == Guid.Empty || !command.Valid || !WorkspaceNamePolicy.IsDigest(activationRevision) ||
            !WorkspaceNamePolicy.IsDigest(change.PolicyDigest) || change.PolicyVersion is < 1 or > 1024 ||
            command.Active && command.ExpiresAt is null) return Task.FromResult(new WorkspaceGovernanceChangeResult(400));
        var seal = HashPersonal(FormattableString.Invariant(
            $"workspace-governance-read-v1/{deployment:N}/{workspace:N}/{rule:N}/{change.PolicyVersion}/{change.PolicyDigest}/{principal:N}/{actor:N}/{activation:N}/{command.Operation:N}/{command.ExpectedRevision}/{command.ExpectedGrantRevision}/{command.Active}/{command.ExpiresAt?.UtcTicks}"));
        return UseAsync<WorkspaceGovernanceChangeResult>(async (connection, committing, ct) =>
        {
            await using var tx = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, tx);
            await CheckSchedulingFormatAsync(db, true, ct);
            var now = await DirectoryClockAsync(db, ct);
            var issuer = current() && await IsDelegableWorkspaceAsync(db, workspace, ct)
                ? await CurrentMembershipAsync(db, workspace, actor, ct) : null;
            var recipient = issuer is not null ? await CurrentMembershipAsync(db, workspace, principal, ct) : null;
            if (issuer is not { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator } ||
                recipient is not { Status: MembershipStatus.Active } || outerExpiry <= now || !current())
                return await Finish(404, GovernanceOutcome.Denied);
            if (command.ExpectedGrantRevision != activationRevision)
                return await Finish(409, GovernanceOutcome.Conflict);
            var policy = await GovernanceBindingAsync(db, workspace, rule, ct);
            if (policy is null || policy.PolicyVersion != change.PolicyVersion || policy.PolicyDigest != change.PolicyDigest)
                return await Finish(409, GovernanceOutcome.Conflict);
            var prior = await LookupGovernanceGrantAsync(db, workspace, principal, rule, command.Operation, ct);
            if (prior is { } previous)
                return previous.Digest == seal && previous.Grant.Authority.Activation == activation &&
                    previous.Grant.Authority.IssuerMembershipRevision == issuer.Revision &&
                    previous.Grant.Authority.RecipientMembershipRevision == recipient.Revision
                    ? await Finish(200, GovernanceOutcome.Replayed, previous.Grant with { Binding = policy })
                    : await Finish(409, GovernanceOutcome.Conflict);
            var latest = await LookupGovernanceGrantAsync(db, workspace, principal, rule, null, ct);
            if ((latest?.Grant.Authority.Revision ?? 0) != command.ExpectedRevision ||
                !command.Active && latest?.Grant.Authority.Active != true ||
                await db.ScalarAsync("SELECT EXISTS(SELECT FROM orchestration.workspace_governance_delegations WHERE workspace_id=$1 AND operation_id=$2)",
                    ct, Uuid(workspace), Uuid(command.Operation)) is true)
                return await Finish(409, GovernanceOutcome.Conflict);
            if (command.ExpiresAt is { } expiry && (expiry <= now || expiry > now.AddDays(30) ||
                    outerExpiry is { } outer && expiry > outer || policy.BaselineUntil is { } until && expiry > until))
                return await Finish(422, GovernanceOutcome.Denied);
            var authority = new WorkspaceProviderDelegation(deployment, workspace, principal, actor, command.ExpectedRevision + 1,
                command.Operation, activation, issuer.Revision, recipient.Revision, command.Active, command.ExpiresAt);
            await RequireOneAsync(db, """
                INSERT INTO orchestration.workspace_governance_delegations
                    (deployment_id,workspace_id,principal_id,rule_id,policy_version,policy_digest,actor_id,revision,
                    operation_id,activation_id,issuer_revision,recipient_revision,active,expires_at,command_digest)
                VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15)
                """, ct, Uuid(deployment), Uuid(workspace), Uuid(principal), Uuid(rule), Int(policy.PolicyVersion), Text(policy.PolicyDigest),
                Uuid(actor), Big(authority.Revision), Uuid(command.Operation), Uuid(activation), Big(issuer.Revision), Big(recipient.Revision),
                Bool(command.Active), Time(command.ExpiresAt), Text(seal));
            await AdvanceSchedulingVersionAsync(db, now, ct);
            return await Finish(201, GovernanceOutcome.Changed, new(authority, policy));

            async Task<WorkspaceGovernanceChangeResult> Finish(int status, GovernanceOutcome outcome, WorkspaceGovernanceGrant? grant = null)
            {
                var decision = new GovernanceAttribution(GovernanceRule.OperationalMonitoring, outcome, command.Operation, actor,
                    seal, activationRevision, Deployment: deployment) { Workspace = status != 404 ? workspace : null, Recipient = grant?.Authority.Principal };
                Task Append(Session session, GovernanceAttribution item) =>
                    AppendOperationalEventsAsync(session, [SecurityEvent(item.Outcome is GovernanceOutcome.Replayed or GovernanceOutcome.Changed
                        ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorizationDenied, null, null, null, null, null, now)
                        with { Governance = item }], ct);
                await Append(db, decision);
                if (status != 404 && !current())
                {
                    await tx.RollbackAsync(ct);
                    await using var denial = await connection.BeginTransactionAsync(ct);
                    await Append(new Session(connection, denial), decision with { Outcome = GovernanceOutcome.Denied, Workspace = null, Recipient = null });
                    committing();
                    await denial.CommitAsync(ct);
                    return new(404);
                }
                committing();
                await tx.CommitAsync(ct);
                return new(status, grant);
            }
        }, token);
    }

    public Task<WorkspaceGovernanceEvidence?> ReadGovernanceEvidenceAsync(Guid workspace, Guid principal, Guid rule, int policyVersion,
        Func<WorkspaceGovernanceGrant, bool> current, CancellationToken token) =>
        ReadAsync<WorkspaceGovernanceEvidence?>(async (db, ct) =>
        {
            var row = await LookupGovernanceGrantAsync(db, workspace, principal, rule, null, ct);
            if (row?.Grant is not { Authority.Active: true } grant || grant.Binding.PolicyVersion != policyVersion ||
                !current(grant) || !await IsDelegableWorkspaceAsync(db, workspace, ct) || !await MatchesDelegationMembersAsync(db, grant.Authority, ct) ||
                await GovernanceBindingAsync(db, workspace, rule, ct) is not { } binding ||
                !SameGovernanceBinding(grant.Binding, binding) || !binding.Current(await DirectoryClockAsync(db, ct))) return null;
            var evidence = await GovernanceEvidenceAsync(db, workspace, rule, policyVersion, ct);
            return current(grant) ? new(grant with { Binding = binding }, evidence) : null;
        }, token);

    private static async Task<bool> IsGovernanceDelegationAdminAsync(Session db, Guid workspace, Guid actor, Guid principal, CancellationToken ct) =>
        actor != principal && await IsDelegableWorkspaceAsync(db, workspace, ct) && await IsProviderPolicyAdminAsync(db, workspace, actor, ct) &&
        await CurrentMembershipAsync(db, workspace, principal, ct) is { Status: MembershipStatus.Active };

    private static bool SameGovernanceBinding(WorkspaceGovernanceBinding stored, WorkspaceGovernanceBinding live) =>
        stored.Rule == live.Rule && stored.PolicyVersion == live.PolicyVersion && stored.PolicyDigest == live.PolicyDigest;

    private static async Task<WorkspaceGovernanceBinding?> GovernanceBindingAsync(Session db, Guid workspace, Guid rule, CancellationToken ct)
    {
        var sql = await db.ScalarAsync("""
            SELECT CASE WHEN policy->>'rule'=rule_id::text AND policy->>'version'=version::text THEN policy::text END
            FROM observability.incident_policies WHERE workspace_id=$1 AND rule_id=$2 ORDER BY version DESC LIMIT 1
            """, ct, Uuid(workspace), Uuid(rule));
        if (sql is not string raw) return null;
        var policy = JsonSerializer.Deserialize(raw, IncidentPolicyJson.Default.OperationalRule);
        return policy is { RequiresInstanceGrant: false } && policy.Rule == rule
            ? new(rule, policy.Version, PolicySeal(JsonSerializer.Serialize(policy, IncidentPolicyJson.Default.OperationalRule)), policy.Baseline?.ValidUntil) : null;
    }

    private static async Task<ImmutableArray<WorkspaceGovernanceEntry>> GovernanceEvidenceAsync(Session db, Guid workspace, Guid rule,
        int policyVersion, CancellationToken ct, bool holdRows = false)
    {
        using var query = db.Command("""
            SELECT revision, transition, severity, recorded_at
            FROM observability.incident_transitions WHERE workspace_id=$1 AND rule_id=$2 AND policy_version=$3
            ORDER BY revision DESC LIMIT 25
            """ + (holdRows ? " FOR SHARE" : ""), Uuid(workspace), Uuid(rule), Int(policyVersion));
        await using var reader = await query.ExecuteReaderAsync(ct);
        var entries = ImmutableArray.CreateBuilder<WorkspaceGovernanceEntry>();
        while (await reader.ReadAsync(ct)) entries.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetInt16(2),
            reader.GetFieldValue<DateTimeOffset>(3)));
        return entries.ToImmutable();
    }

    private static async Task<SchedulingStatus> ValidateGovernanceDelegationAsync(Session db, Guid actor,
        WorkspaceProjection.GovernanceDelegation selection, CancellationToken ct)
    {
        if (!await IsGovernanceDelegationAdminAsync(db, selection.Workspace, actor, selection.Principal, ct) ||
            await GovernanceBindingAsync(db, selection.Workspace, selection.Binding.Rule, ct) != selection.Binding)
            return SchedulingStatus.Denied;
        var grant = selection.Grant?.Authority;
        if (selection.Receipt && grant?.Actor != actor) return SchedulingStatus.Denied;
        var stored = await LookupGovernanceGrantAsync(db, selection.Workspace, selection.Principal, selection.Binding.Rule,
            selection.Receipt ? grant?.Operation : null, ct);
        return stored?.Grant.Authority == grant ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
    }

    private static async Task<SchedulingStatus> ValidateDelegatedGovernanceReadAsync(Session db, Guid actor,
        WorkspaceGovernanceEvidence evidence, CancellationToken ct)
    {
        var authority = evidence.Grant.Authority;
        var binding = evidence.Grant.Binding;
        if (authority.Principal != actor || !authority.Active || !await IsDelegableWorkspaceAsync(db, authority.Workspace, ct) ||
            !await MatchesDelegationMembersAsync(db, authority, ct)) return SchedulingStatus.Denied;
        // Incident writers serialize this same rule while membership and policy edits take the scheduler writer first.
        await db.ScalarAsync("SELECT pg_advisory_xact_lock_shared(hashtextextended($1::text || $2::text,42))", ct,
            Uuid(authority.Workspace), Uuid(binding.Rule));
        var latest = await LookupGovernanceGrantAsync(db, authority.Workspace, actor, binding.Rule, null, ct);
        if (latest?.Grant.Authority != authority || !SameGovernanceBinding(latest.Value.Grant.Binding, binding) ||
            await GovernanceBindingAsync(db, authority.Workspace, binding.Rule, ct) != binding ||
            !binding.Current(await DirectoryClockAsync(db, ct))) return SchedulingStatus.Denied;
        var current = await GovernanceEvidenceAsync(db, authority.Workspace, binding.Rule, binding.PolicyVersion, ct, holdRows: true);
        return current.SequenceEqual(evidence.Entries) ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
    }

    private static async Task<(WorkspaceGovernanceGrant Grant, string Digest)?> LookupGovernanceGrantAsync(Session db, Guid workspace,
        Guid principal, Guid rule, Guid? operation, CancellationToken ct)
    {
        using var query = db.Command("""
            SELECT deployment_id,actor_id,revision,operation_id,activation_id,issuer_revision,recipient_revision,
                active,expires_at,policy_version,policy_digest,command_digest
            FROM orchestration.workspace_governance_delegations
            WHERE workspace_id=$1 AND principal_id=$2 AND rule_id=$3 AND ($4::uuid IS NULL OR operation_id=$4)
            ORDER BY revision DESC LIMIT 1
            """, Uuid(workspace), Uuid(principal), Uuid(rule), Uuid(operation));
        await using var row = await query.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return null;
        var authority = new WorkspaceProviderDelegation(row.GetGuid(0), workspace, principal, row.GetGuid(1), row.GetInt64(2),
            row.GetGuid(3), row.GetGuid(4), row.GetInt64(5), row.GetInt64(6), row.GetBoolean(7), OptionalTime(row, 8));
        return (new(authority, new(rule, row.GetInt32(9), row.GetString(10), null)), row.GetString(11));
    }
}
