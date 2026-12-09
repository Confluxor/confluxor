using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IOperationalSnapshotReader
{
    // The scheduler validates shared global/provider accounts and historically confirmed reservations
    // across workspaces. Admit the existing coherent snapshot only under a fixed resource budget.
    // Each entry mirrors a relation hydrated by LoadSchedulingAsync. Include joined task metadata.
    private static readonly string[] OperationalRelations = [
        "accounting.capacity_accounts", "accounting.global_funding_ceilings", "orchestration.scheduled_jobs", "accounting.resource_reservations",
        "accounting.settlement_events", "orchestration.clarification_events", "orchestration.workspace_membership_events",
        "orchestration.work_sources", "accounting.member_credit_events", "orchestration.draft_publication_events",
        "orchestration.draft_publication_intents", "orchestration.tasks"
    ];

    public Task<bool> HasOperationalGrantAsync(Guid workspace, Guid principal, bool administrator, CancellationToken token) =>
        ReadAsync(async (db, ct) =>
            await db.ScalarAsync("""
                SELECT member_status=$3 AND (NOT $4 OR member_role=$5)
                FROM orchestration.workspace_membership_events
                WHERE workspace_id=$1 AND principal_id=$2 ORDER BY revision DESC LIMIT 1
                """, ct, Uuid(workspace), Uuid(principal), Small((short)MembershipStatus.Active), Bool(administrator),
                Small((short)WorkspaceRole.Administrator)) is true, token);

    public Task<SchedulingSnapshot> ReadOperationalSnapshotAsync(int maximumRows, int maximumBytes, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumRows);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);
        return UseAsync(async (connection, markCommitting, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
            var db = new Session(connection, transaction);
            await db.ExecuteAsync("SET TRANSACTION READ ONLY", ct);
            await CheckSchedulingFormatAsync(db, false, ct);
            // Stop counting at the first over-budget row. Compute decoded byte lengths only if the
            // row limit passed. No payload crosses the connection during admission.
            var union = string.Join(" UNION ALL ", OperationalRelations.Select(table => $"SELECT 1 FROM {table}"));
            var rows = await db.ScalarAsync($"SELECT count(*) FROM ({union} LIMIT $1) bounded", ct, Big((long)maximumRows + 1));
            if (rows is not long count || count > maximumRows) throw new OperationalQueryCapacityException();
            long remaining = maximumBytes;
            foreach (var table in OperationalRelations)
            {
                var bytes = await db.ScalarAsync($"SELECT coalesce(sum(octet_length(row_to_json(r)::text)),0) FROM {table} r", ct);
                if (bytes is not long size || size > remaining) throw new OperationalQueryCapacityException();
                remaining -= size;
            }
            var snapshot = await LoadSchedulingAsync(db, ct);
            _ = new SchedulingTransaction(snapshot, DateTimeOffset.UnixEpoch);
            await transaction.RollbackAsync(ct);
            return snapshot;
        }, token);
    }

    public sealed record WorkflowDay(DateOnly TerminalDayUtc, int EligibleTerminalRuns, int UnclassifiedOutcomes, int Completed, int Failed, int Cancelled,
        int ElapsedSamples, double? ElapsedSumMs, double? ElapsedMinMs, double? ElapsedMaxMs,
        double? ElapsedP50Ms, double? ElapsedP95Ms, double? ElapsedP99Ms)
    {
        public int MissingElapsedEvidence => EligibleTerminalRuns - ElapsedSamples;
        public bool SmallSample => ElapsedSamples < 20;
    }

    public Task<List<WorkflowDay>> ReadWorkflowDaysAsync(Guid workspace, DateTimeOffset from, DateTimeOffset until,
        CancellationToken token) =>
        ReadAsync(async (db, ct) =>
        {
            using var command = db.Command("""
                WITH terminal AS MATERIALIZED (
                    SELECT workspace_id,task_id,run_id,sequence,state,reason,persisted_at
                    FROM observability.operational_events
                    WHERE workspace_id=$1 AND persisted_at >= $2 AND persisted_at < $3
                      AND kind='job' AND job_id=run_id AND state IN(5,6,7) LIMIT 4097
                ), cohort AS (
                    SELECT t.*,a.admitted_at FROM terminal t
                    LEFT JOIN LATERAL (
                        SELECT persisted_at AS admitted_at FROM observability.operational_events
                        WHERE workspace_id=t.workspace_id AND task_id=t.task_id AND run_id=t.run_id AND job_id=t.run_id
                          AND kind='clarification' AND state=5 AND sequence<t.sequence ORDER BY sequence LIMIT 1
                    ) a ON true
                    WHERE NOT EXISTS (
                        SELECT 1 FROM observability.operational_events prev
                        WHERE prev.workspace_id=t.workspace_id AND prev.task_id=t.task_id AND prev.run_id=t.run_id AND prev.job_id=t.run_id
                          AND prev.kind='job' AND prev.state IN(5,6,7) AND prev.sequence<t.sequence
                    )
                ), durations AS (
                    SELECT (persisted_at AT TIME ZONE 'UTC')::date AS day,state,reason,
                        CASE WHEN persisted_at>=admitted_at THEN extract(epoch FROM persisted_at-admitted_at)::float8*1000 END AS ms
                    FROM cohort
                )
                SELECT day,count(*) FILTER(WHERE state=5 AND reason=0),count(*) FILTER(WHERE state=7 OR (state=5 AND reason<>0)),
                    count(*) FILTER(WHERE state=6),count(ms),sum(ms),min(ms),max(ms),
                    percentile_cont(.50) WITHIN GROUP(ORDER BY ms),percentile_cont(.95) WITHIN GROUP(ORDER BY ms),
                    percentile_cont(.99) WITHIN GROUP(ORDER BY ms), (SELECT count(*) FROM terminal),
                    count(*),count(*) FILTER(WHERE state=5 AND reason IS NULL)
                FROM durations GROUP BY day
                UNION ALL SELECT NULL,0,0,0,0,NULL,NULL,NULL,NULL,NULL,NULL,4097,0,0
                    WHERE (SELECT count(*) FROM terminal)>4096
                ORDER BY day
                """, Uuid(workspace), Time(from), Time(until));
            var days = new List<WorkflowDay>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (reader.GetInt64(11) > 4096) throw new OperationalQueryCapacityException();
                double? Ms(int index) => reader.IsDBNull(index) ? null : reader.GetDouble(index);
                days.Add(new(reader.GetFieldValue<DateOnly>(0), (int)reader.GetInt64(12), (int)reader.GetInt64(13),
                    (int)reader.GetInt64(1), (int)reader.GetInt64(2),
                    (int)reader.GetInt64(3), (int)reader.GetInt64(4), Ms(5), Ms(6), Ms(7), Ms(8), Ms(9), Ms(10)));
            }
            return days;
        }, token);

    public sealed record JobTiming(Guid Job, DateTimeOffset? AdmittedAt, DateTimeOffset? FirstLeaseAt, DateTimeOffset? TerminalAt,
        double? ElapsedMs, double? AdmissionToFirstClaimMs, double? ObservedQueueMs, double? ObservedClarificationMs);

    public Task<List<JobTiming>> ReadJobTimingsAsync(Guid workspace, Guid task, Guid run, CancellationToken token) =>
        ReadAsync(async (db, ct) =>
        {
            // Bound retained event work before window aggregation. Never calculate time from a truncated prefix.
            using var command = db.Command("""
                WITH scoped AS MATERIALIZED (
                    SELECT sequence, job_id, kind, state, persisted_at FROM observability.operational_events
                    WHERE workspace_id=$1 AND task_id=$2 AND run_id=$3 AND job_id IS NOT NULL
                      AND (kind='job' OR (kind='clarification' AND state=$4)) ORDER BY sequence LIMIT 4097
                ), jobs AS (
                    SELECT *, lead(persisted_at) OVER (PARTITION BY job_id ORDER BY sequence) AS next_time
                    FROM scoped WHERE kind='job'
                ), admitted AS (
                    SELECT job_id, min(persisted_at) AS admission FROM scoped WHERE kind='clarification' GROUP BY job_id
                )
                SELECT j.job_id,a.admission,min(j.persisted_at) FILTER (WHERE j.state IN (2,3)),
                    min(j.persisted_at) FILTER (WHERE j.state IN (5,6,7)),
                    sum(extract(epoch FROM (j.next_time-j.persisted_at))*1000) FILTER (WHERE j.state IN (0,1)),
                    sum(extract(epoch FROM (j.next_time-j.persisted_at))*1000) FILTER (WHERE j.state=8),
                    bool_and(j.next_time IS NULL OR j.next_time>=j.persisted_at), (SELECT count(*) FROM scoped)
                FROM jobs j LEFT JOIN admitted a USING(job_id)
                GROUP BY j.job_id,a.admission ORDER BY j.job_id
                """, Uuid(workspace), Uuid(task), Uuid(run), Int((int)ClarificationEventKind.Registered));
            var timings = new List<JobTiming>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (reader.GetInt64(7) > 4096) throw new OperationalQueryCapacityException();
                var admitted = OptionalTime(reader, 1);
                var lease = OptionalTime(reader, 2);
                var terminal = OptionalTime(reader, 3);
                var valid = admitted.HasValue && reader.GetBoolean(6);
                timings.Add(new(reader.GetGuid(0), admitted, lease, terminal,
                    valid && terminal >= admitted ? (terminal - admitted)?.TotalMilliseconds : null,
                    valid && lease >= admitted ? (lease - admitted)?.TotalMilliseconds : null,
                    valid && !reader.IsDBNull(4) ? (double)reader.GetDecimal(4) : null,
                    valid && !reader.IsDBNull(5) ? (double)reader.GetDecimal(5) : null));
            }
            return timings;
        }, token);
}
