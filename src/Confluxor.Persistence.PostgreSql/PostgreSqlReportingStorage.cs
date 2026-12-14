using System.Collections.Immutable;
using System.Text;
using Npgsql;
using NpgsqlTypes;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : IReportingEvidenceStore, IReportingReleaseStorage
{
    public Task<ImmutableArray<ReportingEntry>> ReadReportingAsync(Guid workspace, CancellationToken token) =>
        UseAsync(async (connection, _, cancellation) =>
        {
            await using var command = new NpgsqlCommand("SELECT event_id, kind, logical_id, revision, recorded_at, payload::text FROM observability.reporting_events WHERE workspace_id = $1 ORDER BY recorded_at,event_id LIMIT 20001", connection);
            command.Parameters.Add(Uuid(workspace));
            var entries = ImmutableArray.CreateBuilder<ReportingEntry>();
            long payloadBytes = 0;
            await using var reader = await command.ExecuteReaderAsync(cancellation);
            while (await reader.ReadAsync(cancellation))
            {
                if (entries.Count >= 20000 || reader.GetString(5).Length > 262144 || (payloadBytes += Encoding.UTF8.GetByteCount(reader.GetString(5))) > 16777216) throw new InvalidOperationException("Reporting history bound exceeded.");
                entries.Add(new(workspace, reader.GetGuid(0), (ReportingEntryKind)reader.GetInt16(1), reader.GetGuid(2),
                    reader.GetInt64(3), reader.GetFieldValue<DateTimeOffset>(4), reader.GetString(5)));
            }
            return entries.ToImmutable();
        }, token);

    public Task<ReportingWriteStatus> AppendReportingAsync(ReportingEntry entry, long expectedRevision,
        Func<SchedulingTransaction, bool> authorize, CancellationToken token) =>
        AppendReportingEntryAsync(entry, expectedRevision, null, authorize, token);

    public Task<ReportingWriteStatus> AppendSelectedReleaseAsync(ReportingEntry entry, long expectedRevision,
        WorkspaceProjection.OutcomeReport selected, Func<SchedulingTransaction, bool> authorize, CancellationToken token)
    {
        if (entry.Kind != ReportingEntryKind.Release || selected.Workspace != entry.Workspace || selected.Scope != "aggregate")
            throw new ArgumentException("Unbound reporting release.");
        return AppendReportingEntryAsync(entry, expectedRevision, selected, authorize, token);
    }

    private Task<ReportingWriteStatus> AppendReportingEntryAsync(ReportingEntry entry, long expectedRevision,
        WorkspaceProjection.OutcomeReport? selected, Func<SchedulingTransaction, bool> authorize, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(authorize);
        if (entry.Workspace == Guid.Empty || entry.EventId == Guid.Empty || entry.LogicalId == Guid.Empty ||
            !Enum.IsDefined(entry.Kind) || expectedRevision is < 0 or long.MaxValue || entry.RecordedAt.Offset != TimeSpan.Zero || entry.PayloadJson is null || entry.Revision != expectedRevision + 1 ||
            Encoding.UTF8.GetByteCount(entry.PayloadJson) > 262144)
            throw new ArgumentException("Invalid reporting entry.");
        return UseAsync(async (connection, markCommitting, cancellation) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(cancellation);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, true, cancellation);
            if (selected != null && selected.SchedulerVersion != await SchedulingRevisionAsync(db, cancellation))
                return ReportingWriteStatus.Conflict;
            var snapshot = await LoadSchedulingAsync(db, cancellation);
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var now = new DateTimeOffset((DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", cancellation))!);
            if (!Current(now))
                return ReportingWriteStatus.Denied;
            // Signal payloads have a validated task identity. Fence redaction under the same scheduler lock.
            if (entry.Kind == ReportingEntryKind.Signal && await db.ScalarAsync("""
                SELECT EXISTS (SELECT FROM observability.reporting_events WHERE workspace_id=$1 AND kind=2
                    AND logical_id=($2::jsonb->'signal'->>'task')::uuid)
                """, cancellation, Uuid(entry.Workspace), Text(entry.PayloadJson)) is true)
                return ReportingWriteStatus.Denied;
            var replay = await db.ScalarAsync("""
                SELECT kind=$3 AND logical_id=$4 AND revision=$5 AND payload=$6::jsonb AND recorded_at=$7
                FROM observability.reporting_events WHERE workspace_id=$1 AND event_id=$2
                """, cancellation, Uuid(entry.Workspace), Uuid(entry.EventId), new NpgsqlParameter { NpgsqlDbType=NpgsqlDbType.Smallint, Value=(short)entry.Kind },
                Uuid(entry.LogicalId), new NpgsqlParameter { NpgsqlDbType=NpgsqlDbType.Bigint, Value=entry.Revision }, Text(entry.PayloadJson), Time(entry.RecordedAt));
            if (replay is bool same)
            {
                if (!same) return ReportingWriteStatus.Conflict;
                return await StillCurrentAsync() ? ReportingWriteStatus.AlreadyApplied : ReportingWriteStatus.Denied;
            }
            var current = (long)(await db.ScalarAsync("SELECT COALESCE(MAX(revision),0) FROM observability.reporting_events WHERE workspace_id=$1 AND kind=$2 AND logical_id=$3",
                cancellation, Uuid(entry.Workspace), new NpgsqlParameter { NpgsqlDbType=NpgsqlDbType.Smallint, Value=(short)entry.Kind }, Uuid(entry.LogicalId)))!;
            if (current != expectedRevision) return ReportingWriteStatus.Conflict;
            await db.ExecuteAsync("""
                INSERT INTO observability.reporting_events(workspace_id,event_id,kind,logical_id,revision,recorded_at,payload)
                VALUES($1,$2,$3,$4,$5,$6,$7::jsonb)
                """, cancellation, Uuid(entry.Workspace), Uuid(entry.EventId), new NpgsqlParameter { NpgsqlDbType=NpgsqlDbType.Smallint, Value=(short)entry.Kind },
                Uuid(entry.LogicalId), new NpgsqlParameter { NpgsqlDbType=NpgsqlDbType.Bigint, Value=entry.Revision }, Time(entry.RecordedAt), Text(entry.PayloadJson));
            // Named-access audit rows and immutable aggregate release insertions do not alter source facts.
            // Signal and redaction changes must invalidate previously selected report bytes.
            if (entry.Kind is ReportingEntryKind.Signal or ReportingEntryKind.Redaction)
                await AdvanceSchedulingVersionAsync(db, now, cancellation);
            // Roll back a locally prepared event if the request authority was withdrawn while SQL was pending.
            if (!await StillCurrentAsync())
                return ReportingWriteStatus.Denied;
            markCommitting();
            await transaction.CommitAsync(cancellation);
            return ReportingWriteStatus.Applied;

            bool Current(DateTimeOffset instant) => authorize(new SchedulingTransaction(snapshot, instant)) &&
                (selected == null || selected.WithinValidity(instant, TimeSpan.Zero) &&
                    selected.WithinValidity(now, System.Diagnostics.Stopwatch.GetElapsedTime(started)));

            async Task<bool> StillCurrentAsync()
            {
                // The writer lock preserves the source rows while time-based authority continues to expire.
                var currentTime = new DateTimeOffset((DateTime)(await db.ScalarAsync("SELECT clock_timestamp()", cancellation))!);
                return currentTime >= now && Current(currentTime);
            }
        }, token);
    }

    public Task<int> PruneReportingAsync(Guid workspace, DateTimeOffset beforeUtc, CancellationToken token) =>
        UseAsync(async (connection, markCommitting, cancellation) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(cancellation);
            var db = new Session(connection, transaction);
            // Wait for reporting-table maintenance before taking the shared scheduler write fence.
            await db.ExecuteAsync("LOCK TABLE observability.reporting_events IN ROW EXCLUSIVE MODE", cancellation);
            await CheckSchedulingFormatAsync(db, true, cancellation);
            // Expire a whole correction chain when its oldest record expires; never retain expired payloads or orphan correction links.
            var count = await db.ExecuteAsync("""
                DELETE FROM observability.reporting_events e WHERE workspace_id=$1 AND EXISTS (
                    SELECT FROM observability.reporting_events live WHERE live.workspace_id=e.workspace_id
                    AND live.kind=e.kind AND live.logical_id=e.logical_id AND live.recorded_at < $2)
                """, cancellation, Uuid(workspace), Time(beforeUtc));
            if (count > 0) await AdvanceSchedulingVersionAsync(db, await DirectoryClockAsync(db, cancellation), cancellation);
            markCommitting();
            await transaction.CommitAsync(cancellation);
            return count;
        }, token);
}
