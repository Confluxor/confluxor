namespace Orchestrix.Core.Scheduling;

/// <summary>Private projection and any time-based disclosure boundary, observed at one scheduler revision.</summary>
public sealed record WorkspaceResourceValue<T>(T Data, DateTimeOffset? ExpiresAt = null);
public sealed record WorkspaceResourceObservation<T>(long SchedulerVersion, WorkspaceResourceValue<T>? Value);

public interface IWorkspaceResourceObservations
{
    Task<WorkspaceResourceObservation<T>> ObserveWorkspaceResourceAsync<T>(
        Func<SchedulingTransaction, WorkspaceResourceValue<T>?> project, CancellationToken token);
}

public interface IWorkspaceBacklogChanges
{
    Task<SchedulingStatus> ApplyBacklogChangeAsync(Func<SchedulingTransaction, SchedulingStatus> change,
        Func<bool> currentAuthority, CancellationToken token);
}
