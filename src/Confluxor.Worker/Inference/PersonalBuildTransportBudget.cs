using System.Text.Json.Serialization;
using Confluxor.Core;

namespace Confluxor.Worker.Inference;

/// <summary>Installation defaults plus an optional explicit administrator ceiling for personal Build.</summary>
public sealed record PersonalBuildTransportBudget(int FinalUtf8Bytes, int WritableExcerptBytes,
    int RawStreamBytes, int CoordinationSeconds, int CatalogueValiditySeconds)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PersonalBuildLimits? Ceilings { get; init; }

    internal PersonalBuildLimits AuthorizedCeilings => Ceilings ?? PersonalBuildLimits.PilotCeilings;

    internal PersonalBuildLimits Resolve(NativeInferenceRoute route) =>
        new(route.SubscriptionInputLimits ?? PersonalBuildLimits.Compatibility.Input,
            route.OutputTokens, route.TimeoutSeconds, CoordinationSeconds, CatalogueValiditySeconds,
            FinalUtf8Bytes, WritableExcerptBytes, RawStreamBytes);

    internal bool ValidFor(NativeInferenceRoute route) =>
        route.SubscriptionInputLimits is not null && Resolve(route).Within(AuthorizedCeilings);
}
