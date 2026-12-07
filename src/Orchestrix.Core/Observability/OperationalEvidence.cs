using System.Collections.Immutable;

namespace Orchestrix.Core.Observability;

/// <summary>V1 evidence envelope. Workspace and sequence identify a committed event in a deployment.</summary>
public sealed record OperationalEvent(long Sequence, int SchemaVersion, string Kind, Guid? Workspace, Guid? TaskId,
    Guid? Run, Guid? Job, long? LeaseEpoch, Guid? Dispatch, Guid? SourceId, long? SourceVersion, int? State, int? Reason,
    DateTimeOffset ObservedAt, DateTimeOffset PersistedAt, string? TraceId, string? SpanId)
{
    // Snapshots of one constraint, identified by SourceId and lease epoch; these are not additive charges.
    public decimal? Reserved { get; init; }
    public decimal? Held { get; init; }
    public decimal? Actual { get; init; }
    public GovernanceAttribution? Governance { get; init; }
}

/// <summary>Trusted read adapter. Callers must authorize current workspace, task and run access before use.</summary>
public interface IOperationalEvidenceStore
{
    Task<ImmutableArray<OperationalEvent>> ReadEventsAsync(Guid workspace, Guid? task, long after, int limit,
        DateTimeOffset since, CancellationToken token);
    Task<ImmutableArray<OperationalEvent>> ReadRunEventsAsync(Guid workspace, Guid task, Guid run, long after, int limit,
        DateTimeOffset since, CancellationToken token);
}

public sealed record OperationalDeliveryBatch(long Cursor, long Expired, ImmutableArray<OperationalEvent> Events);

/// <summary>Trusted deployment service. Destinations and workspace grants come from operator configuration.</summary>
public interface IOperationalEventDeliveryStore
{
    Task<OperationalDeliveryBatch> ReadDeliveryAsync(Guid workspace, Guid destination, int limit, CancellationToken token);
    Task<bool> AcknowledgeDeliveryAsync(Guid workspace, Guid destination, long expectedCursor, long nextCursor,
        CancellationToken token);
    Task<int> PruneEventsAsync(DateTimeOffset cutoff, int limit, CancellationToken token);
}
