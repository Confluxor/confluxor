using System.Collections.Immutable;
using Npgsql;
using Orchestrix.Core.Observability;

namespace Orchestrix.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IOperationalEvidenceStore, IOperationalEventDeliveryStore
{
    private static async Task AppendOperationalEventsAsync(Session db, IEnumerable<OperationalEvent> changes,
        CancellationToken token)
    {
        foreach (var chunk in changes.Chunk(128))
        foreach (var group in chunk.GroupBy(e => e.Workspace ?? Guid.Empty))
        {
            // Allocate under a transactional row lock. A database sequence can issue IDs in a different
            // order from commit and leave an invisible lower ID behind a consumer's durable cursor.
            var last = (long)(await db.ScalarAsync("""
                INSERT INTO observability.operational_streams AS stream (workspace_id, last_sequence) VALUES ($1,$2)
                ON CONFLICT (workspace_id) DO UPDATE SET last_sequence = stream.last_sequence + EXCLUDED.last_sequence
                RETURNING last_sequence
                """, token, Uuid(group.Key), Big(group.Count())) ?? throw new InvalidOperationException("Missing stream."));
            var sequence = last - group.Count();
            await using var batch = db.Batch();
            foreach (var row in group)
            {
                var insert = new NpgsqlBatchCommand(row.Governance is null ? """
                    INSERT INTO observability.operational_events
                        (workspace_id, sequence, schema_version, kind, task_id, run_id, job_id, lease_epoch,
                         dispatch_id, source_id, source_version, state, reason, observed_at, trace_id, span_id, reserved, held, actual)
                    VALUES ($1,$2,1,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18)
                    """ : """
                    INSERT INTO observability.operational_events
                        (workspace_id, sequence, schema_version, kind, task_id, run_id, job_id, lease_epoch,
                         dispatch_id, source_id, source_version, state, reason, observed_at, trace_id, span_id,
                         reserved, held, actual, governance)
                    VALUES ($1,$2,1,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19)
                    """);
                insert.Parameters.AddRange(new NpgsqlParameter[] { Uuid(group.Key), Big(++sequence), Text(row.Kind), Uuid(row.TaskId), Uuid(row.Run),
                    Uuid(row.Job), Big(row.LeaseEpoch), Uuid(row.Dispatch), Uuid(row.SourceId), Big(row.SourceVersion),
                    NullableInt(row.State), NullableInt(row.Reason), Time(row.ObservedAt), Text(row.TraceId), Text(row.SpanId),
                    Number(row.Reserved), Number(row.Held), Number(row.Actual) });
                if (row.Governance is { } attribution)
                    insert.Parameters.Add(Json(SerializeAttribution(attribution)));
                batch.BatchCommands.Add(insert);
            }
            if (await batch.ExecuteNonQueryAsync(token) != group.Count())
                throw new InvalidOperationException("The operational evidence batch could not be recorded.");
        }
    }

    /// <summary>Record the trusted process's applied configuration before accepting work.</summary>
    public Task RecordControlProfileAsync(Guid processInstance, bool admissionEnabled, bool dispatchEnabled,
        bool publicationEnabled, int disabledProviderCount, string policyDigest, Guid? deployment, CancellationToken token)
    {
        ValidateId(processInstance);
        if (disabledProviderCount is < 0 or > 128) throw new ArgumentOutOfRangeException(nameof(disabledProviderCount));
        var switches = (admissionEnabled ? 1 : 0) | (dispatchEnabled ? 2 : 0) | (publicationEnabled ? 4 : 0);
        return UseAsync(async (connection, markCommitting, ct) =>
        {
            await using var tx = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, tx);
            await CheckSchedulingFormatAsync(db, true, ct);
            var prior = await db.ScalarAsync("""
                SELECT state=$2 AND reason=$3 AND governance->>'policyDigest'=$4
                    AND (governance->>'deployment')::uuid IS NOT DISTINCT FROM $5 FROM observability.operational_events
                WHERE kind='control-profile' AND source_id=$1
                """, ct, Uuid(processInstance), Int(switches), Int(disabledProviderCount), Text(policyDigest), Uuid(deployment));
            if (prior is false) throw new InvalidOperationException("Conflicting operational control profile.");
            if (prior is not true)
            {
                var now = (DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", ct))!;
                var observation = new OperationalEvent(0, 1, "control-profile", null, null, null, null, null,
                    null, processInstance, null, switches, disabledProviderCount, new DateTimeOffset(now), default, null, null)
                {
                    Governance = new(GovernanceRule.DeploymentControls, GovernanceOutcome.Changed, processInstance,
                        PolicyDigest: policyDigest, After: switches, Deployment: deployment)
                };
                await AppendOperationalEventsAsync(db, [observation], ct);
            }
            markCommitting();
            await tx.CommitAsync(ct);
            return true;
        }, token);
    }

