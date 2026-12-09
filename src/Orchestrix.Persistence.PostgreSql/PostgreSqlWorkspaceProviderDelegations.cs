using System.Data;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IWorkspaceProviderDelegations
{
    public Task<WorkspaceProviderDelegationOutcome> ReadProviderDelegationAsync(Guid workspace, Guid actor, Guid principal,
        Func<bool> current, CancellationToken token) =>
        UseAsync<WorkspaceProviderDelegationOutcome>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var db = new Session(connection, transaction);
            await db.ExecuteAsync("SET TRANSACTION READ ONLY", ct);
            await CheckSchedulingFormatAsync(db, false, ct);
            if (!current() || !await IsDelegableWorkspaceAsync(db, workspace, ct) || !await IsProviderPolicyAdminAsync(db, workspace, actor, ct) ||
                await CurrentMembershipAsync(db, workspace, principal, ct) is not { Status: MembershipStatus.Active })
                return new(404);
            var found = await LookupProviderDelegationAsync(db, workspace, principal, null, ct);
            return current() ? new(200, found?.Grant) : new(404);
        }, token);

    public Task<WorkspaceProviderDelegationOutcome> ChangeProviderDelegationAsync(Guid deployment, Guid workspace, Guid actor,
        Guid principal, Guid activation, string activeGrantRevision, DateTimeOffset? outerExpiry,
        WorkspaceProviderDelegationRequest command, Func<bool> current, CancellationToken token)
    {
        if (deployment == Guid.Empty || workspace == Guid.Empty || actor == Guid.Empty || principal == Guid.Empty ||
            actor == principal || activation == Guid.Empty || !command.Valid || !WorkspaceNamePolicy.IsDigest(activeGrantRevision))
            return Task.FromResult(new WorkspaceProviderDelegationOutcome(400));
        var seal = HashPersonal(FormattableString.Invariant(
            $"workspace-provider-read-delegation-v1/{deployment:N}/{workspace:N}/{principal:N}/{actor:N}/{command.Operation:N}/{command.ExpectedRevision}/{command.ExpectedGrantRevision}/{command.Active}/{command.ExpiresAt?.UtcTicks}"));
        return UseAsync(async (connection, committing, ct) =>
        {
            await using var tx = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, tx);
            await CheckSchedulingFormatAsync(db, true, ct);
            var now = await DirectoryClockAsync(db, ct);
            var issuer = current() && await IsDelegableWorkspaceAsync(db, workspace, ct) ? await CurrentMembershipAsync(db, workspace, actor, ct) : null;
            var recipient = issuer is not null ? await CurrentMembershipAsync(db, workspace, principal, ct) : null;
            if (issuer is not { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator } ||
                recipient is not { Status: MembershipStatus.Active } || outerExpiry <= now || !current())
                return await FinishAsync(404, GovernanceOutcome.Denied);
            if (command.ExpectedGrantRevision != activeGrantRevision) return await FinishAsync(409, GovernanceOutcome.Conflict);

            var prior = await LookupProviderDelegationAsync(db, workspace, principal, command.Operation, ct);
            if (prior is { } recorded)
                return recorded.Digest == seal && recorded.Grant.Activation == activation
                    ? await FinishAsync(200, GovernanceOutcome.Replayed, recorded.Grant)
                    : await FinishAsync(409, GovernanceOutcome.Conflict);
            var newest = await LookupProviderDelegationAsync(db, workspace, principal, null, ct);
            if ((newest?.Grant.Revision ?? 0) != command.ExpectedRevision ||
                !command.Active && newest?.Grant.Active != true ||
                await db.ScalarAsync("SELECT EXISTS (SELECT FROM orchestration.workspace_provider_read_delegations WHERE workspace_id=$1 AND operation_id=$2)",
                    ct, Uuid(workspace), Uuid(command.Operation)) is true)
                return await FinishAsync(409, GovernanceOutcome.Conflict);
            if (command.ExpiresAt is { } expiry && (expiry <= now || outerExpiry is { } outer && expiry > outer))
                return await FinishAsync(422, GovernanceOutcome.Denied);

            var effectiveExpiry = command.Active ? command.ExpiresAt ?? outerExpiry : null;
            if (effectiveExpiry is { } ending)
            {
                effectiveExpiry = new DateTimeOffset(ending.UtcTicks - ending.UtcTicks % 10, TimeSpan.Zero);
                if (effectiveExpiry <= now) return await FinishAsync(422, GovernanceOutcome.Denied);
            }

            var grant = new WorkspaceProviderDelegation(deployment, workspace, principal, actor, command.ExpectedRevision + 1,
                command.Operation, activation, issuer.Revision, recipient.Revision, command.Active, effectiveExpiry);
            await RequireOneAsync(db, """
                INSERT INTO orchestration.workspace_provider_read_delegations
                    (deployment_id,workspace_id,principal_id,actor_id,revision,operation_id,activation_id,issuer_revision,
                     recipient_revision,active,expires_at,command_digest)
                VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12)
                """, ct, Uuid(deployment), Uuid(workspace), Uuid(principal), Uuid(actor), Big(grant.Revision), Uuid(command.Operation),
                Uuid(activation), Big(issuer.Revision), Big(recipient.Revision), Bool(command.Active), Time(effectiveExpiry), Text(seal));
            await AdvanceSchedulingVersionAsync(db, now, ct);
            return await FinishAsync(201, GovernanceOutcome.Changed, grant);

            async Task<WorkspaceProviderDelegationOutcome> FinishAsync(int status, GovernanceOutcome outcome, WorkspaceProviderDelegation? selected = null)
            {
                var evidence = new GovernanceAttribution(GovernanceRule.RouteScope, outcome, command.Operation, actor,
                    seal, activeGrantRevision, Deployment: deployment) { Workspace = status != 404 ? workspace : null,
                    Recipient = selected?.Principal };
                await AppendDecision(db, ct, evidence);
                if (status != 404 && !current())
                {
                    await tx.RollbackAsync(ct);
                    await using var rollbackJournal = await connection.BeginTransactionAsync(ct);
                    await AppendDecision(new Session(connection, rollbackJournal), ct, evidence with
                    { Outcome = GovernanceOutcome.Denied, Workspace = null, Recipient = null });
                    committing();
                    await rollbackJournal.CommitAsync(ct);
                    return new(404);
                }
                committing();
                await tx.CommitAsync(ct);
                return new(status, selected);
            }

            Task AppendDecision(Session session, CancellationToken cancellation, GovernanceAttribution evidence) =>
                AppendOperationalEventsAsync(session, [SecurityEvent(evidence.Outcome is GovernanceOutcome.Changed or GovernanceOutcome.Replayed
                    ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorizationDenied, null, null, null, null, null, now) with
                    { Governance = evidence }], cancellation);
        }, token);
    }

    public Task<DelegatedProviderPolicy?> ReadDelegatedProviderPolicyAsync(Guid workspace, Guid principal,
        Func<WorkspaceProviderDelegation, bool> current, CancellationToken token) =>
        UseAsync<DelegatedProviderPolicy?>(async (connection, _, ct) =>
        {
            await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var db = new Session(connection, tx);
            await db.ExecuteAsync("SET TRANSACTION READ ONLY", ct);
            await CheckSchedulingFormatAsync(db, false, ct);
            if (!await IsDelegableWorkspaceAsync(db, workspace, ct)) return null;
            var found = await LookupProviderDelegationAsync(db, workspace, principal, null, ct);
            if (found?.Grant is not { Active: true } grant || !current(grant) || !await MatchesDelegationMembersAsync(db, grant, ct))
                return null;
            var selection = await ReadProviderPolicyAsync(db, workspace, ct);
            return current(grant) ? new(grant, selection) : null;
        }, token);

    private static async Task<bool> IsDelegableWorkspaceAsync(Session db, Guid workspace, CancellationToken ct) =>
        await db.ScalarAsync("SELECT NOT EXISTS(SELECT FROM orchestration.personal_workspace WHERE workspace_id=$1)", ct,
            Uuid(workspace)) is true;

    private static async Task<bool> MatchesDelegationMembersAsync(Session db, WorkspaceProviderDelegation grant, CancellationToken ct)
    {
        if (grant.ExpiresAt is {} cutoff && cutoff <= await DirectoryClockAsync(db, ct)) return false;
        var issuer = await CurrentMembershipAsync(db, grant.Workspace, grant.Actor, ct);
        if (issuer is not { Role: WorkspaceRole.Administrator, Status: MembershipStatus.Active } ||
            issuer.Revision != grant.IssuerMembershipRevision) return false;
        var recipient = await CurrentMembershipAsync(db, grant.Workspace, grant.Principal, ct);
        return recipient is { Status: MembershipStatus.Active } && recipient.Revision == grant.RecipientMembershipRevision;
    }

    private static async Task<(WorkspaceProviderDelegation Grant, string Digest)?> LookupProviderDelegationAsync(Session db,
        Guid workspace, Guid principal, Guid? operation, CancellationToken ct)
    {
        using var command = db.Command("""
            SELECT deployment_id,actor_id,revision,operation_id,activation_id,issuer_revision,recipient_revision,
                active,expires_at,command_digest
            FROM orchestration.workspace_provider_read_delegations
            WHERE workspace_id=$1 AND principal_id=$2 AND ($3::uuid IS NULL OR operation_id=$3)
            ORDER BY revision DESC LIMIT 1
            """, Uuid(workspace), Uuid(principal), Uuid(operation));
        await using var rows = await command.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct)) return null;
        var grant = new WorkspaceProviderDelegation(rows.GetGuid(0), workspace, principal, rows.GetGuid(1),
            rows.GetInt64(2), rows.GetGuid(3), rows.GetGuid(4), rows.GetInt64(5), rows.GetInt64(6), rows.GetBoolean(7),
            rows.IsDBNull(8) ? null : rows.GetFieldValue<DateTimeOffset>(8));
        return (grant, rows.GetString(9));
    }
}
