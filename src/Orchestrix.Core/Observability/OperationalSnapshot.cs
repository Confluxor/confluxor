using Orchestrix.Core.Scheduling;

namespace Orchestrix.Core.Observability;

/// <summary>Read-only scheduler state, bounded before materialization for operational queries.</summary>
public interface IOperationalSnapshotReader
{
    Task<SchedulingSnapshot> ReadOperationalSnapshotAsync(int maximumRows, int maximumBytes, CancellationToken token);
}

public sealed class OperationalQueryCapacityException() : Exception("Operational query exceeds the configured snapshot budget.");
