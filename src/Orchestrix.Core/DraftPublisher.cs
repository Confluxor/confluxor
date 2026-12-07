using Orchestrix.Core.Observability;

namespace Orchestrix.Core.Workflows;

public sealed record DraftPublicationEvent(string Digest, PublishedDraft? Receipt);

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
public sealed record DraftPublishResult(DraftPublishState State, PublishedDraft? PullRequest = null);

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
