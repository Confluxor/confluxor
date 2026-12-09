using System.Collections.Immutable;
using System.Data;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Observability;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IWorkspaceMembershipReader, IWorkspaceDirectoryReader
{
    public Task<int> ReconcileRecoveredMembershipAsync(ImmutableArray<MembershipEvent> authority,
        DateTimeOffset cutoff, DateTimeOffset observedAt, string membershipDigest, string cutoffDigest, CancellationToken token) =>
        TransactAsync(tx => tx.ReconcileRecoveredMembership(authority, cutoff, observedAt), null, token,
            acknowledged: (added, now) => new OperationalEvent(0, 1, "membership", null, null, null, null,
                null, null, null, null, null, null, now, default, null, null)
            {
                Governance = new(GovernanceRule.MembershipAuthority, GovernanceOutcome.Resolved, Guid.NewGuid(),
                    ArtifactDigest: cutoffDigest, PolicyDigest: membershipDigest, After: added)
            });

    public Task<WorkspaceMembership?> ReadMembershipAsync(Guid workspace, Guid principal, CancellationToken token) =>
        ReadAsync(async (db, ct) =>
        {
            await CheckSchedulingFormatAsync(db, false, ct);
            return await CurrentMembershipAsync(db, workspace, principal, ct);
        }, token);

    public Task<ImmutableArray<WorkspaceMembership>> ReadDirectoryAsync(Guid principal, Guid after,
        int maximumRows, CancellationToken token)
    {
        if (principal == Guid.Empty || maximumRows is < 1 or > 101)
            throw new ArgumentOutOfRangeException(nameof(maximumRows));
        return ReadAsync(async (db, ct) =>
        {
            await CheckSchedulingFormatAsync(db, false, ct);
            return await ReadDirectoryPageAsync(db, principal, after, maximumRows, ct);
        }, token);
    }

    private static async Task<ImmutableArray<WorkspaceMembership>> ReadDirectoryPageAsync(Session db, Guid principal,
        Guid after, int maximumRows, CancellationToken ct)
    {
        // Select the latest revision before filtering status so withdrawal hides the prior invitation or grant.
        using var command = db.Command("""
            SELECT workspace_id, revision, member_role, member_status FROM (
                SELECT DISTINCT ON (workspace_id) workspace_id, revision, member_role, member_status
                FROM orchestration.workspace_membership_events WHERE principal_id=$1 AND workspace_id>$2
                ORDER BY workspace_id, revision DESC
            ) AS current_memberships
            WHERE member_status IN ($3,$4) ORDER BY workspace_id LIMIT $5
            """, Uuid(principal), Uuid(after), Small((short)MembershipStatus.Active),
            Small((short)MembershipStatus.Invited), Big(maximumRows));
        var results = ImmutableArray.CreateBuilder<WorkspaceMembership>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            results.Add(new(reader.GetGuid(0), principal, reader.GetInt64(1),
                (WorkspaceRole)reader.GetInt16(2), (MembershipStatus)reader.GetInt16(3)));
        return results.ToImmutable();
    }

    private static async Task<WorkspaceMembership?> CurrentMembershipAsync(Session db, Guid workspace, Guid principal,
        CancellationToken token)
    {
        using var command = db.Command("""
            SELECT revision, member_role, member_status FROM orchestration.workspace_membership_events
            WHERE workspace_id=$1 AND principal_id=$2 ORDER BY revision DESC LIMIT 1
            """, Uuid(workspace), Uuid(principal));
        await using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token) ? new(workspace, principal, reader.GetInt64(0),
            (WorkspaceRole)reader.GetInt16(1), (MembershipStatus)reader.GetInt16(2)) : null;
    }

    public Task<ImmutableArray<MembershipEvent>?> ReadMembershipHistoryAsync(Guid workspace, Guid actor, CancellationToken token) =>
        UseAsync<ImmutableArray<MembershipEvent>?>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var db = new Session(connection, transaction);
            await db.ExecuteAsync("SET TRANSACTION READ ONLY", ct);
            await CheckSchedulingFormatAsync(db, false, ct);
            if (await CurrentMembershipAsync(db, workspace, actor, ct) is not
                { Role: WorkspaceRole.Administrator, Status: MembershipStatus.Active }) return null;
            var history = ImmutableArray.CreateBuilder<MembershipEvent>();
            using (var command = db.Command("""
                SELECT principal_id, revision, member_role, member_status, actor_id, recorded_at
                FROM orchestration.workspace_membership_events WHERE workspace_id=$1 ORDER BY recorded_at, principal_id, revision
                """, Uuid(workspace)))
            await using (var reader = await command.ExecuteReaderAsync(ct))
                while (await reader.ReadAsync(ct))
                    history.Add(new(new(workspace, reader.GetGuid(0), reader.GetInt64(1), (WorkspaceRole)reader.GetInt16(2),
                        (MembershipStatus)reader.GetInt16(3)), reader.IsDBNull(4) ? null : reader.GetGuid(4), reader.GetFieldValue<DateTimeOffset>(5)));
            // A complete single-workspace membership stream has independently verifiable bootstrap and revision invariants.
            var view = new SchedulingTransaction(SchedulingSnapshot.Empty with { MembershipEvents = history.ToImmutable() }, DateTimeOffset.UnixEpoch);
            var authorized = view.ReadMembershipHistory(workspace, actor);
            await transaction.RollbackAsync(ct);
            return authorized;
        }, token);
}
