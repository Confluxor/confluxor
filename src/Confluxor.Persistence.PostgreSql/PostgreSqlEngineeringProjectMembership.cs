using System.Collections.Immutable;
using System.Data;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence
{
    public Task<ImmutableArray<EngineeringProjectMember>?> ListEngineeringProjectMembersAsync(Guid workspace, Guid project,
        Guid actor, Guid after, int limit, Func<bool> currentAuthority, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(currentAuthority);
        if (workspace == Guid.Empty || project == Guid.Empty || actor == Guid.Empty || limit is < 1 or > 101)
            throw new ArgumentException("Invalid engineering project membership page.");

        return UseAsync<ImmutableArray<EngineeringProjectMember>?>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            if (await db.ScalarAsync("SELECT format_version FROM orchestration.scheduler_state WHERE singleton FOR KEY SHARE", ct)
                is not short version || version != SchedulingTransaction.FormatVersion)
                throw new InvalidOperationException("Unsupported scheduling storage format.");
            if (!currentAuthority()) return null;
            var members = await ReadEngineeringProjectMembersAsync(db, workspace, project, actor, after, limit, ct);
            return currentAuthority() ? members : null;
        }, token);
    }

    private static async Task<ImmutableArray<EngineeringProjectMember>?> ReadEngineeringProjectMembersAsync(Session db,
        Guid workspace, Guid project, Guid actor, Guid after, int limit, CancellationToken ct)
    {
        // The scheduler fence also covers the trusted delivery projection.
        if (!await CanAdministerEngineeringProjectMembersAsync(db, workspace, project, actor, ct)) return null;

        // Seek each next principal in the primary key before projecting its most recent event.
        using var command = db.Command("""
            WITH RECURSIVE members(principal_id, row_number) AS (
                (SELECT principal_id, 1 FROM orchestration.engineering_project_membership_events
                 WHERE workspace_id=$1 AND project_id=$2 AND principal_id>$3 ORDER BY principal_id LIMIT 1)
                UNION ALL
                SELECT next_member.principal_id, members.row_number+1 FROM members
                CROSS JOIN LATERAL (
                    SELECT principal_id FROM orchestration.engineering_project_membership_events
                    WHERE workspace_id=$1 AND project_id=$2 AND principal_id>members.principal_id
                    ORDER BY principal_id LIMIT 1
                ) next_member
                WHERE members.row_number<$4
            )
            SELECT m.principal_id, latest.revision,
                   COALESCE(latest.active AND current_workspace.member_status=$5 AND
                            latest.workspace_revision=current_workspace.revision, false)
            FROM members m CROSS JOIN LATERAL (
                SELECT revision, workspace_revision, active FROM orchestration.engineering_project_membership_events
                WHERE workspace_id=$1 AND project_id=$2 AND principal_id=m.principal_id ORDER BY revision DESC LIMIT 1
            ) latest
            LEFT JOIN LATERAL (
                SELECT revision, member_status FROM orchestration.workspace_membership_events
                WHERE workspace_id=$1 AND principal_id=m.principal_id ORDER BY revision DESC LIMIT 1
            ) current_workspace ON true
            ORDER BY m.principal_id
            """, Uuid(workspace), Uuid(project), Uuid(after), Int(limit), Small((short)MembershipStatus.Active));
        var result = ImmutableArray.CreateBuilder<EngineeringProjectMember>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            result.Add(new(reader.GetGuid(0), reader.GetInt64(1), reader.GetBoolean(2)));
        return result.ToImmutable();
    }

    public Task<EngineeringProjectMemberChange> ChangeEngineeringProjectMemberAsync(Guid workspace, Guid project, Guid actor,
        Guid member, Guid operation, long expectedRevision, bool active, Func<bool> currentAuthority, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(currentAuthority);
        if (workspace == Guid.Empty || project == Guid.Empty || actor == Guid.Empty || member == Guid.Empty ||
            operation == Guid.Empty || expectedRevision is < 0 or long.MaxValue)
            return Task.FromResult(new EngineeringProjectMemberChange(SchedulingStatus.Denied));

        return UseAsync<EngineeringProjectMemberChange>(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            var now = await DirectoryClockAsync(db, ct);
            var result = new EngineeringProjectMemberChange(SchedulingStatus.Denied);
            if (currentAuthority() && await CanAdministerEngineeringProjectMembersAsync(db, workspace, project, actor, ct))
                result = await ChangeProjectMemberAsync(db, workspace, project, actor, member, operation, expectedRevision,
                    active, now, ct);

            var seal = HashPersonal(FormattableString.Invariant(
                $"engineering-project-member/v1/{workspace:N}/{project:N}/{actor:N}/{member:N}/{operation:N}/{expectedRevision}/{active}"));
            await AppendProjectSettingDecisionAsync(db, actor, operation, seal, result.Status, now, ct);
            if (result.Status != SchedulingStatus.Denied && !currentAuthority())
            {
                await transaction.RollbackAsync(ct);
                await using var denial = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                result = new(SchedulingStatus.Denied);
                await AppendProjectSettingDecisionAsync(new(connection, denial), actor, operation, seal, result.Status, now, ct);
                committing();
                await denial.CommitAsync(ct);
                return result;
            }
            committing();
            await transaction.CommitAsync(ct);
            return result;
        }, token);
    }

    private static async Task<bool> CanAdministerEngineeringProjectMembersAsync(Session db, Guid workspace, Guid project,
        Guid actor, CancellationToken ct) =>
        await CurrentMembershipAsync(db, workspace, actor, ct) is
            { Role: WorkspaceRole.Administrator, Status: MembershipStatus.Active } &&
        await db.ScalarAsync("""
            SELECT EXISTS(SELECT FROM orchestration.engineering_projects WHERE workspace_id=$1 AND project_id=$2 AND visibility=$3)
            """, ct, Uuid(workspace), Uuid(project), Small((short)EngineeringProjectVisibility.Shared)) is true;

    private static async Task<EngineeringProjectMemberChange> ChangeProjectMemberAsync(Session db, Guid workspace,
        Guid project, Guid actor, Guid member, Guid operation, long expectedRevision, bool active, DateTimeOffset now,
        CancellationToken ct)
    {
        var target = await CurrentMembershipAsync(db, workspace, member, ct);
        if (target is null || active && target.Status != MembershipStatus.Active)
            return new(SchedulingStatus.Denied);

        var latest = await ReadLatestProjectMemberEventAsync(db, workspace, project, member, ct);
        var prior = await ReadProjectMemberOperationAsync(db, workspace, project, actor, operation, ct);
        if (prior is { } previous)
        {
            if (latest == previous && previous.Member.Principal == member && previous.Member.Revision == expectedRevision + 1 &&
                previous.Member.Active == active && (!active || previous.WorkspaceRevision == target.Revision))
                return new(SchedulingStatus.AlreadyApplied, previous.Member);
            return new(SchedulingStatus.Conflict);
        }

        var effective = latest is { } row && ProjectMemberEffective(row, target);
        if ((latest?.Member.Revision ?? 0) != expectedRevision ||
            (active ? effective : latest?.Member.Active != true))
            return new(SchedulingStatus.Conflict);

        var changed = new EngineeringProjectMember(member, expectedRevision + 1, active);
        await RequireOneAsync(db, """
            INSERT INTO orchestration.engineering_project_membership_events
                (workspace_id, project_id, principal_id, revision, workspace_revision, active, actor_id, operation_id)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
            """, ct, Uuid(workspace), Uuid(project), Uuid(member), Big(changed.Revision), Big(target.Revision),
            Bool(active), Uuid(actor), Uuid(operation));
        await AdvanceSchedulingVersionAsync(db, now, ct);
        return new(SchedulingStatus.Applied, changed);
    }

    private static async Task<EngineeringProjectMember?> ReadCurrentEngineeringProjectMemberAsync(Session db, Guid workspace,
        Guid project, Guid member, CancellationToken ct)
    {
        var latest = await ReadLatestProjectMemberEventAsync(db, workspace, project, member, ct);
        if (latest is not { } row) return null;
        var target = await CurrentMembershipAsync(db, workspace, member, ct);
        return row.Member with { Active = ProjectMemberEffective(row, target) };
    }

    private static bool ProjectMemberEffective((EngineeringProjectMember Member, long WorkspaceRevision) row,
        WorkspaceMembership? target) =>
        row.Member.Active && target is { Status: MembershipStatus.Active } && row.WorkspaceRevision == target.Revision;

    private static Task<(EngineeringProjectMember Member, long WorkspaceRevision)?> ReadLatestProjectMemberEventAsync(
        Session db, Guid workspace, Guid project, Guid member, CancellationToken ct) =>
        ReadProjectMemberEventAsync(db.Command("""
            SELECT principal_id, revision, active, workspace_revision FROM orchestration.engineering_project_membership_events
            WHERE workspace_id=$1 AND project_id=$2 AND principal_id=$3 ORDER BY revision DESC LIMIT 1
            """, Uuid(workspace), Uuid(project), Uuid(member)), ct);

    private static Task<(EngineeringProjectMember Member, long WorkspaceRevision)?> ReadProjectMemberOperationAsync(
        Session db, Guid workspace, Guid project, Guid actor, Guid operation, CancellationToken ct) =>
        ReadProjectMemberEventAsync(db.Command("""
            SELECT principal_id, revision, active, workspace_revision FROM orchestration.engineering_project_membership_events
            WHERE workspace_id=$1 AND project_id=$2 AND actor_id=$3 AND operation_id=$4
            """, Uuid(workspace), Uuid(project), Uuid(actor), Uuid(operation)), ct);

    private static async Task<(EngineeringProjectMember Member, long WorkspaceRevision)?> ReadProjectMemberEventAsync(
        System.Data.Common.DbCommand command, CancellationToken ct)
    {
        using (command)
        await using (var reader = await command.ExecuteReaderAsync(ct))
            return await reader.ReadAsync(ct)
                ? (new(reader.GetGuid(0), reader.GetInt64(1), reader.GetBoolean(2)), reader.GetInt64(3))
                : null;
    }

    private static Task AppendProjectSettingDecisionAsync(Session db, Guid actor, Guid operation, string seal,
        SchedulingStatus status, DateTimeOffset now, CancellationToken ct)
    {
        var outcome = status switch
        {
            SchedulingStatus.Applied => GovernanceOutcome.Changed,
            SchedulingStatus.AlreadyApplied => GovernanceOutcome.Replayed,
            SchedulingStatus.Conflict => GovernanceOutcome.Conflict,
            _ => GovernanceOutcome.Denied
        };
        var evidence = new GovernanceAttribution(GovernanceRule.WorkspaceAuthorization, outcome, operation, actor, seal);
        var classification = status is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied
            ? SecurityDecision.AuthorityAllowed : SecurityDecision.AuthorizationDenied;
        return AppendOperationalEventsAsync(db,
            [SecurityEvent(classification, null, null, null, null, null, now) with { Governance = evidence }], ct);
    }
}
