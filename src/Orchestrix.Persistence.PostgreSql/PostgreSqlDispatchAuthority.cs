using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using NpgsqlTypes;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IDispatchAuthorityReader
{
    public Task<DispatchAuthorityEvidence?> ReadDispatchAuthorityAsync(LeaseIdentity lease, Guid dispatch, CancellationToken token) =>
        UseAsync<DispatchAuthorityEvidence?>(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var db = new Session(connection, transaction);
            await db.ExecuteAsync("SET TRANSACTION READ ONLY", ct);
            await CheckSchedulingFormatAsync(db, false, ct);
            var job = await ReadAuthorityJobAsync(db, lease.JobId, ct);
            if (job is not { State: ScheduledState.Dispatching, Governed: true } || job.Lease != lease || job.DispatchId != dispatch)
                return null;

            var registration = await AuthorityCheckpointAsync(db, job.Work.Id, true, ct);
            var latest = await AuthorityCheckpointAsync(db, job.Work.Id, false, ct);
            if (latest is null || registration is null ||
                !Guid.TryParse(registration.Inputs.Authority.Scope.Workspace, out var workspace))
                return null;
            var principal = registration.Inputs.Authority.Requester;
            ScheduledJob? parent = null;
            ClarificationEvent? parentCheckpoint = null;
            if (DispatchAuthorityEvidence.ReferencedParent(job.Work) is { } parentId)
            {
                parent = await ReadAuthorityJobAsync(db, parentId, ct);
                parentCheckpoint = await AuthorityCheckpointAsync(db, parentId, false, ct);
            }

            var source = Guid.TryParse(job.Work.TaskId, out var task) ? await ReadAuthoritySourceAsync(db, task, ct) : null;
            var principals = new HashSet<Guid> { principal };
            if (source?.Tasks is [var imported])
            {
                foreach (var mapping in source.Mappings) principals.Add(mapping.Principal);
                if (imported.Assignment is { } assignment)
                {
                    principals.Add(assignment.Owner);
                    if (assignment.Delegate is { } delegated) principals.Add(delegated);
                }
            }
            var members = await ReadCurrentMembersAsync(db, workspace, principals, ct);
            var (usesCredit, enrollment, account, hold) = await ReadAuthorityCreditAsync(db, lease, workspace, principal, ct);
            await transaction.RollbackAsync(ct);
            return new(job, registration, latest, parent, parentCheckpoint, members, source, usesCredit, enrollment, account, hold);
        }, token);

    private static async Task<ScheduledJob?> ReadAuthorityJobAsync(Session db, Guid id, CancellationToken token)
    {
        using var command = db.Command(JobSelect + " WHERE j.job_id=$1", Uuid(id));
        await using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token) ? ReadJob(reader) : null;
    }

    private static async Task<ClarificationEvent?> AuthorityCheckpointAsync(Session db, Guid job, bool registration, CancellationToken token)
    {
        var sql = registration ? """
            SELECT job_version,event_kind,event_id,payload::text FROM orchestration.clarification_events
            WHERE job_id=$1 AND event_kind=$2 ORDER BY job_version LIMIT 1
            """ : """
            SELECT job_version,event_kind,event_id,payload::text FROM orchestration.clarification_events
            WHERE job_id=$1 ORDER BY job_version DESC LIMIT 1
            """;
        using var command = registration ? db.Command(sql, Uuid(job), Small((short)ClarificationEventKind.Registered))
            : db.Command(sql, Uuid(job));
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        var checkpoint = JsonSerializer.Deserialize(reader.GetString(3), SchedulingTypes.ClarificationEvent);
        if (checkpoint is null || checkpoint.JobId != job || checkpoint.Version != reader.GetInt64(0) ||
            (short)checkpoint.Kind != reader.GetInt16(1) || checkpoint.Id != reader.GetGuid(2))
            throw new InvalidOperationException("Invalid authority checkpoint.");
        return checkpoint;
    }

    private static async Task<ImmutableArray<WorkspaceMembership>> ReadCurrentMembersAsync(Session db, Guid workspace,
        HashSet<Guid> principals, CancellationToken token)
    {
        using var command = db.Command("""
            SELECT p.principal_id, m.revision, m.member_role, m.member_status
            FROM unnest($2::uuid[]) AS p(principal_id)
            CROSS JOIN LATERAL (
                SELECT revision, member_role, member_status FROM orchestration.workspace_membership_events
                WHERE workspace_id=$1 AND principal_id=p.principal_id ORDER BY revision DESC LIMIT 1
            ) AS m
            """, Uuid(workspace), Param(NpgsqlDbType.Array | NpgsqlDbType.Uuid, principals.ToArray()));
        await using var reader = await command.ExecuteReaderAsync(token);
        var members = ImmutableArray.CreateBuilder<WorkspaceMembership>();
        while (await reader.ReadAsync(token))
            members.Add(new(workspace, reader.GetGuid(0), reader.GetInt64(1),
                (WorkspaceRole)reader.GetInt16(2), (MembershipStatus)reader.GetInt16(3)));
        return members.ToImmutable();
    }

    private static async Task<WorkSourceState?> ReadAuthoritySourceAsync(Session db, Guid task, CancellationToken token)
    {
        if (await db.ScalarAsync("SELECT to_regclass('orchestration.work_sources') IS NOT NULL", token) is not true)
            return null;
        // Task identity is global. Search all workspaces so a foreign imported task cannot appear to be local.
        // Return only its current task and relevant mappings, never the source's change history or its other issues.
        using var command = db.Command("""
            SELECT s.workspace_id,s.connection_id,s.container_id,jsonb_build_object(
                'Registration', s.payload->'Registration', 'Checkpoint', s.payload->'Checkpoint',
                'Tasks',jsonb_build_array(t.task),'Mappings',coalesce((
                    SELECT jsonb_agg(mapping) FROM jsonb_array_elements(s.payload->'Mappings') mapping
                    WHERE (t.task->'Issue'->'Assignees') ? (mapping->>'Account')
                ),'[]'::jsonb),'History','[]'::jsonb,'MappingVersion',s.payload->'MappingVersion','Enabled',s.payload->'Enabled')::text
            FROM orchestration.work_sources s
            CROSS JOIN LATERAL jsonb_array_elements(s.payload->'Tasks') t(task)
            WHERE (s.payload->'Tasks') @> jsonb_build_array(jsonb_build_object('Id',$1::text))
                AND t.task->>'Id'=$1 LIMIT 2
            """, Text(task.ToString("D")));
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        var source = JsonSerializer.Deserialize(reader.GetString(3), SchedulingTypes.WorkSourceState);
        if (source is null || source.Registration.Key != new WorkSourceKey(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2)) ||
            source.Tasks is not [var selected] || selected.Id != task || selected.Source != source.Registration.Key ||
            await reader.ReadAsync(token)) throw new InvalidOperationException("Invalid imported task authority.");
        return source;
    }

    private static async Task<(bool Required, MemberCreditEvent? Enrollment, CapacityDefinition? Account, ResourceReservation? Hold)> ReadAuthorityCreditAsync(
        Session db, LeaseIdentity lease, Guid workspace, Guid principal, CancellationToken token)
    {
        if (await db.ScalarAsync("SELECT to_regclass('accounting.member_credit_events') IS NOT NULL", token) is not true)
            return (false, null, null, null);
        using var command = db.Command("""
            SELECT EXISTS(SELECT FROM accounting.member_credit_events WHERE payload->>'Workspace'=$1),
                (SELECT payload::text FROM accounting.member_credit_events
                 WHERE payload->>'Workspace'=$1 AND payload->>'Member'=$2 AND payload#>>'{Command,Change}'=$3)
            """, Text(workspace.ToString("D")), Text(principal.ToString("D")), Text(((int)MemberCreditChange.EnrolPilot).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        MemberCreditEvent? grant;
        bool required;
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            if (!await reader.ReadAsync(token)) throw new InvalidOperationException("Allowance policy unavailable.");
            required = reader.GetBoolean(0);
            grant = reader.IsDBNull(1) ? null : JsonSerializer.Deserialize(reader.GetString(1), SchedulingTypes.MemberCreditEvent)
                ?? throw new InvalidOperationException("Invalid member allowance enrollment.");
        }
        if (grant is null) return (required, null, null, null);
        // The domain checks the account definition and the hold against the acknowledged enrollment.
        using var query = db.Command("""
            SELECT r.reserved_amount,r.held_amount,r.actual_amount,a.scope,a.scope_id,a.resource_kind,a.currency,
                a.quota_window,a.capacity,a.initial_consumed,a.starts_at,a.ends_at,a.task_project_id
            FROM accounting.resource_reservations r JOIN accounting.capacity_accounts a USING (account_id)
            WHERE r.job_id=$1 AND r.lease_epoch=$2 AND r.account_id=$3
            """, Uuid(lease.JobId), Big(lease.Epoch), Uuid(grant.Command.Operation));
        await using var holds = await query.ExecuteReaderAsync(token);
        if (!await holds.ReadAsync(token)) return (required, grant, null, null);
        var account = new CapacityDefinition(grant.Command.Operation, (CapacityScope)holds.GetInt16(3), OptionalText(holds, 4),
            new((ResourceKind)holds.GetInt16(5), OptionalText(holds, 6), OptionalText(holds, 7)), holds.GetDecimal(8),
            holds.GetDecimal(9), OptionalTime(holds, 10), OptionalTime(holds, 11), OptionalText(holds, 12));
        var hold = new ResourceReservation(lease.JobId, lease.Epoch, grant.Command.Operation,
            holds.GetDecimal(0), holds.GetDecimal(1), holds.IsDBNull(2) ? null : holds.GetDecimal(2));
        return (required, grant, account, hold);
    }
}
