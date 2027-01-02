using Confluxor.Core.Observability;

namespace Confluxor.Core.Workflows;

public sealed record DraftPublicationEvent(string Digest, PublishedDraft? Receipt);

public enum DraftContinuationStage : short { BranchIntent = 0, BranchAcknowledged = 1, BranchReconciled = 2, DraftIntent = 3 }

public sealed record DraftContinuationEvent(string Digest, DraftContinuationStage Stage);

/// <summary>Only a freshly acknowledged transition may authorize an external mutation.</summary>
public interface IContinuableDraftPublisher : IDraftPublisher
{
    Task<DraftPublishResult> ContinueAsync(DraftPublicationIntent intent, bool hasClaim,
        IReadOnlySet<DraftContinuationStage> stages, Func<CancellationToken, Task<bool>> stillApproved,
        Func<CancellationToken, Task<bool>> claimBranch,
        Func<DraftContinuationStage, CancellationToken, Task<bool>> advance, CancellationToken token);
}

/// <summary>Checks current publication scope at reads and performs full verification at mutation handoff.</summary>
public interface IEffectCheckedDraftPublisher : IContinuableDraftPublisher
{
    Task<DraftPublishResult> ContinueWithEffectChecksAsync(DraftPublicationIntent intent, bool hasClaim,
        IReadOnlySet<DraftContinuationStage> stages, Func<CancellationToken, Task<bool>> stillApproved,
        Func<CancellationToken, Task<bool>> verifyEffect, Func<CancellationToken, Task<bool>> claimBranch,
        Func<DraftContinuationStage, CancellationToken, Task<bool>> advance, CancellationToken token);
}

public enum DraftPublishState { Published, Conflict, Retry, Unavailable }

// Values 0 and 1 are reserved for the persisted publication claim and receipt.
public enum DraftGovernanceStage
{
    ApprovalRejected = 2, PublicationDenied, PublicationUnconfirmed,
    ReconciliationRequested, ReconciliationUnresolved, ReconciliationCompleted,
    ReviewPresented, ReviewDenied, PublicationRequested, PublicationReplayed
}

public interface IDraftGovernanceJournal
{
    Task RecordDraftDecisionAsync(DraftGovernanceStage stage, DraftReviewManifest? manifest,
        DraftPublishState? outcome, GovernanceAttribution attribution, CancellationToken token);
}

public sealed record PublishedDraft(long Id, int Number, string Url, string Status);
public sealed record DraftPublishResult(DraftPublishState State, PublishedDraft? PullRequest = null)
{
    public BuildReasonCode? BuildReason { get; init; }
    public string? ObservedBaseCommit { get; init; }
    /// <summary>Set only when the check of an imported task at its source refused the request.</summary>
    public TaskSourceState? TaskSource { get; init; }

    internal static DraftPublishResult Refused(TaskSourceState source) => source == TaskSourceState.Changed
        ? new(DraftPublishState.Conflict) { BuildReason = BuildReasonCode.SourceChanged, TaskSource = source }
        : new(DraftPublishState.Unavailable) { TaskSource = source };
}

/// <summary>Find an already existing external draft. Implementations have no create or claim callback.</summary>
public interface IDraftPublicationLookup
{
    Task<DraftPublishResult> LookupAsync(DraftPublicationIntent intent, Func<CancellationToken, Task<bool>> stillAuthorized,
        CancellationToken token);
}

/// <summary>Each external mutation must recheck the recorded approval and current effect authority.</summary>
public interface IDraftPublisher
{
    Task<DraftPublishResult> PublishAsync(DraftPublicationIntent intent,
        Func<CancellationToken, Task<bool>> stillApproved, Func<CancellationToken, Task<bool>> claimCreate, CancellationToken token, bool reconcileOnly = false);
}
