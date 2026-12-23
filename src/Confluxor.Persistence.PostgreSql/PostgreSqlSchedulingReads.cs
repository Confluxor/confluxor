using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using Confluxor.Core.Scheduling;

namespace Confluxor.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence : ISchedulingReads, IEngineeringPollReader
{
    private const string ExpiredPredicate = "state IN (2, 3) AND lease_expires_at <= statement_timestamp()";
    private const string EngineeringPredicate = """
        state IN (0, 1) AND governed AND eligible_at <= statement_timestamp()
        AND work_reference NOT LIKE 'v02-stage:%'
        AND EXISTS (SELECT FROM orchestration.clarification_events c WHERE c.job_id=j.job_id
            AND c.payload->'Inputs'->>'EngineeringPolicyDigest' IS NOT NULL)
        """;

    public Task<(bool Expired, bool Eligible)> ProbeEngineeringPollAsync(CancellationToken token) =>
        ReadAsync(async (db, ct) =>
        {
            using var query = db.Command($"""
                SELECT EXISTS (SELECT FROM orchestration.scheduled_jobs j WHERE {ExpiredPredicate}),
                       EXISTS (SELECT FROM orchestration.scheduled_jobs j WHERE {EngineeringPredicate})
                FROM orchestration.scheduler_state WHERE singleton AND format_version = 1
                """);
            bool expired;
            bool eligible;
            await using (var rows = await query.ExecuteReaderAsync(ct))
            {
                if (!await rows.ReadAsync(ct))
                    throw new InvalidOperationException("Unsupported scheduling storage format.");
                expired = rows.GetBoolean(0);
                eligible = rows.GetBoolean(1);
            }
            return (expired, eligible || !expired && await HasDueRemoteVerificationAsync(db, ct));
        }, token);

    // The existing eligibility index leads with state. Read only the existence bit.
    // A positive result is rechecked by the transition using its own database clock.
    public Task<bool> MayHaveWorkAsync(SchedulingProbe probe, CancellationToken token)
    {
        var predicate = probe switch
        {
            SchedulingProbe.Eligible => "state IN (0, 1) AND eligible_at <= statement_timestamp()",
            SchedulingProbe.Engineering => EngineeringPredicate,
            SchedulingProbe.Expired => ExpiredPredicate,
            _ => throw new ArgumentOutOfRangeException(nameof(probe))
        };
        return ReadAsync(async (db, ct) =>
        {
            if (await db.ScalarAsync($"""
                SELECT EXISTS (SELECT FROM orchestration.scheduled_jobs j WHERE {predicate})
                FROM orchestration.scheduler_state WHERE singleton AND format_version = 1
                """, ct) is not bool found)
                throw new InvalidOperationException("Unsupported scheduling storage format.");
            return found || probe == SchedulingProbe.Engineering && await HasDueRemoteVerificationAsync(db, ct);
        }, token);
    }

    public Task<JobCheckpoint> ReadCheckpointAsync(Guid id, long epoch, CancellationToken token) =>
        UseAsync(async (connection, _, ct) =>
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var db = new Session(connection, transaction);
            await CheckSchedulingFormatAsync(db, false, ct);
            ScheduledJob? job;
            using (var command = db.Command(JobSelect + " WHERE j.job_id = $1", Uuid(id)))
            await using (var reader = await command.ExecuteReaderAsync(ct))
                job = await reader.ReadAsync(ct) ? ReadJob(reader) : null;

            var current = await ReadCheckpointEventAsync(db, id, false, ct);
            var registration = await ReadCheckpointEventAsync(db, id, true, ct);
            var holds = ImmutableArray.CreateBuilder<ReservedResource>();
            if (epoch > 0)
            {
                using var command = db.Command("""
                    SELECT a.scope, a.scope_id, a.resource_kind, a.currency, a.quota_window, r.held_amount
                    FROM accounting.resource_reservations r JOIN accounting.capacity_accounts a USING (account_id)
                    WHERE r.job_id=$1 AND r.lease_epoch=$2
                    """, Uuid(id), Big(epoch));
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    holds.Add(new((CapacityScope)reader.GetInt16(0), OptionalText(reader, 1),
                        new((ResourceKind)reader.GetInt16(2), OptionalText(reader, 3), OptionalText(reader, 4)), reader.GetDecimal(5)));
            }
            var context = new JobCheckpoint(job, current, registration, holds.ToImmutable());
            context.Validate();
            await transaction.RollbackAsync(ct);
            return context;
        }, token);

    private static async Task<ClarificationEvent?> ReadCheckpointEventByIdAsync(Session db, Guid job, Guid checkpoint,
        CancellationToken token)
    {
        using var command = db.Command("""
            SELECT event_id, job_version, event_kind, payload::text FROM orchestration.clarification_events
            WHERE job_id=$1 AND event_id=$2
            """, Uuid(job), Uuid(checkpoint));
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        var value = JsonSerializer.Deserialize(reader.GetString(3), SchedulingTypes.ClarificationEvent);
        if (value is null || value.JobId != job || value.Id != checkpoint || value.Id != reader.GetGuid(0) ||
            value.Version != reader.GetInt64(1) || (short)value.Kind != reader.GetInt16(2) || await reader.ReadAsync(token))
            throw new InvalidOperationException("Inconsistent scheduling checkpoint.");
        return value;
    }

    private static async Task<ClarificationEvent?> ReadCheckpointEventAsync(Session db, Guid id, bool registered,
        CancellationToken token, bool previous = false)
    {
        var predicate = registered ? " AND event_kind=5 ORDER BY job_version LIMIT 2" :
            previous ? " ORDER BY job_version DESC LIMIT 1 OFFSET 1" : " ORDER BY job_version DESC LIMIT 1";
        using var command = db.Command("""
            SELECT event_id, job_version, event_kind, payload::text FROM orchestration.clarification_events WHERE job_id=$1
            """ + predicate, Uuid(id));
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        var value = JsonSerializer.Deserialize(reader.GetString(3), SchedulingTypes.ClarificationEvent);
        if (value is null || value.JobId != id || value.Id != reader.GetGuid(0) ||
            value.Version != reader.GetInt64(1) || (short)value.Kind != reader.GetInt16(2))
            throw new InvalidOperationException("Inconsistent scheduling checkpoint.");
        if (registered && await reader.ReadAsync(token))
            throw new InvalidOperationException("Multiple scheduling registrations for one job.");
        return value;
    }
}
