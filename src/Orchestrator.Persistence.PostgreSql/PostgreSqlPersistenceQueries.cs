using System.Collections.Immutable;
using Npgsql;
using NpgsqlTypes;
using Orchestrator.Core;
using Orchestrator.Core.Persistence;

namespace Orchestrator.Persistence.PostgreSql;

public sealed partial class PostgreSqlOrchestrationPersistence
{
    private const string ExecutionProjection = """
        SELECT e.execution_id, t.task_id, t.project_id, e.provider_id, e.mode, e.created_at,
               e.state, e.version, e.finished_at, a.attempt_id, a.started_at, c.evidence,
               u.execution_id, u.attempts, u.duration_ticks, u.local_compute_slots,
               u.input_tokens, u.cached_input_tokens, u.cache_write_input_tokens, u.output_tokens,
               u.reasoning_output_tokens, u.additional_usage_credits, u.prepaid_amount, u.prepaid_currency,
               u.metered_amount, u.metered_currency
        FROM orchestration.executions e JOIN orchestration.tasks t USING (task_key)
        LEFT JOIN orchestration.execution_attempts a USING (execution_id)
        LEFT JOIN observability.execution_completions c USING (execution_id)
        LEFT JOIN accounting.execution_consumption u USING (execution_id)
        """;

    public async Task<ExecutionRecord?> GetExecutionAsync(Guid executionId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateId(executionId);
        return await ReadAsync((db, token) => LoadExecutionAsync(db, executionId, token), cancellationToken);
    }

    public async Task<HistoryPage<ExecutionRecord, HistoryCursor>> ReadExecutionHistoryAsync(string taskId,
        string? projectId, HistoryQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateScope(taskId, projectId);
        ArgumentNullException.ThrowIfNull(query);
        return await UseAsync(async (connection, _, token) =>
        {
            using var command = ExecutionHistoryCommand(connection, taskId, projectId, query);
            return await PageAsync(command, query.Limit, ReadExecution, row => row.HistoryKey, token);
        }, cancellationToken);
    }

    internal static NpgsqlCommand ExecutionHistoryCommand(NpgsqlConnection connection, string taskId, string? projectId,
        HistoryQuery query) => new Session(connection, null).Command(ExecutionProjection + """

            WHERE t.task_id = $1 AND t.project_id IS NOT DISTINCT FROM $2
              AND ($3 IS NULL OR (e.created_at, e.execution_id) < ($3, $4))
            ORDER BY e.created_at DESC, e.execution_id DESC LIMIT $5
            """, Text(taskId), Text(projectId), Time(query.Before?.Timestamp), Uuid(query.Before?.Id), Big(query.Limit + 1));

    public async Task<HistoryPage<PersistedStageEvidence, StageHistoryQuery>> ReadStageHistoryAsync(Guid executionId,
        StageHistoryQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateId(executionId);
        ArgumentNullException.ThrowIfNull(query);
        return await ReadAsync(async (db, token) =>
        {
            using var command = db.Command("""
                SELECT sequence, stage, outcome, recorded_at, reason FROM observability.execution_stages
                WHERE execution_id = $1 AND sequence > $2 ORDER BY sequence LIMIT $3
                """, Uuid(executionId), Big(query.AfterSequence), Big(query.Limit + 1));
            return await PageAsync(command, query.Limit, row => new PersistedStageEvidence(executionId, row.GetInt64(0), ReadStage(row)),
                row => new StageHistoryQuery(query.Limit, row.Sequence), token);
        }, cancellationToken);
    }

    public async Task<HistoryPage<ProviderQuotaObservation, HistoryCursor>> ReadQuotaHistoryAsync(string providerId,
        HistoryQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateIdentifier(providerId);
        ArgumentNullException.ThrowIfNull(query);
        return await ReadAsync(async (db, token) =>
        {
            using var command = db.Command("""
                SELECT observation_id, recorded_at, execution_id, stage, evidence FROM observability.quota_observations
                WHERE provider_id = $1 AND ($2 IS NULL OR (recorded_at, observation_id) < ($2, $3))
                ORDER BY recorded_at DESC, observation_id DESC LIMIT $4
                """, Text(providerId), Time(query.Before?.Timestamp), Uuid(query.Before?.Id), Big(query.Limit + 1));
            return await PageAsync(command, query.Limit,
                row => new ProviderQuotaObservation(row.GetGuid(0), providerId, row.GetFieldValue<DateTimeOffset>(1),
                    PersistenceEvidence.Decode<CoordinatedQuotaEvidence>(row.GetString(4)),
                    NullableValue<Guid>(row, 2), (ExecutionStage?)NullableValue<short>(row, 3)),
                row => row.HistoryKey, token);
        }, cancellationToken);
    }

