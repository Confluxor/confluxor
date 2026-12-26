using Confluxor.Core.Scheduling;

namespace Confluxor.Core.Workflows;

public enum TaskSourceState { Current, Changed, Unavailable }

/// <summary>Compares the synced copy of an imported task with the task at its source. Nothing is imported.</summary>
public interface ITaskSourceCheck
{
    Task<TaskSourceState> CheckAsync(Guid workspace, Guid task, Guid requester, EngineeringRunIntent? intent,
        Func<bool> current, CancellationToken token);
}

public sealed partial class EngineeringWorkflowService
{
    private ITaskSourceCheck? taskSources;

    public void ConfigureTaskSourceCheck(ITaskSourceCheck check) =>
        taskSources = taskSources is null ? check :
            throw new InvalidOperationException("The task source check is already configured.");

    private Task<TaskSourceState> CheckTaskSourceAsync(Guid workspace, Guid task, Guid requester,
        EngineeringRunIntent? intent, Func<bool> current, CancellationToken token) =>
        taskSources?.CheckAsync(workspace, task, requester, intent, current, token) ?? Task.FromResult(TaskSourceState.Current);
}
