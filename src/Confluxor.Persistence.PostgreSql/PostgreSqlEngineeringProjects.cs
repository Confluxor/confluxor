using System.Collections.Immutable;
using System.Data;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IEngineeringProjectStore
{
    public Task<bool> EngineeringProjectsAvailableAsync(CancellationToken token) =>
        ReadAsync(async (db, ct) => await db.ScalarAsync("""
            SELECT has_table_privilege(projects, 'SELECT') AND has_table_privilege(projects, 'INSERT')
               AND NOT has_table_privilege(projects, 'UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER,MAINTAIN')
               AND NOT has_any_column_privilege(projects, 'UPDATE,REFERENCES')
               AND has_table_privilege(members, 'SELECT') AND has_table_privilege(members, 'INSERT')
               AND NOT has_table_privilege(members, 'UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER,MAINTAIN')
               AND NOT has_any_column_privilege(members, 'UPDATE,REFERENCES')
               AND has_table_privilege(profiles, 'SELECT') AND has_table_privilege(profiles, 'INSERT')
               AND NOT has_table_privilege(profiles, 'UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER,MAINTAIN')
               AND NOT has_any_column_privilege(profiles, 'UPDATE,REFERENCES')
            FROM (SELECT to_regclass('orchestration.engineering_projects') AS projects,
                         to_regclass('orchestration.engineering_project_membership_events') AS members,
                         to_regclass('orchestration.engineering_code_profiles') AS profiles) AS project_stage
            """, ct) is true, token);

    public Task<EngineeringProjectCreation> CreateEngineeringProjectAsync(Guid workspace, Guid actor, Guid operation,
        string name, EngineeringProjectVisibility visibility, Func<bool> currentAuthority, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(currentAuthority);
        if (workspace == Guid.Empty || actor == Guid.Empty || operation == Guid.Empty || !EngineeringProject.ValidName(name) ||
            !Enum.IsDefined(visibility))
            return Task.FromResult(new EngineeringProjectCreation(SchedulingStatus.Denied));
        return UseAsync<EngineeringProjectCreation>(async (connection, committing, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, ct);
            var now = await DirectoryClockAsync(db, ct);
            var member = currentAuthority() ? await CurrentMembershipAsync(db, workspace, actor, ct) : null;
            var result = new EngineeringProjectCreation(SchedulingStatus.Denied);
            if (member is { Status: MembershipStatus.Active } &&
                (visibility == EngineeringProjectVisibility.Personal || member.Role == WorkspaceRole.Administrator))
                result = await CreateProjectAsync(db, member, operation, name, visibility, now, ct);

            await AppendProjectCreationDecisionAsync(db, workspace, actor, operation, result, now, ct);
            if (result.Status != SchedulingStatus.Denied && !currentAuthority())
            {
                // No project, scheduler revision or successful evidence survives identity withdrawal.
                await transaction.RollbackAsync(ct);
                await using var denial = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                result = new(SchedulingStatus.Denied);
                await AppendProjectCreationDecisionAsync(new(connection, denial), workspace, actor, operation, result, now, ct);
                committing();
                await denial.CommitAsync(ct);
                return result;
            }
            committing();
            await transaction.CommitAsync(ct);
            return result;
        }, token);
    }

    private static async Task<EngineeringProjectCreation> CreateProjectAsync(Session db, WorkspaceMembership member,
        Guid operation, string name, EngineeringProjectVisibility visibility, DateTimeOffset now, CancellationToken ct)
    {
        using (var lookup = db.Command("""
            SELECT project_id, owner_id, display_name, visibility FROM orchestration.engineering_projects
            WHERE workspace_id=$1 AND owner_id=$2 AND operation_id=$3
            """, Uuid(member.Workspace), Uuid(member.Principal), Uuid(operation)))
        await using (var reader = await lookup.ExecuteReaderAsync(ct))
        {
            if (await reader.ReadAsync(ct))
            {
                var prior = ReadProject(member.Workspace, reader);
                return prior.Name == name && prior.Visibility == visibility
                    ? new(SchedulingStatus.AlreadyApplied, prior) : new(SchedulingStatus.Conflict);
            }
        }

        var project = new EngineeringProject(member.Workspace, Guid.NewGuid(), member.Principal, name, visibility);
        await RequireOneAsync(db, """
            INSERT INTO orchestration.projects (project_id, registered_at) VALUES ($1, $2)
            """, ct, Text(project.Id.ToString("D")), Time(now));
        await RequireOneAsync(db, """
            INSERT INTO orchestration.engineering_projects
                (workspace_id, project_id, owner_id, owner_revision, operation_id, display_name, visibility)
            VALUES ($1, $2, $3, $4, $5, $6, $7)
            """, ct, Uuid(project.Workspace), Uuid(project.Id), Uuid(project.Owner), Big(member.Revision), Uuid(operation),
            Text(project.Name), Small((short)project.Visibility));
        await AdvanceSchedulingVersionAsync(db, now, ct);
        return new(SchedulingStatus.Applied, project);
    }

    private static Task AppendProjectCreationDecisionAsync(Session db, Guid workspace, Guid actor, Guid operation,
        EngineeringProjectCreation result, DateTimeOffset now, CancellationToken ct)
    {
        var outcome = result.Status switch
        {
            SchedulingStatus.Applied => GovernanceOutcome.Changed,
            SchedulingStatus.AlreadyApplied => GovernanceOutcome.Replayed,
            SchedulingStatus.Conflict => GovernanceOutcome.Conflict,
            _ => GovernanceOutcome.Denied
        };
        var seal = HashPersonal($"engineering-project/v1/{workspace:N}/{actor:N}/{operation:N}/{result.Project?.Id:N}");
        var evidence = new GovernanceAttribution(GovernanceRule.WorkspaceAuthorization, outcome, operation, actor, seal);
        return AppendOperationalEventsAsync(db, [SecurityEvent(result.Project is null ? SecurityDecision.AuthorizationDenied :
            SecurityDecision.AuthorityAllowed, null, null, null, null, null, now) with { Governance = evidence }], ct);
    }

    public Task<ImmutableArray<EngineeringProject>?> ReadEngineeringProjectsAsync(Guid workspace, Guid actor, Guid after,
        int limit, Func<bool> currentAuthority, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(currentAuthority);
        if (workspace == Guid.Empty || actor == Guid.Empty || limit is < 1 or > 101)
            throw new ArgumentException("Invalid engineering project page.");
        return UseAsync<ImmutableArray<EngineeringProject>?>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var db = new Session(connection, transaction);
            // This preliminary projection excludes scheduler authority writers without serializing other readers.
            if (await db.ScalarAsync("SELECT format_version FROM orchestration.scheduler_state WHERE singleton FOR KEY SHARE", ct)
                is not short version || version != SchedulingTransaction.FormatVersion)
                throw new InvalidOperationException("Unsupported scheduling storage format.");
            if (!currentAuthority()) return null;
            var projects = await ReadEngineeringProjectPageAsync(db, workspace, actor, after, limit, ct);
            return currentAuthority() ? projects : null;
        }, token);
    }

    private static Task<ImmutableArray<EngineeringProject>?> ReadEngineeringProjectPageAsync(Session db, Guid workspace,
        Guid actor, Guid after, int limit, CancellationToken token) =>
        ReadVisibleEngineeringProjectsAsync(db, workspace, actor, after, limit, null, token);

    private static async Task<EngineeringProject?> ReadEngineeringProjectAsync(Session db, Guid workspace, Guid actor,
        Guid project, CancellationToken token)
    {
        var rows = await ReadVisibleEngineeringProjectsAsync(db, workspace, actor, Guid.Empty, 1, project, token);
        return rows is { Length: 1 } page ? page[0] : null;
    }

    private static async Task<ImmutableArray<EngineeringProject>?> ReadVisibleEngineeringProjectsAsync(Session db,
        Guid workspace, Guid actor, Guid after, int limit, Guid? project, CancellationToken ct)
    {
        // Callers own the scheduler fence while taking the current membership and visible projects.
        if (await CurrentMembershipAsync(db, workspace, actor, ct) is not { Status: MembershipStatus.Active } member)
            return null;
        using var query = db.Command("""
            SELECT p.project_id, p.owner_id, p.display_name, p.visibility
            FROM orchestration.engineering_projects p
            WHERE p.workspace_id=$1 AND p.project_id>$2 AND ($3::uuid IS NULL OR p.project_id=$3)
              AND (p.owner_id=$4 OR (p.visibility=$5 AND ($6 OR EXISTS (
                    SELECT FROM (
                        SELECT workspace_revision, active FROM orchestration.engineering_project_membership_events e
                        WHERE e.workspace_id=p.workspace_id AND e.project_id=p.project_id AND e.principal_id=$4
                        ORDER BY e.revision DESC LIMIT 1
                    ) AS membership WHERE active AND workspace_revision=$7
              ))))
            ORDER BY p.project_id LIMIT $8
            """, Uuid(workspace), Uuid(after), Uuid(project), Uuid(actor), Small((short)EngineeringProjectVisibility.Shared),
            Bool(member.Role == WorkspaceRole.Administrator), Big(member.Revision), Big(limit));
        var rows = ImmutableArray.CreateBuilder<EngineeringProject>();
        await using var reader = await query.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            rows.Add(ReadProject(workspace, reader));
        return rows.ToImmutable();
    }

    private static EngineeringProject ReadProject(Guid workspace, System.Data.Common.DbDataReader reader)
    {
        var project = new EngineeringProject(workspace, reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
            (EngineeringProjectVisibility)reader.GetInt16(3));
        if (project.Id == Guid.Empty || project.Owner == Guid.Empty || !EngineeringProject.ValidName(project.Name) ||
            !Enum.IsDefined(project.Visibility))
            throw new InvalidOperationException("Invalid stored engineering project.");
        return project;
    }
}
