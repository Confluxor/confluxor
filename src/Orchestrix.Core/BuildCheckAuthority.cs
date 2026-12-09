namespace Orchestrix.Core.Scheduling;

/// <summary>Evaluate the current exact lease and its authority without taking a scheduler write lock.</summary>
public interface IBuildCheckAuthorityReader
{
    Task<bool> MayRunBuildChecksAsync(ScheduledJob job, CancellationToken token);
}
