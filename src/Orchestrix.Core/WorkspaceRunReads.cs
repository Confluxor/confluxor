using System.Collections.Immutable;

namespace Orchestrix.Core.Scheduling;

/// <summary>Workspace client projections checked against current authority at one storage snapshot.</summary>
public interface IWorkspaceRunReader
{
    Task<WorkspaceRunEvidence?> ReadRunStatusAsync(Guid workspace, Guid task, Guid actor, Guid run, CancellationToken token);
    Task<ImmutableArray<ClarificationEvent>?> ReadQuestionsAsync(Guid workspace, Guid actor, Guid after, int limit,
        CancellationToken token);
}

public interface IWorkspaceQuestionPageReader : IWorkspaceRunReader
{
    Task<WorkspaceResourceObservation<ImmutableArray<ClarificationEvent>>> ObserveQuestionPageAsync(
        Guid workspace, Guid actor, Guid after, int limit, CancellationToken token);
}

public sealed record WorkspaceRunEvidence(ScheduledJob Job, ScheduledStepInputs Inputs, BacklogItem VisibleTask,
    bool InvalidOutput, bool FailedVerification)
{
    public DateTimeOffset? FreshUntil { get; init; }
}

public sealed record WorkspaceRunObservation(Guid Workspace,Guid TaskId,Guid Run,Guid Actor,long Version,
    string RegisteredRevision,string SourceRevision,bool Stale,bool InvalidOutput,bool FailedVerification,
    DateTimeOffset Until,long? HistoryVersion)
{
    public WorkspaceRunHistoryPage? Page { get; init; }

    public static WorkspaceRunObservation? Bind(Guid workspace,Guid task,Guid actor,Guid run,WorkspaceRunEvidence? status,long? historyVersion)
    {
        if (workspace==Guid.Empty || actor==Guid.Empty || task==Guid.Empty || run==Guid.Empty || status?.FreshUntil is not { } until ||
            status.Job is not {Governed:true} || status.Job.Work.Id!=run || !Guid.TryParse(status.Job.Work.TaskId,out var id) || id!=task ||
            status.VisibleTask.Issue==null || status.VisibleTask.Source.Workspace!=workspace || status.VisibleTask.Id!=task ||
            status.Inputs.Definition==null || !Guid.TryParse(status.Inputs.Authority.Scope.Workspace,out var w) || w!=workspace ||
            !Guid.TryParse(status.Inputs.Authority.Scope.Task,out var t) || t!=task) return null;
        var revision=status.Inputs.Authority.Scope.Revision;
        var stale=status.VisibleTask.Revision!=revision || status.VisibleTask.Ownership is not (TaskOwnerState.Verified or TaskOwnerState.Assigned);
        if (historyVersion.HasValue && (stale || historyVersion is <1 || historyVersion>status.Job.Version)) return null;
        return new(workspace,task,run,actor,status.Job.Version,revision,status.VisibleTask.Revision,stale,status.InvalidOutput,
            status.FailedVerification,until,historyVersion);
    }
}

public sealed record WorkspaceRunHistoryEvent(Guid Id,long Version,ClarificationEventKind Kind,DateTimeOffset RecordedAt,Guid? Actor,string Revision);
public sealed record WorkspaceRunPresentation(WorkspaceRunObservation Grant,WorkspaceRunEvidence Status,ImmutableArray<WorkspaceRunHistoryEvent> Events);

public interface IWorkspaceRunPresentationReader
{
    Task<WorkspaceRunPresentation?> ReadWorkspaceRunPresentationAsync(Guid workspace,Guid task,Guid actor,Guid run,bool history,CancellationToken token);
}

public sealed record WorkspaceRunHistoryPage(long AfterVersion,int Limit)
{
    public const int MaximumUnpagedRows=4096;
    public const int MaximumWireBytes=1024*1024;
    public bool Valid => AfterVersion>=0 && Limit is >=1 and <=100;
}

public interface IWorkspaceRunHistoryPageReader : IWorkspaceRunPresentationReader
{
    Task<WorkspaceRunPresentation?> ReadWorkspaceRunPageAsync(Guid workspace,Guid task,Guid actor,Guid run,
        WorkspaceRunHistoryPage page,CancellationToken token);
}
