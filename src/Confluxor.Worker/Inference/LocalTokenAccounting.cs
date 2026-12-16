using System.Text;

namespace Confluxor.Worker.Inference;

/// <summary>Independently reviewed token accounting for an exact model revision and wire contract.</summary>
public sealed record LocalTokenQualification(string Mechanism, string Model, string ModelRevision,
    string Endpoint, string EvidenceSha256, DateTimeOffset ExpiresAt, int FramingTokens = 0,
    string? VocabularyPath = null, string? VocabularySha256 = null, string? TemplateSha256 = null);

internal static class LocalTokenAccounting
{
    internal const string Utf8Bound = "exact-utf8-byte-partition-with-bounded-framing-v1";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static bool Qualified(LocalTokenQualification evidence, string model, string? revision,
        Uri endpoint, int limit, DateTimeOffset deadline) =>
        evidence.Model == model && evidence.ModelRevision == revision && QualifiedGateway.Identifier(revision) &&
        evidence.Endpoint == endpoint.AbsoluteUri && QualifiedGateway.ValidDigest(evidence.EvidenceSha256) &&
        evidence.EvidenceSha256.Any(c => c != '0') && evidence.ExpiresAt >= deadline && limit is >= 1 and <= 4096 &&
        evidence.Mechanism switch
        {
            Utf8Bound => evidence is { VocabularyPath: null, VocabularySha256: null, TemplateSha256: null, FramingTokens: > 0 } &&
                evidence.FramingTokens < limit,
            GptOssInputTokenizer.Mechanism => GptOssInputTokenizer.Matches(evidence),
            _ => false
        };

    internal static bool ArtifactReady(LocalTokenQualification evidence) =>
        evidence.Mechanism != GptOssInputTokenizer.Mechanism || GptOssInputTokenizer.Ready(evidence.VocabularyPath!);

    internal static int? Bound(LocalTokenQualification evidence, string model, string? revision, Uri endpoint,
        string text, int byteLimit, int tokenLimit, DateTimeOffset deadline)
    {
        if (!Qualified(evidence, model, revision, endpoint, tokenLimit, deadline) ||
            string.IsNullOrWhiteSpace(text) || text.Length > byteLimit)
            return null;
        try
        {
            var bytes = StrictUtf8.GetByteCount(text);
            if (bytes > byteLimit) return null;
            // The signed evidence must establish byte partitioning of unchanged text, and an
            // independent ceiling for every framing, special and otherwise billable input token.
            if (evidence.Mechanism == Utf8Bound)
                return bytes <= tokenLimit - evidence.FramingTokens ? bytes + evidence.FramingTokens : null;
            var bound = GptOssInputTokenizer.Count(evidence.VocabularyPath!, text, bytes);
            return bound > 0 && bound <= tokenLimit ? bound : null;
        }
        catch (Exception error) when (error is EncoderFallbackException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            return null;
        }
    }
}
