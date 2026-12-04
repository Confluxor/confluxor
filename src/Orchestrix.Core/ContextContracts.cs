using System.Collections.Immutable;

namespace Orchestrix.Core.Context;

public sealed record ContextScope(string ProjectId, string RepositoryId, string Revision, string TaskId);

public enum ContextOrigin
{
    Repository,
    ReviewedExecution,
    External,
    OwnerDecision
}

public sealed record ContextProvenance(ContextOrigin Origin, string SourceId, DateTimeOffset ObservedAt,
    string ContentVersion, KnowledgeReview? Review = null);

// Even reviewed material is reference data. It confers no execution, tool or disclosure authority.
public sealed record ContextExcerpt(ContextScope Scope, ContextProvenance Provenance, DateTimeOffset RetrievedAt,
    string ReferenceText, int Relevance, int Utf8Bytes, int EstimatedTokens, bool Truncated);

public sealed record ContextQuery(string SearchText, ImmutableArray<string> RepositoryPaths,
    TimeSpan MaximumAge, int MaximumResults, int MaximumBytes, int MaximumEstimatedTokens,
    bool IncludeReviewedHistory = true);

public sealed record ContextResult(ImmutableArray<ContextExcerpt> Excerpts,
    int DeniedOrUnavailablePaths, int StaleSources, bool BudgetLimited);

public interface ILocalContextRetriever
{
    ValueTask<ContextResult> RetrieveAsync(ContextQuery query, CancellationToken cancellationToken = default);
}

public sealed record KnowledgeCandidate(ContextScope Scope, Guid ExecutionId, DateTimeOffset ObservedAt,
    string Summary);

public sealed record KnowledgeReview(string VerificationReference, string ReviewReference,
    DateTimeOffset VerifiedAt, DateTimeOffset ReviewedAt);

/// <summary>
/// Trusted composition supplies an authority that returns a receipt only after independently verifying
/// the attributable outcome and checking approval of this exact scope, execution, timestamp and summary.
/// Repository text, provider output and request-supplied flags cannot issue receipts.
/// </summary>
public interface IKnowledgeReviewAuthority
{
    ValueTask<KnowledgeReview?> FindApprovalAsync(KnowledgeCandidate candidate, CancellationToken cancellationToken);
}

/// <summary>
/// Optional connector boundary for future AWS Context or MCP adapters. A separate trusted host must
/// authorise the connector, recipient and exact outbound query before calling it.
/// </summary>
public interface IExternalContextSource
{
    ValueTask<ImmutableArray<ContextExcerpt>> RetrieveAsync(ContextScope scope, string authorisedQuery,
        int maximumBytes, CancellationToken cancellationToken);
}
