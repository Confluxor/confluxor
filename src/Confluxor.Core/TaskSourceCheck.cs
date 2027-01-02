using Confluxor.Core.Scheduling;

namespace Confluxor.Core.Workflows;

public enum TaskSourceState { Current, Changed, Unavailable }

/// <summary>Compares the synced copy of an imported task with the task at its source. Nothing is imported.</summary>
public interface ITaskSourceCheck
{
    /// <param name="confirmed">Receives the name of a current issue at its source, such as owner/repository#7.</param>
    Task<TaskSourceState> CheckAsync(Guid workspace, Guid task, Guid requester, EngineeringRunIntent? intent,
        Func<bool> current, CancellationToken token, Action<string>? confirmed = null);
}

public sealed partial class EngineeringWorkflowService
{
    private ITaskSourceCheck? taskSources;

    public void ConfigureTaskSourceCheck(ITaskSourceCheck check) =>
        taskSources = taskSources is null ? check :
            throw new InvalidOperationException("The task source check is already configured.");

    private Task<TaskSourceState> CheckTaskSourceAsync(Guid workspace, Guid task, Guid requester,
        EngineeringRunIntent? intent, Func<bool> current, CancellationToken token, Action<string>? confirmed = null) =>
        taskSources?.CheckAsync(workspace, task, requester, intent, current, token, confirmed) ?? Task.FromResult(TaskSourceState.Current);
}
