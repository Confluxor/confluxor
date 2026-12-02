using System.Collections.Immutable;

namespace Orchestrator.Core.Persistence;

/// <summary>Immutable history key ordered by UTC instant and then UUID in canonical order.</summary>
public sealed record HistoryCursor : IComparable<HistoryCursor>
{
    public HistoryCursor(DateTimeOffset timestamp, Guid id)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("A nonempty record ID is required.", nameof(id));

        // Use microsecond keys so the same cursor works across storage implementations.
        var ticks = timestamp.UtcTicks;
        Timestamp = new(ticks - ticks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);
        Id = id;
    }

    public DateTimeOffset Timestamp { get; }
    public Guid Id { get; }

    public int CompareTo(HistoryCursor? other)
    {
        if (other is null)
            return 1;

        var time = Timestamp.CompareTo(other.Timestamp);
        return time != 0 ? time : Id.CompareTo(other.Id);
    }
}

public sealed record HistoryQuery
{
    public const int MaximumPageSize = 200;

    public HistoryQuery(int limit, HistoryCursor? before = null)
    {
        Limit = ValidateLimit(limit);
        Before = before;
    }

    public int Limit { get; }
    public HistoryCursor? Before { get; }

    internal static int ValidateLimit(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaximumPageSize);
        return limit;
    }
}

public sealed record StageHistoryQuery
{
    public StageHistoryQuery(int limit, long afterSequence = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(afterSequence);
        Limit = HistoryQuery.ValidateLimit(limit);
        AfterSequence = afterSequence;
    }

    public int Limit { get; }
    public long AfterSequence { get; }
}

/// <summary>A continuation is present only if another page existed when this page was read.</summary>
public sealed record HistoryPage<TRecord, TCursor>(ImmutableArray<TRecord> Items, TCursor? Next)
    where TCursor : class;

public enum PersistenceWriteResult
{
    Applied,
    AlreadyApplied,
    Conflict,
    NotFound
}

/// <summary>
/// Optional, asynchronous storage boundary. Exact write replays return AlreadyApplied, including
/// after a later transition. A different write using the same identity or obsolete version conflicts.
/// Honor pre-cancellation before I/O. A cancelled or failed acknowledgement can leave commit uncertain.
/// </summary>
public interface IOrchestrationPersistence
{
    Task<PersistenceWriteResult> RegisterProjectAsync(ProjectMetadata project, CancellationToken cancellationToken);
    Task<PersistenceWriteResult> RegisterTaskAsync(TaskMetadata task, CancellationToken cancellationToken);

    /// <summary>Inserts only a pending version-one record, referencing registered task metadata.</summary>
    Task<PersistenceWriteResult> CreateExecutionAsync(ExecutionRecord execution, CancellationToken cancellationToken);

    /// <summary>Atomically records dispatch intent, appends supplied evidence and advances the version.</summary>
    Task<PersistenceWriteResult> StartExecutionAsync(Guid executionId, long expectedVersion, Guid attemptId,
        DateTimeOffset startedAt, ImmutableArray<ExecutionStageEvidence> evidence, CancellationToken cancellationToken);

    /// <summary>Atomically stores the outcome and observed consumption, appends evidence and advances the version.</summary>
    Task<PersistenceWriteResult> FinishExecutionAsync(Guid executionId, long expectedVersion, DateTimeOffset finishedAt,
        ExecutionCompletion completion, ImmutableArray<ExecutionStageEvidence> evidence, CancellationToken cancellationToken);

    Task<PersistenceWriteResult> AppendQuotaObservationAsync(ProviderQuotaObservation observation,
        CancellationToken cancellationToken);

    Task<ExecutionRecord?> GetExecutionAsync(Guid executionId, CancellationToken cancellationToken);

    /// <summary>Orders by creation key descending, strictly before the supplied cursor in the same task scope.</summary>
    Task<HistoryPage<ExecutionRecord, HistoryCursor>> ReadExecutionHistoryAsync(string taskId, string? projectId,
        HistoryQuery query, CancellationToken cancellationToken);

    /// <summary>Orders by sequence ascending, strictly after the supplied sequence for this execution.</summary>
    Task<HistoryPage<PersistedStageEvidence, StageHistoryQuery>> ReadStageHistoryAsync(Guid executionId,
        StageHistoryQuery query, CancellationToken cancellationToken);

    /// <summary>Orders by recording key descending, strictly before the supplied cursor for this provider.</summary>
    Task<HistoryPage<ProviderQuotaObservation, HistoryCursor>> ReadQuotaHistoryAsync(string providerId,
        HistoryQuery query, CancellationToken cancellationToken);
}
