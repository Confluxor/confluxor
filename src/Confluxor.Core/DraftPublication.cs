using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Confluxor.Core.Workflows;

public sealed record GitReviewBinding(string RepositoryKey, string RepositoryId, string Repository,
    string TargetBranch, string BaseCommit, string CandidateCommit)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CandidateTree { get; init; }
}

/// <summary>Trusted server configuration and Git evidence. No client-controlled repository or revision.</summary>
public interface IGitReviewBindings
{
    Task<GitReviewBinding?> VerifyAsync(Guid workspace, Guid reviewer, ReviewedBuild build, CancellationToken token);
}

/// <summary>Checks mutable Git references and custody for a manifest verified in the current request.</summary>
public interface ICurrentDraftReview : IGitReviewBindings
{
    Task<bool> IsCurrentAsync(DraftReviewManifest manifest, CancellationToken token);
}

/// <summary>Rebuilds current policy using only request-local, content-verified source bytes.</summary>
public interface IDraftPublicationPlans
{
    Task<DraftPublicationPlan?> PrepareDraftPublicationAsync(StepInputAuthority authority, Guid run, CancellationToken token);
}

public sealed record RemoteDraftSource(Guid Repository, string SourceDigest, string RepositoryKey,
    string RepositoryId, string Commit, string CandidateReference);

public interface IIntentDraftPublication
{
    Task<(ReviewedBuild Review, RemoteDraftSource Source)?> ReadIntentDraftReviewAsync(
        EngineeringPresentationBinding presentation, CancellationToken token);

    Task<DraftReviewManifest?> PrepareIntentDraftAsync(Guid workspace, Guid task, Guid run, Guid actor,
        DraftReviewManifest? prior, CancellationToken token);

    Task<bool> CheckIntentDraftAuthorityAsync(DraftReviewManifest manifest, bool requireCurrentBase, CancellationToken token);
}

public sealed record DraftPublicationPlan(EngineeringSubmissionPlan Initial,
    Func<StepInputAuthority, CancellationToken, Task<EngineeringSubmissionPlan?>> Recheck);

public sealed record DraftReviewManifest(Guid Workspace, Guid Task, Guid Run, Guid Reviewer, string TaskRevision,
    GitReviewBinding Git, string DiffDigest, string ReportDigest, string PolicyDigest, string AcceptedEvidence,
    ImmutableArray<string> RequiredChecks)
{
    public string Seal() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new DraftManifestV1(
        Git.CandidateTree is null ? 1 : 2, "approve-draft-publication", Workspace, Task, Run, Reviewer, TaskRevision,
        Git.RepositoryKey, Git.RepositoryId, Git.Repository, Git.TargetBranch, Git.BaseCommit, Git.CandidateCommit,
        DiffDigest, ReportDigest, PolicyDigest, AcceptedEvidence, RequiredChecks)
        { CandidateTree = Git.CandidateTree }, WorkflowJsonContext.Default.DraftManifestV1)));

    public static string Report(EngineeringCandidate candidate) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new DraftReportV1(
            candidate.ChangedFiles, candidate.Checks.OrderBy(c => c.Name, StringComparer.Ordinal).ToImmutableArray(),
            candidate.OutstandingRisks), WorkflowJsonContext.Default.DraftReportV1)));
}

public sealed record DraftPublicationIntent(DraftReviewManifest Manifest, string Digest, DateTimeOffset ApprovedAt)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public BuildExecutionPolicy? ExecutionPolicy { get; init; }

    /// <summary>Names the imported issue that the last source check confirmed, such as owner/repository#7.
    /// Null for other work. The approval does not cover it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Func<string?>? SourceReference { get; init; }
}
