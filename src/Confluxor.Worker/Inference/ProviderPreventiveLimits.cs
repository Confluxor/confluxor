using System.Text;

namespace Confluxor.Worker.Inference;

/// <summary>Bounds valid only for independently qualified upstream request contracts.</summary>
internal static class ProviderPreventiveLimits
{
    internal sealed record SubscriptionBound(string ModelRevision, string Contract, int FramingTokens,
        string SourceSha256, DateTimeOffset ExpiresAt);
    internal sealed record BedrockTariff(string Account, string Region, string Model, string Endpoint, string PriceVersion,
        string Contract, decimal InputUsdPerMillion, decimal OutputUsdPerMillion, decimal OtherMaximumUsd,
        string SourceSha256, DateTimeOffset ExpiresAt);

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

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
                OutputUsdPerMillion: > 0 and <= 1000000, OtherMaximumUsd: >= 0 and <= 0.025m } ||
            tariff.Account is not { Length: 12 } account || !account.All(char.IsAsciiDigit) ||
            tariff.Region != route.Region || tariff.Model != route.Model || tariff.Endpoint != route.Endpoint.AbsoluteUri ||
            tariff.PriceVersion != priceVersion || !SourceDigest(tariff.SourceSha256) || tariff.ExpiresAt < deadline ||
            inputTokens is < 1 or > 4096 || outputTokens is < 1 or > 1024 || reservedUsd is <= 0 or > 0.025m)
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