    public Task<ImmutableArray<OperationalEvent>> ReadEventsAsync(Guid workspace, Guid? task, long after, int limit,
        DateTimeOffset since, CancellationToken token) => ReadScopedEventsAsync(workspace, task, null, after, limit, since, token);

    public Task<ImmutableArray<OperationalEvent>> ReadRunEventsAsync(Guid workspace, Guid task, Guid run, long after, int limit,
        DateTimeOffset since, CancellationToken token)
    {
        ValidateId(task);
        ValidateId(run);
        return ReadScopedEventsAsync(workspace, task, run, after, limit, since, token);
    }

    private Task<ImmutableArray<OperationalEvent>> ReadScopedEventsAsync(Guid workspace, Guid? task, Guid? run, long after,
        int limit, DateTimeOffset since, CancellationToken token)
    {
        ValidatePage(workspace, after, limit);
        if (task.HasValue) ValidateId(task.Value);
        return ReadAsync((db, cancellation) => ReadEventPageAsync(db, workspace, task, run, after, limit,
            since.ToUniversalTime(), cancellation), token);
    }

    private static void ValidatePage(Guid workspace, long after, int limit)
    {
        ValidateId(workspace);
        ArgumentOutOfRangeException.ThrowIfNegative(after);
        if (limit is < 1 or > 512) throw new ArgumentOutOfRangeException(nameof(limit));
    }

    private static NpgsqlParameter NullableInt(int? value) => Param(NpgsqlTypes.NpgsqlDbType.Integer, value);

    private static async Task<ImmutableArray<OperationalEvent>> ReadEventPageAsync(Session db, Guid workspace,
        Guid? task, Guid? run, long after, int limit, DateTimeOffset? since, CancellationToken token)
    {
        using var cmd = db.Command("""
            SELECT sequence,schema_version,kind,workspace_id,task_id,run_id,job_id,lease_epoch,dispatch_id,
                   source_id,source_version,state,reason,observed_at,persisted_at,trace_id,span_id,reserved,held,actual
            FROM observability.operational_events WHERE workspace_id=$1 AND sequence>$2
              AND ($3 IS NULL OR task_id=$3) AND ($4 IS NULL OR run_id=$4)
              AND ($5 IS NULL OR persisted_at >= $5)
            ORDER BY sequence LIMIT $6
            """, Uuid(workspace), Big(after), Uuid(task), Uuid(run), Time(since), Int(limit));
        var events = ImmutableArray.CreateBuilder<OperationalEvent>();
        await using var reader = await cmd.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
            events.Add(new(reader.GetInt64(0), reader.GetInt16(1), reader.GetString(2), reader.GetGuid(3),
                Optional<Guid>(reader, 4), Optional<Guid>(reader, 5), Optional<Guid>(reader, 6), Optional<long>(reader, 7),
                Optional<Guid>(reader, 8), Optional<Guid>(reader, 9), Optional<long>(reader, 10), Optional<int>(reader, 11),
                Optional<int>(reader, 12), reader.GetFieldValue<DateTimeOffset>(13), reader.GetFieldValue<DateTimeOffset>(14),
                OptionalText(reader, 15), OptionalText(reader, 16))
                { Reserved = Optional<decimal>(reader, 17), Held = Optional<decimal>(reader, 18), Actual = Optional<decimal>(reader, 19) });
        return events.ToImmutable();
    }

    private static T? Optional<T>(NpgsqlDataReader reader, int index) where T : struct =>
        reader.IsDBNull(index) ? null : reader.GetFieldValue<T>(index);

