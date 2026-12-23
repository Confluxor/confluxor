using System.Globalization;
using System.Text;
using Confluxor.Core;

namespace Confluxor.Worker.Inference;

internal enum SubscriptionPayloadFit { Fits, ExceedsLimit, Invalid }

/// <summary>Bounds valid only for independently qualified upstream request contracts.</summary>
internal static class ProviderPreventiveLimits
{
    internal sealed record SubscriptionBound(string ModelRevision, string Contract, int FramingTokens,
        string SourceSha256, DateTimeOffset ExpiresAt);
    internal sealed record BedrockTariff(string Account, string Region, string Model, string Endpoint, string PriceVersion,
        string Contract, decimal InputUsdPerMillion, decimal OutputUsdPerMillion, decimal OtherMaximumUsd,
        string SourceSha256, DateTimeOffset ExpiresAt);

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static byte[]? LocalSubscriptionPayload(string model, string input, SubscriptionInputLimits limits, bool personalBuild = false) =>
        LocalSubscriptionPayload(model, input, limits, out _, personalBuild);

    internal static byte[]? LocalSubscriptionPayload(string model, string input, SubscriptionInputLimits limits, out int words, bool personalBuild = false) =>
        MeasureLocalSubscriptionPayload(model, input, limits, out words, out var payload, personalBuild) == SubscriptionPayloadFit.Fits
            ? payload : null;

    /// <summary>Distinguishes an exact request that exceeds an enforced limit from one that is not admissible at all.</summary>
    internal static SubscriptionPayloadFit LocalSubscriptionPayloadFit(string model, string input, SubscriptionInputLimits limits,
        bool personalBuild = false) => MeasureLocalSubscriptionPayload(model, input, limits, out _, out _, personalBuild);

    private static SubscriptionPayloadFit MeasureLocalSubscriptionPayload(string model, string input, SubscriptionInputLimits limits,
        out int words, out byte[]? measured, bool personalBuild)
    {
        words = 0;
        measured = null;
        if (!(personalBuild ? limits.ValidPersonalWire : limits.Valid) || string.IsNullOrWhiteSpace(input))
            return SubscriptionPayloadFit.Invalid;
        // Each UTF-16 unit serializes to at least one byte.
        if (input.Length > limits.MaximumSerializedBytes) return SubscriptionPayloadFit.ExceedsLimit;
        // Count each run of Unicode letters or numbers as one word. Combining marks extend
        // an existing word. All other characters delimit words, regardless of locale.
        var inWord = false;
        var remaining = input.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != System.Buffers.OperationStatus.Done)
                return SubscriptionPayloadFit.Invalid;
            remaining = remaining[consumed..];
            var category = Rune.GetUnicodeCategory(rune);
            if (Rune.IsLetterOrDigit(rune) || category is UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber)
            {
                if (!inWord && ++words > limits.MaximumWords) return SubscriptionPayloadFit.ExceedsLimit;
                inWord = true;
            }
            else if (category is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark))
                inWord = false;
        }
        var payload = OpenAiResponsesProvider.SubscriptionPayload(model, input);
        if (payload.Length > limits.MaximumSerializedBytes) return SubscriptionPayloadFit.ExceedsLimit;
        measured = payload;
        return SubscriptionPayloadFit.Fits;
    }

    internal static int? SubscriptionInput(SubscriptionBound? bound, string? modelRevision, string input, int limit, DateTimeOffset deadline)
    {
        // Each token must cover at least one unchanged input byte. No tokenizer
        // normalization, implicit history, context, tools or attachments may add
        // input outside the independently attested framing ceiling.
        if (bound is not { Contract: "exact-utf8-byte-partition-with-bounded-framing-v1", FramingTokens: > 0 } ||
            !QualifiedGateway.Identifier(modelRevision) || bound.ModelRevision != modelRevision ||
            !SourceDigest(bound.SourceSha256) || bound.ExpiresAt < deadline || limit is < 1 or > 4096)
            return null;
        try
        {
            var textBytes = StrictUtf8.GetByteCount(input);
            return textBytes > 0 && textBytes <= limit - bound.FramingTokens ? textBytes + bound.FramingTokens : null;
        }
        catch (EncoderFallbackException) { return null; }
    }

    internal static decimal? BedrockExposure(BedrockTariff? tariff, NativeInferenceRoute route, string priceVersion,
        int inputTokens, int outputTokens, decimal reservedUsd, DateTimeOffset deadline)
    {
        if (tariff is not { Contract: "standard-in-region-text-only-all-in-usd-v1", InputUsdPerMillion: > 0 and <= 1000000,
                OutputUsdPerMillion: > 0 and <= 1000000, OtherMaximumUsd: >= 0 } ||
            tariff.OtherMaximumUsd > route.MaximumMeteredUsd ||
            route.UsesPrivateQwenEnvelope && (route.Model != LocalTokenAccounting.QwenModel || route.Region != "us-east-1" ||
                route.Protocol != NativeInferenceRoute.Converse || route.RequireInputTokenCount) ||
            tariff.Account is not { Length: 12 } account || !account.All(char.IsAsciiDigit) ||
            tariff.Region != route.Region || tariff.Model != route.Model || tariff.Endpoint != route.Endpoint.AbsoluteUri ||
            tariff.PriceVersion != priceVersion || !SourceDigest(tariff.SourceSha256) || tariff.ExpiresAt < deadline ||
            inputTokens < 1 || inputTokens > route.MaximumMeteredInputTokens ||
            outputTokens < 1 || outputTokens > route.MaximumMeteredOutputTokens ||
            reservedUsd <= 0 || reservedUsd > route.MaximumMeteredUsd)
            return null;
        // Round the upper estimate up to the ledger's precision. Accessories,
        // surcharges and any rounding by the provider belong in OtherMaximumUsd.
        decimal raw = (inputTokens * tariff.InputUsdPerMillion + outputTokens * tariff.OutputUsdPerMillion) / 1000000m
            + tariff.OtherMaximumUsd;
        decimal maximum = decimal.Ceiling(raw * 1000000m) / 1000000m;
        return maximum <= reservedUsd ? maximum : null;
    }

    private static bool SourceDigest(string? digest) =>
        digest is { Length: 64 } && digest.All(char.IsAsciiHexDigit) && digest.Any(c => c != '0');
}
