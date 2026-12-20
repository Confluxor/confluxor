using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text;
using System.Transactions;
using Npgsql;
using NpgsqlTypes;
using Confluxor.Core;
using Confluxor.Core.Persistence;
using Confluxor.Core.Workflows;
using static Confluxor.Core.Persistence.PersistenceWriteResult;

namespace Confluxor.Persistence.PostgreSql;

/// <summary>One runtime store. The composition root owns and disposes the supplied connection source.</summary>
public sealed partial class PostgreSqlOrchestrationPersistence : IOrchestrationPersistence
{
    private readonly PostgreSqlConnectionSource source;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly Confluxor.Core.Scheduling.WorkspaceNamePolicy? workspaceNames;

    public PostgreSqlOrchestrationPersistence(PostgreSqlConnectionSource source) : this(source,null) { }

    public PostgreSqlOrchestrationPersistence(PostgreSqlConnectionSource source, Confluxor.Core.Scheduling.WorkspaceNamePolicy? workspaceNames)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Purpose is not (PostgreSqlConnectionPurpose.TestRuntime or PostgreSqlConnectionPurpose.ProductionRuntime))
            throw new ArgumentException("A runtime connection source is required.", nameof(source));
        this.source = source;
        this.workspaceNames = workspaceNames;
    }

    public async Task<PersistenceWriteResult> RegisterProjectAsync(ProjectMetadata project, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(project);
        ValidateIdentifier(project.ProjectId);
        var timestamp = Instant(project.RegisteredAt);

        return await WriteAsync(async (db, token) =>
        {
            if (await db.ExecuteAsync("""
                INSERT INTO orchestration.projects (project_id, registered_at) VALUES ($1, $2)
                ON CONFLICT (project_id) DO NOTHING
                """, token, Text(project.ProjectId), Time(timestamp)) == 1)
                return Applied;
            return Equal(await db.ScalarAsync("""
                SELECT registered_at = $2 FROM orchestration.projects WHERE project_id = $1
                """, token, Text(project.ProjectId), Time(timestamp)));
        }, cancellationToken);
    }

    public async Task<PersistenceWriteResult> RegisterTaskAsync(TaskMetadata task, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(task);
        ValidateScope(task.TaskId, task.ProjectId);
        var timestamp = Instant(task.RegisteredAt);

        return await WriteAsync(async (db, token) =>
        {
            if (await db.ExecuteAsync("""
                INSERT INTO orchestration.tasks (task_key, task_id, project_id, registered_at)
                SELECT $1, $2, $3, $4
                WHERE $3 IS NULL OR EXISTS (SELECT FROM orchestration.projects WHERE project_id = $3)
                ON CONFLICT (project_id, task_id) DO NOTHING
                """, token, Uuid(Guid.NewGuid()), Text(task.TaskId), Text(task.ProjectId), Time(timestamp)) == 1)
                return Applied;
            return Equal(await db.ScalarAsync("""
                SELECT registered_at = $3 FROM orchestration.tasks
                WHERE task_id = $1 AND project_id IS NOT DISTINCT FROM $2
                """, token, Text(task.TaskId), Text(task.ProjectId), Time(timestamp)));
        }, cancellationToken);
    }

    public async Task<PersistenceWriteResult> CreateExecutionAsync(ExecutionRecord execution, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(execution);
        ValidateScope(execution.TaskId, execution.ProjectId);
        ValidateIdentifier(execution.ProviderId);
        if (execution.State != PersistedExecutionState.Pending)
            throw new ArgumentException("A pending execution is required.", nameof(execution));
        var timestamp = Instant(execution.CreatedAt);

        return await WriteAsync(async (db, token) =>
        {
            await HoldExecutionInsertionAsync(db, execution.ExecutionId, token);
            using (var insert = CreateExecutionInsertCommand(db, execution, timestamp))
            {
                if (await insert.ExecuteNonQueryAsync(token) == 1)
                    return Applied;
            }
            using var replay = CreateExecutionReplayCommand(db, execution, timestamp);
            return Equal(await replay.ExecuteScalarAsync(token));
        }, cancellationToken);
    }

    internal static NpgsqlCommand CreateExecutionInsertCommand(Session db, ExecutionRecord execution, DateTimeOffset timestamp) =>
        db.Command("""
            INSERT INTO orchestration.executions (execution_id, task_key, provider_id, mode, created_at)
            SELECT $1, task_key, $4, $5, $6 FROM orchestration.tasks
            WHERE task_id = $2 AND project_id IS NOT DISTINCT FROM $3
            ON CONFLICT (execution_id) DO NOTHING
            """, ExecutionCreationParameters(execution, timestamp));

    internal static NpgsqlCommand CreateExecutionReplayCommand(Session db, ExecutionRecord execution, DateTimeOffset timestamp) =>
        db.Command("""
            SELECT t.task_id = $2 AND t.project_id IS NOT DISTINCT FROM $3 AND
                   e.provider_id = $4 AND e.mode = $5 AND e.created_at = $6
            FROM orchestration.executions e JOIN orchestration.tasks t USING (task_key)
            WHERE e.execution_id = $1
            """, ExecutionCreationParameters(execution, timestamp));

    private static NpgsqlParameter[] ExecutionCreationParameters(ExecutionRecord execution, DateTimeOffset timestamp) =>
    [
        Uuid(execution.ExecutionId), Text(execution.TaskId), Text(execution.ProjectId), Text(execution.ProviderId),
        Small((short)execution.Mode), Time(timestamp)
    ];

    public async Task<PersistenceWriteResult> StartExecutionAsync(Guid executionId, long expectedVersion, Guid attemptId,
        DateTimeOffset startedAt, ImmutableArray<ExecutionStageEvidence> evidence, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateTransition(executionId, expectedVersion, evidence);
        ValidateId(attemptId);
        if (attemptId == executionId)
            throw new ArgumentException("The attempt requires a distinct ID.", nameof(attemptId));
        startedAt = Instant(startedAt);

        return await WriteAsync(async (db, token) =>
        {
            var current = await LockExecutionAsync(db, executionId, token);
            if (current is null)
                return NotFound;
            if (current.Attempt is { } attempt)
                return expectedVersion == 1 && attempt.AttemptId == attemptId && attempt.StartedAt == startedAt &&
                    await SameEvidenceAsync(db, executionId, 1, evidence, token) ? AlreadyApplied : Conflict;
            if (current.Version != expectedVersion || current.State != PersistedExecutionState.Pending)
                return Conflict;
            var next = current.Start(expectedVersion, attemptId, startedAt);
            if (await db.ExecuteAsync("""
                INSERT INTO orchestration.execution_attempts (attempt_id, execution_id, started_at)
                VALUES ($1, $2, $3) ON CONFLICT (attempt_id) DO NOTHING
                """, token, Uuid(attemptId), Uuid(executionId), Time(startedAt)) == 0)
                return Conflict;

            await AppendStagesAsync(db, executionId, 1, evidence, token);
            await AdvanceAsync(db, current.Version, next, token);
            return Applied;
        }, cancellationToken);
    }

    public async Task<PersistenceWriteResult> FinishExecutionAsync(Guid executionId, long expectedVersion, DateTimeOffset finishedAt,
        ExecutionCompletion completion, ImmutableArray<ExecutionStageEvidence> evidence, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(completion);
        ValidateTransition(executionId, expectedVersion, evidence);
        finishedAt = Instant(finishedAt);
        var summary = CompletionEvidence.From(completion);

        return await WriteAsync(async (db, token) =>
        {
            var current = await LockExecutionAsync(db, executionId, token);
            if (current is null)
                return NotFound;
            if (current.Completion is { } previous)
                return current.Version - 1 == expectedVersion && current.FinishedAt == finishedAt &&
                    previous == completion && await SameEvidenceAsync(db, executionId, 2, evidence, token)
                    ? AlreadyApplied : Conflict;
            if (current.Version != expectedVersion)
                return Conflict;

            ExecutionRecord next;
            try
            {
                next = current.Finish(expectedVersion, finishedAt, completion);
            }
            catch (InvalidOperationException)
            {
                return Conflict;
            }

            await db.ExecuteAsync("""
                INSERT INTO observability.execution_completions (execution_id, evidence) VALUES ($1, $2)
                """, token, Uuid(executionId), Json(PersistenceEvidence.Encode(summary)));
            await InsertConsumptionAsync(db, executionId, completion.Consumption, token);
            await AppendStagesAsync(db, executionId, 2, evidence, token);
            await AdvanceAsync(db, current.Version, next, token);
            return Applied;
        }, cancellationToken);
    }

    public async Task<PersistenceWriteResult> AppendQuotaObservationAsync(ProviderQuotaObservation observation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(observation);
        ValidateIdentifier(observation.ProviderId);
        var payload = PersistenceEvidence.Encode(observation.Evidence);
        var timestamp = Instant(observation.RecordedAt);
        return await WriteAsync(async (db, token) =>
        {
            if (await db.ExecuteAsync("""
                INSERT INTO observability.quota_observations
                    (observation_id, provider_id, recorded_at, execution_id, stage, evidence)
                SELECT $1, $2, $3, $4, $5, $6
                WHERE $4 IS NULL OR EXISTS (
                    SELECT FROM orchestration.executions WHERE execution_id = $4 AND provider_id = $2)
                ON CONFLICT (observation_id) DO NOTHING
                """, token, Uuid(observation.ObservationId), Text(observation.ProviderId),
                Time(timestamp), Uuid(observation.ExecutionId), Small((short?)observation.Stage), Json(payload)) == 1)
                return Applied;
            var match = Equal(await db.ScalarAsync("""
                SELECT provider_id = $2 AND recorded_at = $3 AND
                    execution_id IS NOT DISTINCT FROM $4 AND stage IS NOT DISTINCT FROM $5 AND evidence = $6
                FROM observability.quota_observations WHERE observation_id = $1
                """, token, Uuid(observation.ObservationId), Text(observation.ProviderId),
                Time(timestamp), Uuid(observation.ExecutionId), Small((short?)observation.Stage), Json(payload)));
            if (match == NotFound && observation.ExecutionId is { } reference &&
                await db.ScalarAsync("""
                    SELECT provider_id <> $2 FROM orchestration.executions WHERE execution_id = $1
                    """, token, Uuid(reference), Text(observation.ProviderId)) is true)
                return Conflict;
            return match;
        }, cancellationToken);
    }

    private Task<PersistenceWriteResult> WriteAsync(Func<Session, CancellationToken, Task<PersistenceWriteResult>> write,
        CancellationToken cancellationToken, [CallerMemberName] string operation = "") => UseAsync(async (connection, markCommitting, token) =>
    {
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
        var db = new Session(connection, transaction);
        if (Interlocked.Read(ref liveBuildEpoch) >= 0)
        {
            await CheckSchedulingFormatAsync(db, true, token);
            if (await CheckBuildRuntimeFenceAsync(db, requireLive: false, token) != BuildReasonCode.None)
                return Conflict;
        }
        var result = await write(db, token);
        if (result == Applied)
        {
            token.ThrowIfCancellationRequested();
            markCommitting();
            await transaction.CommitAsync(token);
        }
        // Non-applied outcomes and errors dispose the local transaction without committing.
        return result;
    }, cancellationToken, operation);

    private Task<T> ReadAsync<T>(Func<Session, CancellationToken, Task<T>> read, CancellationToken cancellationToken,
        [CallerMemberName] string operation = "") =>
        UseAsync((connection, _, token) => read(new(connection, null), token), cancellationToken, operation);

    private async Task<T> UseAsync<T>(Func<NpgsqlConnection, Action, CancellationToken, Task<T>> execute,
        CancellationToken cancellationToken, [CallerMemberName] string operation = "")
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(source.OperationTimeout);
        var committing = false;
        try
        {
            // These commands own their commit boundary even when the caller has an ambient transaction.
            using var scope = new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled);
            await using var checkout = await source.OpenRuntimeCheckoutAsync(deadline.Token);
            var connection = checkout.Connection;
            var result = await execute(connection, () => committing = true, deadline.Token);
            scope.Complete();
            return result;
        }
        catch (OperationCanceledException) when (!committing && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception error) when (error is NpgsqlException or TimeoutException or System.Text.Json.JsonException
            or InvalidOperationException or InvalidCastException or FormatException or OverflowException or OperationCanceledException
            or TransactionException)
        {
            throw new PostgreSqlPersistenceException(operation, error, committing);
        }
    }

    private static void ValidateIdentifier(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Contains('\0') || StrictUtf8.GetByteCount(value) > 512)
            throw new ArgumentException("An identifier must be valid PostgreSQL text within 512 UTF-8 bytes.");
    }

    private static void ValidateScope(string task, string? project)
    {
        ValidateIdentifier(task);
        if (project is not null)
            ValidateIdentifier(project);
    }

    private static void ValidateId(Guid id)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("A nonempty identity is required.");
    }

    private static void ValidateTransition(Guid id, long version, ImmutableArray<ExecutionStageEvidence> evidence)
    {
        ValidateId(id);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(version);
        if (evidence.IsDefault)
            throw new ArgumentException("An initialized collection of evidence is required.", nameof(evidence));
        foreach (var item in evidence)
        {
            if (item is null || !Enum.IsDefined(item.Stage) || !Enum.IsDefined(item.Outcome) ||
                (item.Reason is { } reason && !Enum.IsDefined(reason)))
                throw new ArgumentException("Invalid lifecycle evidence.", nameof(evidence));
            Instant(item.Timestamp);
        }
    }

    private static DateTimeOffset Instant(DateTimeOffset time)
    {
        var ticks = time.UtcTicks;
        ticks -= ticks % TimeSpan.TicksPerMicrosecond;
        if (ticks == 0)
            throw new ArgumentOutOfRangeException(nameof(time), "A finite PostgreSQL instant is required.");
        return new(ticks, TimeSpan.Zero);
    }

    private static PersistenceWriteResult Equal(object? value) => value switch
    {
        true => AlreadyApplied,
        false => Conflict,
        null => NotFound,
        _ => throw new InvalidOperationException("Unexpected replay check result.")
    };

    private static NpgsqlParameter Param(NpgsqlDbType type, object? value) => new() { NpgsqlDbType = type, Value = value ?? DBNull.Value };
    private static NpgsqlParameter Text(string? value) => Param(NpgsqlDbType.Text, value);
    private static NpgsqlParameter Uuid(Guid? value) => Param(NpgsqlDbType.Uuid, value);
    private static NpgsqlParameter Time(DateTimeOffset? value) => Param(NpgsqlDbType.TimestampTz, value);
    private static NpgsqlParameter Small(short? value) => Param(NpgsqlDbType.Smallint, value);
    private static NpgsqlParameter Big(long? value) => Param(NpgsqlDbType.Bigint, value);
    private static NpgsqlParameter Json(string value) => Param(NpgsqlDbType.Jsonb, value);
    private static NpgsqlParameter Number(decimal? value) => Param(NpgsqlDbType.Numeric, value);

    internal sealed class Session(NpgsqlConnection connection, NpgsqlTransaction? transaction)
    {
        internal Func<Confluxor.Core.Scheduling.ProviderDispatchBinding, CancellationToken,
            Task<Confluxor.Core.Scheduling.PendingMeteredComputation?>>? HeldComputationReader { get; init; }

        internal NpgsqlBatch Batch() => new(connection, transaction);

        internal NpgsqlCommand Command(string sql, params NpgsqlParameter[] arguments)
        {
            var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddRange(arguments);
            return command;
        }

        internal async Task<int> ExecuteAsync(string sql, CancellationToken token, params NpgsqlParameter[] arguments)
        {
            using var command = Command(sql, arguments);
            return await command.ExecuteNonQueryAsync(token);
        }

        internal async Task<object?> ScalarAsync(string sql, CancellationToken token, params NpgsqlParameter[] arguments)
        {
            using var command = Command(sql, arguments);
            return await command.ExecuteScalarAsync(token);
        }
    }
}