    private static async Task<ExecutionRecord?> LockExecutionAsync(Session db, Guid id, CancellationToken token)
    {
        if (await db.ScalarAsync("""
            SELECT execution_id FROM orchestration.executions WHERE execution_id = $1 FOR NO KEY UPDATE
            """, token, Uuid(id)) is null)
            return null;

        // After blocking on the lock, use a fresh READ COMMITTED snapshot for the joined evidence.
        return await LoadExecutionAsync(db, id, token);
    }

    private static async Task<ExecutionRecord?> LoadExecutionAsync(Session db, Guid id, CancellationToken token)
    {
        using var command = db.Command(ExecutionProjection + " WHERE e.execution_id = $1", Uuid(id));
        await using var row = await command.ExecuteReaderAsync(token);
        return await row.ReadAsync(token) ? ReadExecution(row) : null;
    }

    private static ExecutionRecord ReadExecution(NpgsqlDataReader row)
    {
        var record = new ExecutionRecord(row.GetGuid(0), row.GetString(1), NullableString(row, 2), row.GetString(3),
            (ExecutionMode)row.GetInt16(4), row.GetFieldValue<DateTimeOffset>(5));
        if (NullableValue<Guid>(row, 9) is { } attempt)
            record = record.Start(record.Version, attempt, row.GetFieldValue<DateTimeOffset>(10));

        if (NullableValue<DateTimeOffset>(row, 8) is { } finished)
        {
            if (row.IsDBNull(11) || row.IsDBNull(12))
                throw new InvalidOperationException("Missing terminal execution evidence.");
            var summary = PersistenceEvidence.Decode<CompletionEvidence>(row.GetString(11));
            record = record.Finish(record.Version, finished, summary.Restore((PersistedExecutionState)row.GetInt16(6),
                ReadConsumption(row)));
        }
        if ((short)record.State != row.GetInt16(6) || record.Version != row.GetInt64(7))
            throw new InvalidOperationException("The persisted execution state is inconsistent.");
        return record;
    }

    private static ObservedExecutionResources ReadConsumption(NpgsqlDataReader row) => new()
    {
        Attempts = NullableValue<short>(row, 13),
        Duration = NullableValue<long>(row, 14) is { } duration ? TimeSpan.FromTicks(duration) : null,
        LocalComputeSlots = NullableValue<int>(row, 15),
        Tokens = NullableValue<long>(row, 16) is { } input
            ? new(input, row.GetInt64(17), NullableValue<long>(row, 18), row.GetInt64(19), NullableValue<long>(row, 20))
            : null,
        AdditionalUsageCredits = NullableValue<decimal>(row, 21),
        PrepaidCreditDebit = NullableValue<decimal>(row, 22) is { } debit ? new(debit, row.GetString(23)) : null,
        MeteredSpend = NullableValue<decimal>(row, 24) is { } spend ? new(spend, row.GetString(25)) : null
    };

    private static Task<int> InsertConsumptionAsync(Session db, Guid id, ObservedExecutionResources usage,
        CancellationToken token) => db.ExecuteAsync("""
        INSERT INTO accounting.execution_consumption
            (execution_id, attempts, duration_ticks, local_compute_slots, input_tokens, cached_input_tokens,
             cache_write_input_tokens, output_tokens, reasoning_output_tokens, additional_usage_credits,
             prepaid_amount, prepaid_currency, metered_amount, metered_currency)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14)
        """, token, Uuid(id), Small((short?)usage.Attempts), Big(usage.Duration?.Ticks),
        Param(NpgsqlDbType.Integer, usage.LocalComputeSlots), Big(usage.Tokens?.InputTokens), Big(usage.Tokens?.CachedInputTokens),
        Big(usage.Tokens?.CacheWriteInputTokens), Big(usage.Tokens?.OutputTokens), Big(usage.Tokens?.ReasoningOutputTokens),
        Number(usage.AdditionalUsageCredits), Number(usage.PrepaidCreditDebit?.Amount), Text(usage.PrepaidCreditDebit?.CurrencyCode),
        Number(usage.MeteredSpend?.Amount), Text(usage.MeteredSpend?.CurrencyCode));

