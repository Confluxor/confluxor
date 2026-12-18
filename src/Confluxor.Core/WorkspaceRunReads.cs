using System.Collections.Immutable;

namespace Confluxor.Core.Scheduling;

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

public sealed record WorkspaceRunEvidence(ScheduledJob Job, ScheduledStepInputs Inputs, BacklogItem? VisibleTask,
    bool InvalidOutput, bool FailedVerification)
{
    public DateTimeOffset? FreshUntil { get; init; }
    public bool ImportedCandidateAuthorized { get; init; }
    public string SourceRevision => VisibleTask?.Revision ?? Inputs.Authority.Scope.Revision;
    public bool Stale => VisibleTask is { } item &&
        (Inputs.EngineeringIntent?.Intent is { AcceptedProjection: { } projection } intent
            ? !projection.Matches(intent, item)
            : item.Revision != Inputs.Authority.Scope.Revision ||
              item.Ownership is not (TaskOwnerState.Verified or TaskOwnerState.Assigned));

    public static bool MatchesDirect(Guid workspace, Guid task, Guid actor, ScheduledJob job, ScheduledStepInputs inputs) =>
        workspace != Guid.Empty && task != Guid.Empty && actor != Guid.Empty &&
        job.Governed && !job.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal) &&
        Guid.TryParse(job.Work.TaskId, out var jobTask) && jobTask == task &&
        inputs.EngineeringIntent is { Intent: { Imported: false } intent, Source: { Valid: true } source } &&
        intent.Workspace == workspace && intent.Task == task && intent.Principal == actor && intent.Run == job.Work.Id &&
        source.Workspace == workspace && source.Run == intent.Run && source.Repository == intent.Policy.Repository &&
        source.SourcePolicy == intent.Policy.SourcePolicy && inputs.MembershipRevision is > 0 &&
        inputs.Definition?.Mode == intent.Mode && job.Work.WorkVersion == intent.TaskRevision &&
        inputs.Authority.Scope == intent.DirectAuthority().Scope &&
        inputs.Authority.Requester == actor && inputs.Authority.Owner == actor && inputs.Authority.Delegates.IsEmpty;

}

public sealed record WorkspaceRunObservation(Guid Workspace,Guid TaskId,Guid Run,Guid Actor,long Version,
    string RegisteredRevision,string SourceRevision,bool Stale,bool InvalidOutput,bool FailedVerification,
    DateTimeOffset Until,long? HistoryVersion)
{
    public WorkspaceRunHistoryPage? Page { get; init; }
    public bool ImportedCandidateAuthorized { get; init; }

    public static WorkspaceRunObservation? Bind(Guid workspace,Guid task,Guid actor,Guid run,WorkspaceRunEvidence? status,long? historyVersion)
    {
        if (workspace==Guid.Empty || actor==Guid.Empty || task==Guid.Empty || run==Guid.Empty || status?.FreshUntil is not { } until ||
            status.Job is not {Governed:true} || status.Job.Work.Id!=run || !Guid.TryParse(status.Job.Work.TaskId,out var id) || id!=task ||
            status.Inputs.Definition==null || !Guid.TryParse(status.Inputs.Authority.Scope.Workspace,out var w) || w!=workspace ||
            !Guid.TryParse(status.Inputs.Authority.Scope.Task,out var t) || t!=task) return null;
        if (status.VisibleTask is { } source
            ? source.Issue is null || source.Source.Workspace != workspace || source.Id != task
            : !WorkspaceRunEvidence.MatchesDirect(workspace, task, actor, status.Job, status.Inputs)) return null;
        var revision=status.Inputs.Authority.Scope.Revision;
        var stale=status.Stale;
        if (historyVersion.HasValue && (stale || historyVersion is <1 || historyVersion>status.Job.Version)) return null;
        return new(workspace,task,run,actor,status.Job.Version,revision,status.SourceRevision,stale,status.InvalidOutput,
            status.FailedVerification,until,historyVersion)
            { ImportedCandidateAuthorized = status.ImportedCandidateAuthorized };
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
