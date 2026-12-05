using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Orchestrix.Core.Context;

namespace Orchestrix.Context.LocalFiles;

public enum KnowledgePromotion { Applied, AlreadyApplied, Denied, Conflict, CapacityReached }

/// <summary>One trusted scope and local snapshot. Compose explicitly in a trusted application.</summary>
public sealed class LocalContext : ILocalContextRetriever
{
    internal const int MaximumSources = 128;
    internal const int MaximumSourceBytes = 64 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private readonly ContextScope scope;
    private readonly Func<string, CancellationToken, ValueTask<(string Text, DateTimeOffset ObservedAt, string Version)?>> readFile;
    private readonly IKnowledgeReviewAuthority? reviewAuthority;
    private readonly TimeProvider clock;
    private readonly Dictionary<Guid, Source> history = new();

    private sealed record Source(ContextProvenance Provenance, string Text);

    public LocalContext(ContextScope scope, string snapshotRoot, IEnumerable<string> allowedPaths,
        IKnowledgeReviewAuthority? reviewAuthority = null, TimeProvider? clock = null)
        : this(scope, new RepositorySnapshot(snapshotRoot, allowedPaths).ReadAsync, reviewAuthority, clock) { }

    /// <summary>The composer verifies immutable regular Git blobs and supplies only authorised paths.</summary>
    public LocalContext(ContextScope scope,
        Func<string, CancellationToken, ValueTask<(string Text, DateTimeOffset ObservedAt, string Version)?>> readAuthorizedBlob,
        IKnowledgeReviewAuthority? reviewAuthority = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (!ValidReference(scope.ProjectId) || !ValidReference(scope.RepositoryId) ||
            !ValidReference(scope.Revision) || !ValidReference(scope.TaskId))
            throw new ArgumentException("A complete, bounded context scope is required.", nameof(scope));

        this.scope = scope;
        readFile = readAuthorizedBlob ?? throw new ArgumentNullException(nameof(readAuthorizedBlob));
        this.reviewAuthority = reviewAuthority;
        this.clock = clock ?? TimeProvider.System;
    }

    public async ValueTask<KnowledgePromotion> PromoteAsync(KnowledgeCandidate candidate,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(candidate);
        if (reviewAuthority is null || candidate.Scope != scope || candidate.ExecutionId == Guid.Empty ||
            candidate.ObservedAt == default || candidate.ObservedAt > clock.GetUtcNow() ||
            string.IsNullOrWhiteSpace(candidate.Summary) || candidate.Summary.Length > MaximumSourceBytes ||
            candidate.Summary.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            return KnowledgePromotion.Denied;

        byte[] bytes;
        try
        {
            bytes = Utf8.GetBytes(candidate.Summary);
        }
        catch (EncoderFallbackException)
        {
            return KnowledgePromotion.Denied;
        }
        if (bytes.Length > MaximumSourceBytes)
            return KnowledgePromotion.Denied;

        var review = await reviewAuthority.FindApprovalAsync(candidate, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (review is null || !ValidReference(review.VerificationReference) || !ValidReference(review.ReviewReference) ||
            review.VerifiedAt < candidate.ObservedAt || review.ReviewedAt < review.VerifiedAt ||
            review.ReviewedAt > clock.GetUtcNow())
            return KnowledgePromotion.Denied;

        var source = new Source(new(ContextOrigin.ReviewedExecution, candidate.ExecutionId.ToString("N"),
            candidate.ObservedAt, "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)), review), candidate.Summary);
        lock (history)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (history.TryGetValue(candidate.ExecutionId, out var previous))
                return previous == source ? KnowledgePromotion.AlreadyApplied : KnowledgePromotion.Conflict;
            if (history.Count == MaximumSources)
                return KnowledgePromotion.CapacityReached;

            history.Add(candidate.ExecutionId, source);
        }
        return KnowledgePromotion.Applied;
    }

    public async ValueTask<ContextResult> RetrieveAsync(ContextQuery query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(query);
        if (query.SearchText is null || query.SearchText.Length > 1024 || query.RepositoryPaths.IsDefault ||
            query.RepositoryPaths.Length > MaximumSources || query.MaximumAge <= TimeSpan.Zero ||
            query.MaximumResults is < 1 or > MaximumSources || query.MaximumBytes < 1 ||
            query.MaximumEstimatedTokens < 1)
            throw new ArgumentException("Invalid context query or limits.", nameof(query));

        var terms = query.SearchText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (terms.Length is < 1 or > 32)
            throw new ArgumentException("Supply between one and 32 distinct search terms.", nameof(query));

        var now = clock.GetUtcNow();
        List<Source> sources;
        lock (history)
            sources = query.IncludeReviewedHistory ? new(history.Values) : new();

        var denied = 0;
        foreach (var path in query.RepositoryPaths.Distinct(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await readFile(path, cancellationToken).ConfigureAwait(false) is { } file)
                sources.Add(new(new(ContextOrigin.Repository, path, file.ObservedAt, file.Version), file.Text));
            else
                denied++;
        }

        var stale = 0;
        var ranked = new List<(Source Source, int Score)>();
        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source.Provenance.ObservedAt > now || now - source.Provenance.ObservedAt > query.MaximumAge)
            {
                stale++;
                continue;
            }

            var score = ContextRelevance.Score(source.Text, terms);
            if (score > 0)
                ranked.Add((source, score));
        }

        var excerpts = ImmutableArray.CreateBuilder<ContextExcerpt>();
        var remaining = Math.Min(query.MaximumBytes, query.MaximumEstimatedTokens);
        var limited = false;
        foreach (var (source, score) in ranked.OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Source.Provenance.ObservedAt)
            .ThenBy(x => x.Source.Provenance.Origin)
            .ThenBy(x => x.Source.Provenance.SourceId, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (remaining == 0 || excerpts.Count == query.MaximumResults)
            {
                limited = true;
                break;
            }

            var chars = 0;
            var bytes = 0;
            foreach (var rune in source.Text.EnumerateRunes())
            {
                if (rune.Utf8SequenceLength > remaining - bytes)
                    break;
                chars += rune.Utf16SequenceLength;
                bytes += rune.Utf8SequenceLength;
            }

            var truncated = chars < source.Text.Length;
            limited |= truncated;
            if (chars == 0)
                continue;

            excerpts.Add(new(scope, source.Provenance, now, source.Text[..chars], score, bytes, bytes, truncated));
            remaining -= bytes;
            if (truncated)
                break;
        }

        return new(excerpts.ToImmutable(), denied, stale, limited);
    }

    private static bool ValidReference(string reference) =>
        !string.IsNullOrWhiteSpace(reference) && reference.Length <= 256 && !reference.Any(char.IsControl);
}
