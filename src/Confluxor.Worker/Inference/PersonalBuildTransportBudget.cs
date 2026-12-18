using Confluxor.Core.Workflows;
using Confluxor.Core.Scheduling;

namespace Confluxor.Worker.Inference;

/// <summary>Installation limits for the qualified personal Build route.</summary>
public sealed record PersonalBuildTransportBudget(int FinalUtf8Bytes, int WritableExcerptBytes,
    int RawStreamBytes, int CoordinationSeconds, int CatalogueValiditySeconds)
{
    internal const int MaximumOutputTokens = PersonalProviderQualification.MaximumAcceptedOutputTokens;
    internal const int DefaultRawStreamBytes = 256 * 1024;

    internal bool ValidFor(int executionSeconds) =>
        executionSeconds is >= 1 and <= 120 &&
        CoordinationSeconds > executionSeconds && CoordinationSeconds <= 150 &&
        CatalogueValiditySeconds > executionSeconds && CatalogueValiditySeconds <= 180 &&
        FinalUtf8Bytes is >= 1 and <= GeneratedBuildPolicy.MaximumSupportedResponseBytes &&
        WritableExcerptBytes is >= 1 and <= GeneratedBuildPolicy.MaximumSupportedExcerptBytes &&
        WritableExcerptBytes <= FinalUtf8Bytes &&
        RawStreamBytes >= 6 * FinalUtf8Bytes + 4096 && RawStreamBytes <= 4 * 1024 * 1024;
}
