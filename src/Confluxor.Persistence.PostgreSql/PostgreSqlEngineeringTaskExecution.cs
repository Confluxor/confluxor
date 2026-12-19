using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Npgsql;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence
{
    private static readonly SchedulingResult TaskExecutionConflict =
        new(SchedulingStatus.Denied, SchedulingReason.TaskExecutionConflict);

    private static async Task<bool> TaskExecutionSchemaAvailableAsync(Session db, CancellationToken ct) =>
        await db.ScalarAsync("""
            SELECT to_regclass('orchestration.engineering_task_heads') IS NOT NULL
               AND to_regclass('orchestration.engineering_run_supersessions') IS NOT NULL
            """, ct) is true;

    public Task<bool> IsEngineeringRunSupersededAsync(Guid run, CancellationToken token) =>
        ReadAsync((db, ct) => IsRunSupersededAsync(db, run, ct), token);

    private static async Task<bool> IsRunSupersededAsync(Session db, Guid run, CancellationToken ct) =>
        await TaskExecutionSchemaAvailableAsync(db, ct) && await db.ScalarAsync("""
            SELECT EXISTS (SELECT FROM orchestration.engineering_run_supersessions WHERE predecessor_run=$1)
            """, ct, Uuid(run)) is true;

    public Task<SchedulingResult?> ReadEngineeringAdmissionAsync(EngineeringRunIntent intent, CancellationToken token) =>
        ReadAsync((db, ct) => ReadEngineeringAdmissionDecisionAsync(db, intent, ct), token);

    private static async Task<bool> IsEligiblePredecessorIdentityAsync(Session db, Guid workspace, Guid project,
        Guid task, Guid profile, Guid run, CancellationToken ct) =>
        await db.ScalarAsync("""
            SELECT EXISTS (
                SELECT FROM orchestration.engineering_run_intents i
                JOIN orchestration.scheduled_jobs j ON j.job_id=i.run_id
                JOIN orchestration.tasks t USING (task_key)
                WHERE i.run_id=$1 AND i.workspace_id=$2 AND i.project_id=$3 AND i.task_id=$4
                  AND i.profile_id<>$5 AND i.mode=1 AND i.prompt IS NULL
                  AND t.task_id=$4::uuid::text AND t.project_id=$3::uuid::text
                  AND NOT EXISTS (SELECT FROM orchestration.engineering_run_supersessions s WHERE s.predecessor_run=i.run_id)
            )
            """, ct, Uuid(run), Uuid(workspace), Uuid(project), Uuid(task), Uuid(profile)) is true;

    private static async Task<SchedulingResult?> ReadEngineeringAdmissionDecisionAsync(Session db,
        EngineeringRunIntent intent, CancellationToken ct)
    {
        if (await ReadAuthorityJobAsync(db, intent.Run, ct) is { } existing)
            return new(SchedulingStatus.AlreadyApplied, SchedulingReason.Replay, existing);
        if (intent is not { Imported: true, Mode: WorkflowMode.Build }) return null;
        if (!await TaskExecutionSchemaAvailableAsync(db, ct))
            return new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable);

        var head = await db.ScalarAsync("""
            SELECT h.run_id FROM orchestration.engineering_task_heads h JOIN orchestration.tasks t USING (task_key)
            WHERE t.project_id=$1 AND t.task_id=$2
            """, ct, Text(intent.Project.ToString("D")), Text(intent.Task.ToString("D")));
        if (head is Guid current && current != intent.Supersedes)
            return TaskExecutionConflict;
        if (intent.Supersedes is { } predecessor &&
            (!await IsEligiblePredecessorIdentityAsync(db, intent.Workspace, intent.Project, intent.Task,
                intent.Profile, predecessor, ct) ||
             await db.ScalarAsync("""
                SELECT EXISTS (
                    SELECT FROM orchestration.scheduled_jobs j
                    WHERE j.state IN (2,3) AND (j.job_id=$1 OR
                        (j.work_reference >= $2 AND j.work_reference < $3))
                ) OR EXISTS (
                    SELECT FROM orchestration.draft_publication_intents d WHERE d.job_id=$1
                      AND NOT EXISTS (SELECT FROM orchestration.draft_publication_events e
                                      WHERE e.digest=d.digest AND e.has_receipt)
                )
                """, ct, Uuid(predecessor), Text($"v02-stage:{predecessor:N}:"), Text($"v02-stage:{predecessor:N};")) is true))
            return TaskExecutionConflict;

        if (head is not Guid)
        {
            // Legacy jobs have no head. A live predecessor must be the only live Build.
            using var command = db.Command("""
                SELECT i.run_id FROM orchestration.engineering_run_intents i
                JOIN orchestration.scheduled_jobs j ON j.job_id=i.run_id
                WHERE i.workspace_id=$1 AND i.project_id=$2 AND i.task_id=$3
                  AND i.mode=1 AND i.prompt IS NULL AND j.state NOT IN (5,6,7)
                  AND NOT EXISTS (SELECT FROM orchestration.engineering_run_supersessions s WHERE s.predecessor_run=i.run_id)
                LIMIT 2
                """, Uuid(intent.Workspace), Uuid(intent.Project), Uuid(intent.Task));
            await using var rows = await command.ExecuteReaderAsync(ct);
            if (await rows.ReadAsync(ct))
            {
                if (rows.GetGuid(0) != intent.Supersedes || await rows.ReadAsync(ct)) return TaskExecutionConflict;
            }
            else if (intent.Supersedes.HasValue) return TaskExecutionConflict;
        }
        return null;
    }

    private static async Task RecordTaskExecutionHeadAsync(Session db, EngineeringRunIntent intent, CancellationToken ct)
    {
        try
        {
            // The parent job has just been written by SaveScheduling in this transaction.
            var changed = await db.ExecuteAsync("""
                INSERT INTO orchestration.engineering_task_heads AS head (task_key, workspace_id, run_id, version)
                SELECT task_key,$2,$1,1 FROM orchestration.scheduled_jobs WHERE job_id=$1
                ON CONFLICT (task_key) DO UPDATE
                    SET run_id=EXCLUDED.run_id, version=head.version+1
                    WHERE head.workspace_id=EXCLUDED.workspace_id AND head.run_id=$3
                """, ct, Uuid(intent.Run), Uuid(intent.Workspace), Uuid(intent.Supersedes));
            if (changed != 1) throw new EngineeringTaskExecutionConflict();

            if (intent.Supersedes is { } predecessor)
                await RequireOneAsync(db, """
                    INSERT INTO orchestration.engineering_run_supersessions (predecessor_run, successor_run, task_key, workspace_id)
                    SELECT $2,$1,task_key,$3 FROM orchestration.scheduled_jobs WHERE job_id=$1
                    """, ct, Uuid(intent.Run), Uuid(predecessor), Uuid(intent.Workspace));
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.SerializationFailure)
        {
            throw new EngineeringTaskExecutionConflict();
        }
    }

    private static async Task<EngineeringRunLineage?> ReadRunLineageAsync(Session db, Guid run, CancellationToken ct)
    {
        if (!await TaskExecutionSchemaAvailableAsync(db, ct)) return null;
        using var command = db.Command("""
            SELECT h.run_id, previous.predecessor_run, next.successor_run
            FROM orchestration.scheduled_jobs j
            JOIN orchestration.engineering_task_heads h USING (task_key)
            LEFT JOIN orchestration.engineering_run_supersessions previous ON previous.successor_run=j.job_id
            LEFT JOIN orchestration.engineering_run_supersessions next ON next.predecessor_run=j.job_id
            WHERE j.job_id=$1 AND (h.run_id=j.job_id OR previous.predecessor_run IS NOT NULL OR next.successor_run IS NOT NULL)
            """, Uuid(run));
        await using var row = await command.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct) ? new(row.GetGuid(0), row.IsDBNull(1) ? null : row.GetGuid(1),
            row.IsDBNull(2) ? null : row.GetGuid(2)) : null;
    }

    private sealed class EngineeringTaskExecutionConflict : Exception;
}
