namespace Orchestrix.Core.Workflows;

public sealed record DraftPublicationEvent(string Digest, PublishedDraft? Receipt);

public enum DraftPublishState { Published, Conflict, Retry, Unavailable }

public sealed record PublishedDraft(long Id, int Number, string Url, string Status);
public sealed record DraftPublishResult(DraftPublishState State, PublishedDraft? PullRequest = null);

/// <summary>Each external mutation must recheck the recorded approval and current effect authority.</summary>
public interface IDraftPublisher
{
    Task<DraftPublishResult> PublishAsync(DraftPublicationIntent intent,
        Func<CancellationToken, Task<bool>> stillApproved, Func<CancellationToken, Task<bool>> claimCreate, CancellationToken token, bool reconcileOnly = false);
}