    public Task<OperationalDeliveryBatch> ReadDeliveryAsync(Guid workspace, Guid destination, int limit, CancellationToken token)
    {
        ValidatePage(workspace, 0, limit);
        ValidateId(destination);
        return UseAsync(async (connection, markCommitting, ct) =>
        {
            // One snapshot can establish that an existing consumer has no retained work.
            // A later commit remains eligible on the next poll. Registration, offers and
            // acknowledgements still go through the transactional path.
            using (var idle = new Session(connection, null).Command("""
                SELECT c.cursor_value, c.expired FROM observability.operational_consumers c
                WHERE c.workspace_id=$1 AND c.destination_id=$2 AND NOT EXISTS (
                    SELECT FROM observability.operational_events e
                    WHERE e.workspace_id=c.workspace_id AND e.sequence>c.cursor_value)
                """, Uuid(workspace), Uuid(destination)))
            await using (var reader = await idle.ExecuteReaderAsync(ct))
            {
                if (await reader.ReadAsync(ct))
                    return new OperationalDeliveryBatch(reader.GetInt64(0), reader.GetInt64(1), []);
            }
            await using var tx = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, tx);
            await db.ExecuteAsync("""
                INSERT INTO observability.operational_consumers (workspace_id,destination_id) VALUES ($1,$2)
                ON CONFLICT DO NOTHING
                """, ct, Uuid(workspace), Uuid(destination));
            long cursor;
            long expired;
            using (var cmd = db.Command("""
                SELECT cursor_value, expired FROM observability.operational_consumers
                WHERE workspace_id=$1 AND destination_id=$2 FOR UPDATE
                """, Uuid(workspace), Uuid(destination)))
            await using (var reader = await cmd.ExecuteReaderAsync(ct))
            {
                if (!await reader.ReadAsync(ct)) throw new InvalidOperationException("Missing consumer.");
                cursor = reader.GetInt64(0);
                expired = reader.GetInt64(1);
            }
            var events = await ReadEventPageAsync(db, workspace, null, null, cursor, limit, null, ct);
            if (!events.IsEmpty)
                await db.ExecuteAsync("""
                    UPDATE observability.operational_consumers SET offered_through=greatest(offered_through,$3)
                    WHERE workspace_id=$1 AND destination_id=$2 AND offered_through<$3
                    """, ct, Uuid(workspace), Uuid(destination), Big(events[^1].Sequence));
            markCommitting();
            await tx.CommitAsync(ct);
            return new OperationalDeliveryBatch(cursor, expired, events);
        }, token);
    }

    public Task<bool> AcknowledgeDeliveryAsync(Guid workspace, Guid destination, long expectedCursor, long nextCursor,
        CancellationToken token)
    {
        ValidatePage(workspace, expectedCursor, 1);
        ValidateId(destination);
        if (nextCursor <= expectedCursor) throw new ArgumentOutOfRangeException(nameof(nextCursor));
        return UseAsync(async (connection, markCommitting, ct) =>
        {
            await using var tx = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, tx);
            var updated = await db.ExecuteAsync("""
                UPDATE observability.operational_consumers SET cursor_value=$4
                WHERE workspace_id=$1 AND destination_id=$2 AND cursor_value=$3 AND offered_through >= $4 AND EXISTS (
                    SELECT FROM observability.operational_events WHERE workspace_id=$1 AND sequence=$4)
                """, ct, Uuid(workspace), Uuid(destination), Big(expectedCursor), Big(nextCursor));
            markCommitting();
            await tx.CommitAsync(ct);
            return updated == 1;
        }, token);
    }

    // This dedicated two-integer advisory key orders only retention with exact hot-window handoffs.
    // Pruning takes it before reading candidate rows and never takes a scheduler or stream lock.
    private const int HotRetentionLockClass = 0x4f525852;
    private const int HotRetentionLockKey = 1;

    private static Task<int> HoldRetentionAsync(Session db, bool prune, CancellationToken token) =>
        db.ExecuteAsync(prune ? "SELECT pg_catalog.pg_advisory_xact_lock($1,$2)" :
            "SELECT pg_catalog.pg_advisory_xact_lock_shared($1,$2)", token, Int(HotRetentionLockClass), Int(HotRetentionLockKey));

    internal static async Task<bool> HoldProviderEvidenceWindowAsync(Session db, Guid workspace, CancellationToken token)
    {
        await HoldRetentionAsync(db, prune: false, token);
        return await db.ScalarAsync("""
            SELECT last_sequence FROM observability.operational_streams WHERE workspace_id=$1 FOR NO KEY UPDATE
            """, token, Uuid(workspace)) is long;
    }

    public Task<int> PruneEventsAsync(DateTimeOffset cutoff, int limit, CancellationToken token)
    {
        if (limit is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(limit));
        return UseAsync(async (connection, markCommitting, ct) =>
        {
            await using var tx = await connection.BeginTransactionAsync(ct);
            var db = new Session(connection, tx);
            await HoldRetentionAsync(db, prune: true, ct);
            // Count expiry against each registered destination's current acknowledgement in the same transaction.
            // Maintenance cannot remove a task's authoritative settlement, membership, input or review receipts.
            var count = (long)(await db.ScalarAsync("""
                WITH candidate AS (
                    SELECT workspace_id,sequence FROM observability.operational_events
                    WHERE kind <> 'security-decision' AND persisted_at < LEAST($1,clock_timestamp() - interval '1 hour')
                    ORDER BY persisted_at,workspace_id,sequence LIMIT $2
                ), removed AS (
                    DELETE FROM observability.operational_events e USING candidate c
                    WHERE e.workspace_id=c.workspace_id AND e.sequence=c.sequence
                    RETURNING e.workspace_id,e.sequence
                ), counted AS (
                    UPDATE observability.operational_consumers c SET expired=c.expired +
                       (SELECT count(*) FROM removed r WHERE r.workspace_id=c.workspace_id AND r.sequence>c.cursor_value)
                    WHERE EXISTS (SELECT FROM removed r WHERE r.workspace_id=c.workspace_id AND r.sequence>c.cursor_value)
                )
                SELECT count(*) FROM removed
                """, ct, Time(cutoff.ToUniversalTime()), Int(limit)))!;
            markCommitting();
            await tx.CommitAsync(ct);
            return checked((int)count);
        }, token);
    }
}
