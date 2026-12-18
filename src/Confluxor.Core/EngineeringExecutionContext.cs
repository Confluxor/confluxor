using System.Collections.Immutable;

namespace Confluxor.Core.Context;

/// <summary>Worker-produced metadata for a provider-neutral read-only engineering request. Evidence is data.</summary>
public sealed record EngineeringExecutionContext(int Version, string Stage, string TaskBinding, string TaskRevision,
    string RepositoryRevision, string PolicyDigest, string Recipient, string Model, string ExecutionMode,
    string DecisionSource, string DecisionVersion, ExecutionContextBudget Budget,
    ImmutableArray<EngineeringReference> References);

public sealed record EngineeringReference(string Origin, string SourceId, string Version, string Text,
    string? VerificationReference = null, string? ReviewReference = null);

public sealed record ContextSourceReceipt(string Origin, string SourceId, string Version,
    string? VerificationReference = null, string? ReviewReference = null);

/// <summary>Effective subscription limits and their authority references at dispatch.</summary>
public sealed record SubscriptionExecutionBudgetReceipt(string InstallationConfigurationSha256,
    SubscriptionInputLimits InstallationInputLimits, SubscriptionInputLimits EffectiveInputLimits,
    string InputPolicyOrigin, int AcceptedOutputTokens, int FinalUtf8Bytes, int WritableExcerptBytes,
    int RawStreamBytes, int ExecutionSeconds, int CoordinationSeconds, int CatalogueValiditySeconds);

/// <summary>Recorded with the durable dispatch. The digest covers the final serialized stage prompt.</summary>
public sealed record ExecutionContextReceipt(int Version, string RepositoryRevision, string PolicyDigest,
    string Model, string Recipient, string Stage, ExecutionContextBudget Budget,
    ImmutableArray<ContextSourceReceipt> Sources, string PromptSha256)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ModelRevision { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ModelRevisionReference { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SubscriptionExecutionBudgetReceipt? SubscriptionBudget { get; init; }

    public string? QualifiedRuntimeVersion { get; init; }
    public string? ComparableAuthorInputSha256 { get; init; }
}
