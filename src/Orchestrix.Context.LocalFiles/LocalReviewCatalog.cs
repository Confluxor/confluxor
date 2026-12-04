using Orchestrix.Core.Context;

namespace Orchestrix.Context.LocalFiles;

public sealed record ReviewedKnowledge(KnowledgeCandidate Candidate, KnowledgeReview Review);

/// <summary>
/// An immutable import of approval records from a trusted reviewer. Only trusted composition may
/// construct this catalog, after checking the execution and verification evidence out of band.
/// </summary>
public sealed class LocalReviewCatalog : IKnowledgeReviewAuthority
{
    private readonly Dictionary<Guid, ReviewedKnowledge> records = new();

    public LocalReviewCatalog(IEnumerable<ReviewedKnowledge> approvals)
    {
        foreach (var approval in approvals)
        {
            if (records.Count == LocalContext.MaximumSources)
                throw new ArgumentException("Too many review approvals for a local scope.", nameof(approvals));
            if (!records.TryAdd(approval.Candidate.ExecutionId, approval))
                throw new ArgumentException("Duplicate execution review identity.", nameof(approvals));
        }
    }

    public ValueTask<KnowledgeReview?> FindApprovalAsync(KnowledgeCandidate candidate, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var match = records.GetValueOrDefault(candidate.ExecutionId);
        return ValueTask.FromResult(match is not null && match.Candidate == candidate ? match.Review : null);
    }
}
