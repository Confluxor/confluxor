using System.Collections.Immutable;

namespace Orchestrix.Core.Scheduling;

/// <summary>Workspace client projections checked against current authority at one storage snapshot.</summary>
public interface IWorkspaceRunReader
{
    Task<WorkspaceRunEvidence?> ReadRunStatusAsync(Guid workspace, Guid task, Guid actor, Guid run, CancellationToken token);
    Task<ImmutableArray<ClarificationEvent>?> ReadQuestionsAsync(Guid workspace, Guid actor, Guid after, int limit,
        CancellationToken token);
}

public sealed record WorkspaceRunEvidence(ScheduledJob Job, ScheduledStepInputs Inputs, BacklogItem VisibleTask,
    bool InvalidOutput, bool FailedVerification);