    private static async Task AdvanceAsync(Session db, long expectedVersion, ExecutionRecord next, CancellationToken token)
    {
        if (await db.ExecuteAsync("""
            UPDATE orchestration.executions SET state = $3, version = $4, finished_at = $5
            WHERE execution_id = $1 AND version = $2
            """, token, Uuid(next.ExecutionId), Big(expectedVersion), Small((short)next.State), Big(next.Version), Time(next.FinishedAt)) != 1)
            throw new InvalidOperationException("The locked execution was changed.");
    }

    private static async Task AppendStagesAsync(Session db, Guid id, short transition, ImmutableArray<ExecutionStageEvidence> evidence,
        CancellationToken token)
    {
        if (evidence.IsEmpty)
            return;
        await db.ExecuteAsync("""
            INSERT INTO observability.execution_stages (execution_id, sequence, transition, stage, outcome, recorded_at, reason)
            SELECT $1, previous.sequence + item.ordinality, $2, item.stage, item.outcome, item.recorded_at, NULLIF(item.reason, -1)
            FROM unnest($3, $4, $5, $6) WITH ORDINALITY AS item(stage, outcome, recorded_at, reason)
            CROSS JOIN (
                SELECT COALESCE(max(sequence), 0) AS sequence FROM observability.execution_stages WHERE execution_id = $1
            ) AS previous
            """, token, Uuid(id), Small(transition),
            Param(NpgsqlDbType.Array | NpgsqlDbType.Smallint, evidence.Select(item => (short)item.Stage).ToArray()),
            Param(NpgsqlDbType.Array | NpgsqlDbType.Smallint, evidence.Select(item => (short)item.Outcome).ToArray()),
            Param(NpgsqlDbType.Array | NpgsqlDbType.TimestampTz, evidence.Select(item => Instant(item.Timestamp)).ToArray()),
            Param(NpgsqlDbType.Array | NpgsqlDbType.Smallint, evidence.Select(item => (short?)item.Reason ?? -1).ToArray()));
    }

    private static async Task<bool> SameEvidenceAsync(Session db, Guid id, short transition,
        ImmutableArray<ExecutionStageEvidence> evidence, CancellationToken token)
    {
        using var command = db.Command("""
            SELECT sequence, stage, outcome, recorded_at, reason FROM observability.execution_stages
            WHERE execution_id = $1 AND transition = $2 ORDER BY sequence LIMIT $3
            """, Uuid(id), Small(transition), Big((long)evidence.Length + 1));
        await using var row = await command.ExecuteReaderAsync(token);
        foreach (var item in evidence)
        {
            if (!await row.ReadAsync(token) || ReadStage(row) != item with { Timestamp = Instant(item.Timestamp) })
                return false;
        }
        return !await row.ReadAsync(token);
    }

    private static ExecutionStageEvidence ReadStage(NpgsqlDataReader row) => new(
        (ExecutionStage)row.GetInt16(1), (ExecutionStageOutcome)row.GetInt16(2), row.GetFieldValue<DateTimeOffset>(3),
        (CoordinationReason?)NullableValue<short>(row, 4));

    private static T? NullableValue<T>(NpgsqlDataReader reader, int column) where T : struct =>
        reader.IsDBNull(column) ? null : reader.GetFieldValue<T>(column);

    private static string? NullableString(NpgsqlDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : reader.GetString(column);

    private static async Task<HistoryPage<T, TCursor>> PageAsync<T, TCursor>(NpgsqlCommand command, int limit,
        Func<NpgsqlDataReader, T> map, Func<T, TCursor> cursor, CancellationToken token) where TCursor : class
    {
        await using var reader = await command.ExecuteReaderAsync(token);
        var items = ImmutableArray.CreateBuilder<T>(limit);
        while (items.Count < limit && await reader.ReadAsync(token))
            items.Add(map(reader));
        var more = items.Count == limit && await reader.ReadAsync(token);
        return new(items.ToImmutable(), more ? cursor(items[^1]) : null);
    }
}
