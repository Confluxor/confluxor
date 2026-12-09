using System.Security.Cryptography;
using System.Text;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IPersonalWorkspaceStore
{
    public Task<PersonalWorkspaceStatus?> ReadPersonalWorkspaceAsync(Guid actor, Func<bool> currentOwner, CancellationToken token) =>
        UseAsync<PersonalWorkspaceStatus?>(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            PersonalWorkspaceStatus? result = null;
            if (currentOwner())
            {
                var facts = await ReadPersonalFactsAsync(db, actor, ct);
                if (currentOwner()) result = PersonalWorkspaceAuthority.Describe(facts.Prior, facts.Existing, actor, facts.Member);
            }
            await RecordPersonalAsync(db, actor, Guid.NewGuid(), result != null ? GovernanceOutcome.Allowed : GovernanceOutcome.Denied,
                result?.PersonalWorkspace, "bootstrap-status", ct);
            committing();
            await transaction.CommitAsync(ct);
            return currentOwner() ? result : null;
        }, token);

    public async Task<PersonalWorkspaceDecision> ClaimPersonalWorkspaceAsync(Guid actor, PersonalWorkspaceCommand command,
        Func<bool> currentOwner, CancellationToken token)
    {
        if (!command.Valid || actor == Guid.Empty) return new(SchedulingStatus.Denied);
        var seal = FormattableString.Invariant($"personal-workspace-v1/{actor:N}/{command.Operation:N}/{command.ExpectedRevision}/{command.DisplayName}");
        try
        {
            var result = await UseAsync(async (connection, committing, ct) =>
            {
                await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
                var db = new Session(connection, transaction);
                await CheckSchedulingFormatAsync(db, true, ct);
                var decision = new PersonalWorkspaceDecision(SchedulingStatus.Denied);
                if (currentOwner())
                {
                    var facts = await ReadPersonalFactsAsync(db, actor, ct);
                    if (currentOwner()) decision = PersonalWorkspaceAuthority.Admit(facts.Prior, facts.Existing, actor, facts.Member, command);
                }
                var claim = decision.Claim;
                var outcome = decision.Status switch { SchedulingStatus.Applied => GovernanceOutcome.Changed,
                    SchedulingStatus.AlreadyApplied => GovernanceOutcome.Replayed, SchedulingStatus.Conflict => GovernanceOutcome.Conflict, _ => GovernanceOutcome.Denied };
                if (decision.Status == SchedulingStatus.Applied && claim != null)
                {
                    await RecordPersonalAsync(db, actor, command.Operation, GovernanceOutcome.Allowed, claim.Workspace, seal, ct);
                    var now = new DateTimeOffset((DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
                        ?? throw new InvalidOperationException("Database clock unavailable.")));
                    // No workspace membership exists under the scheduler lock. Use the same domain transition,
                    // persistence and projection as declarative workspace provisioning.
                    var before = SchedulingSnapshot.Empty;
                    var change = new SchedulingTransaction(before, now);
                    if (change.BootstrapWorkspace(claim.Workspace, actor) != SchedulingStatus.Applied)
                        throw new InvalidOperationException("Personal workspace admission failed.");
                    var after = change.Snapshot;
                    if (!await SaveSchedulingAsync(db, before, after, ct)) throw new InvalidOperationException("Missing owner membership.");
                    await AppendOperationalEventsAsync(db, SchedulingEventProjection.Changes(before, after, now), ct);
                    await AdvanceSchedulingVersionAsync(db, now, ct);
                    await RequireOneAsync(db, """
                        INSERT INTO orchestration.personal_workspace(singleton,workspace_id,owner_id,owner_membership_revision,operation_id,receipt_id,display_name)
                        VALUES(true,$1,$2,1,$3,$4,$5)
                        """, ct, Uuid(claim.Workspace), Uuid(actor), Uuid(command.Operation), Uuid(claim.Receipt), Text(command.DisplayName));
                }
                await RecordPersonalAsync(db, actor, command.Operation, outcome, claim?.Workspace, seal, ct);
                if (claim != null && !currentOwner()) throw new BootstrapIdentityWithdrawn();
                committing();
                await transaction.CommitAsync(ct);
                return decision;
            }, token);
            if (!currentOwner()) return new(SchedulingStatus.Denied);
            if (result.Claim is { } committed)
            {
                var visible = await ReadPersonalWorkspaceAsync(actor, currentOwner, token);
                if (visible?.PersonalWorkspace != committed.Workspace || visible.ReadinessReceipt != committed.Receipt)
                    return new(SchedulingStatus.Denied);
            }
            return result;
        }
        catch (BootstrapIdentityWithdrawn)
        {
            await RecordGovernanceDecisionAsync(new(GovernanceRule.WorkspaceAuthorization, GovernanceOutcome.Denied, command.Operation, actor,
                ArtifactDigest: HashPersonal(seal)), SecurityDecision.AuthorizationDenied, token);
            return new(SchedulingStatus.Denied);
        }
    }

    public Task<SchedulingStatus> BootstrapDeclaredWorkspaceAsync(Guid workspace, Guid administrator, CancellationToken token) =>
        UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            // Once a personal installation is claimed, an implicit startup grant cannot create another tenant.
            if (await db.ScalarAsync("SELECT to_regclass('orchestration.personal_workspace') IS NOT NULL", ct) is true &&
                await db.ScalarAsync("SELECT EXISTS(SELECT FROM orchestration.personal_workspace WHERE workspace_id<>$1 OR owner_id<>$2)", ct,
                    Uuid(workspace), Uuid(administrator)) is true) return SchedulingStatus.Denied;
            var now = new DateTimeOffset((DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
                ?? throw new InvalidOperationException("Database clock unavailable.")));
            var before = await LoadSchedulingAsync(db, ct);
            var change = new SchedulingTransaction(before, now);
            var status = change.BootstrapWorkspace(workspace, administrator);
            if (status != SchedulingStatus.Applied) return status;
            var after = change.Snapshot;
            await SaveSchedulingAsync(db, before, after, ct);
            await AppendOperationalEventsAsync(db, SchedulingEventProjection.Changes(before, after, now), ct);
            await AdvanceSchedulingVersionAsync(db, now, ct);
            committing();
            await transaction.CommitAsync(ct);
            return status;
        }, token);

    public Task<(Guid Workspace, string Name)?> ReadPersonalWorkspaceNameAsync(Guid actor, Guid[] workspaces, CancellationToken token) =>
        ReadAsync<(Guid Workspace, string Name)?>(async (db, ct) =>
        {
            if (workspaces.Length == 0 || await db.ScalarAsync("SELECT to_regclass('orchestration.personal_workspace') IS NOT NULL", ct) is not true) return null;
            using var cmd = db.Command("""
                SELECT p.workspace_id,p.display_name FROM orchestration.personal_workspace p
                JOIN LATERAL (SELECT member_status FROM orchestration.workspace_membership_events
                    WHERE workspace_id=p.workspace_id AND principal_id=$1 ORDER BY revision DESC LIMIT 1) m ON true
                WHERE p.workspace_id=ANY($2) AND m.member_status IN ($3,$4)
                """, Uuid(actor), Ids(workspaces), Small((short)MembershipStatus.Active), Small((short)MembershipStatus.Invited));
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            return await reader.ReadAsync(ct) ? (reader.GetGuid(0), reader.GetString(1)) : null;
        }, token);

    private static async Task<(PersonalWorkspaceClaim? Prior, bool Existing, WorkspaceMembership? Member)> ReadPersonalFactsAsync(Session db, Guid actor, CancellationToken ct)
    {
        PersonalWorkspaceClaim? prior = null;
        using (var cmd = db.Command("SELECT workspace_id,owner_id,operation_id,receipt_id,display_name FROM orchestration.personal_workspace WHERE singleton"))
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
            if (await reader.ReadAsync(ct)) prior = new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetString(4));
        var existing = prior != null || await db.ScalarAsync("SELECT EXISTS(SELECT FROM orchestration.workspace_membership_events)", ct) is true;
        var member = prior?.Owner == actor ? await CurrentMembershipAsync(db, prior.Workspace, actor, ct) : null;
        return (prior, existing, member);
    }

    private static async Task RecordPersonalAsync(Session db, Guid actor, Guid request, GovernanceOutcome outcome, Guid? workspace,
        string resource, CancellationToken ct)
    {
        var now = new DateTimeOffset((DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct)
            ?? throw new InvalidOperationException("Database clock unavailable.")));
        var classification = outcome is GovernanceOutcome.Denied or GovernanceOutcome.Conflict ? SecurityDecision.AuthorizationDenied : SecurityDecision.AuthorityAllowed;
        await AppendOperationalEventsAsync(db, [SecurityEvent(classification, workspace, null, null, null, null, now) with
        { Governance = new(GovernanceRule.WorkspaceAuthorization, outcome, request, actor, HashPersonal(resource), HashPersonal("installation:bootstrap/v1"))
            { Workspace = workspace } }], ct);
    }

    private static string HashPersonal(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private sealed class BootstrapIdentityWithdrawn : Exception;
}
