using System.Collections.Immutable;
using System.Data;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IWorkspaceDirectoryDisclosure
{
    public Task<WorkspaceDirectoryDisclosure> DiscloseDirectoryAsync(Guid actor, Guid after, int maximumRows,
        Func<bool> currentIdentity, CancellationToken token)
    {
        if (actor == Guid.Empty || maximumRows is < 1 or > 101) throw new ArgumentOutOfRangeException(nameof(maximumRows));
        return UseAsync(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            // Discovery is actor-indexed. Only the returned candidate page enters the scheduler lock.
            var original = currentIdentity() ? await ReadDirectoryPageAsync(db, actor, after, maximumRows, ct) : [];
            await CheckSchedulingFormatAsync(db, true, ct);
            var now = await DirectoryClockAsync(db, ct);
            var status = SchedulingStatus.Denied;
            ImmutableArray<NamedMembership> entries = [];
            Guid? personalDefault = null;
            if (currentIdentity())
            {
                Guid[] ids = original.Select(member => member.Workspace).ToArray();
                var current = ImmutableArray.CreateBuilder<WorkspaceMembership>();
                using (var command = db.Command("""
                    SELECT w.id,m.revision,m.member_role,m.member_status FROM unnest($2::uuid[]) w(id)
                    JOIN LATERAL (SELECT revision,member_role,member_status FROM orchestration.workspace_membership_events
                        WHERE workspace_id=w.id AND principal_id=$1 ORDER BY revision DESC LIMIT 1) m ON true
                    ORDER BY w.id
                    """, Uuid(actor), Ids(ids)))
                await using (var reader = await command.ExecuteReaderAsync(ct))
                    while (await reader.ReadAsync(ct)) current.Add(new(reader.GetGuid(0), actor, reader.GetInt64(1),
                        (WorkspaceRole)reader.GetInt16(2), (MembershipStatus)reader.GetInt16(3)));
                if (!original.SequenceEqual(current)) status = SchedulingStatus.Conflict;
                else
                {
                    var personal = await ReadVisiblePersonalAsync(db, actor, ids, ct);
                    entries = original.Select(m => new NamedMembership(m, personal?.Workspace == m.Workspace ? personal.Value.Name : null)).ToImmutableArray();
                    if (personal?.Owner == actor) personalDefault = personal.Value.Workspace;
                    status = SchedulingStatus.Applied;
                }
            }
            if (!currentIdentity()) { status = SchedulingStatus.Denied; entries = []; personalDefault = null; }
            var seal = FormattableString.Invariant($"directory/v1/{after:N}/{maximumRows}/{personalDefault:N}/") +
                string.Join("/", entries.Select(entry => FormattableString.Invariant($"{entry.Membership.Workspace:N}/{entry.Membership.Revision}")));
            await RecordDirectoryDecisionAsync(db, actor, null, status, seal, now, ct);
            committing();
            await transaction.CommitAsync(ct);
            return currentIdentity() ? new WorkspaceDirectoryDisclosure(status, entries, personalDefault, now)
                : new(SchedulingStatus.Denied, [], null, now);
        }, token);
    }

    public Task<WorkspaceSettingsView?> DiscloseSettingsAsync(Guid actor, Guid workspace, Func<bool> currentIdentity, CancellationToken token) =>
        UseAsync<WorkspaceSettingsView?>(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            var now = await DirectoryClockAsync(db, ct);
            WorkspaceSettingsView? result = null;
            if (currentIdentity() && await CurrentMembershipAsync(db, workspace, actor, ct) is { Status: MembershipStatus.Active })
            {
                var personal = await ReadVisiblePersonalAsync(db, actor, [workspace], ct);
                result = personal?.Workspace == workspace ? new(workspace, 1, "bootstrap", personal.Value.Name)
                    : new(workspace, 0, "declarative", null);
            }
            if (!currentIdentity()) result = null;
            await RecordDirectoryDecisionAsync(db, actor, result == null ? null : workspace, result == null ? SchedulingStatus.Denied : SchedulingStatus.Applied,
                $"settings/v1/{workspace:N}/{result?.Revision}", now, ct);
            committing();
            await transaction.CommitAsync(ct);
            return currentIdentity() ? result : null;
        }, token);

    private static async Task<(Guid Workspace, Guid Owner, string Name)?> ReadVisiblePersonalAsync(Session db, Guid actor, Guid[] workspaces, CancellationToken ct)
    {
        if (await db.ScalarAsync("SELECT to_regclass('orchestration.personal_workspace') IS NOT NULL", ct) is not true) return null;
        using var command = db.Command("""
            SELECT p.workspace_id,p.owner_id,p.display_name FROM orchestration.personal_workspace p
            JOIN LATERAL (SELECT member_status FROM orchestration.workspace_membership_events
                WHERE workspace_id=p.workspace_id AND principal_id=$1 ORDER BY revision DESC LIMIT 1) m ON true
            WHERE (p.owner_id=$1 OR p.workspace_id=ANY($2)) AND m.member_status=$3
            """, Uuid(actor), Ids(workspaces), Small((short)MembershipStatus.Active));
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (reader.GetGuid(0),reader.GetGuid(1),reader.GetString(2)) : null;
    }

    private static async Task<DateTimeOffset> DirectoryClockAsync(Session db, CancellationToken ct) =>
        new((DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct) ?? throw new InvalidOperationException("Database clock unavailable.")));

    private static Task RecordDirectoryDecisionAsync(Session db, Guid actor, Guid? workspace, SchedulingStatus status, string seal,
        DateTimeOffset now, CancellationToken ct)
    {
        var outcome = status switch { SchedulingStatus.Applied => GovernanceOutcome.Allowed, SchedulingStatus.Conflict => GovernanceOutcome.Conflict,
            _ => GovernanceOutcome.Denied };
        var classification = status == SchedulingStatus.Applied ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorizationDenied;
        return AppendOperationalEventsAsync(db, [SecurityEvent(classification, workspace, null, null, null, null, now) with
        { Governance = new(GovernanceRule.MembershipAuthority, outcome, Guid.NewGuid(), actor, HashPersonal(seal), HashPersonal("workspace:read/v1"))
            { Workspace = workspace } }], ct);
    }
}
