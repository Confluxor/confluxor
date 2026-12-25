using System.Text.Json.Serialization;

namespace Confluxor.Core;

/// <summary>Operator-selected limits for a qualified personal subscription Build.</summary>
public sealed record PersonalBuildLimits(SubscriptionInputLimits Input, int OutputTokens,
    int ExecutionSeconds, int CoordinationSeconds, int CatalogueValiditySeconds,
    int FinalUtf8Bytes, int WritableExcerptBytes, int RawStreamBytes)
{
    public static PersonalBuildLimits Compatibility { get; } = new(SubscriptionInputLimits.Default,
        1024, 30, 60, 60, 32 * 1024, 8 * 1024, 256 * 1024);
    public static PersonalBuildLimits PilotCeilings { get; } = new(
        new(SubscriptionInputLimits.MaximumStored, SubscriptionInputLimits.MaximumStored),
        8192, 120, 150, 180, 64 * 1024, 16 * 1024, 4 * 1024 * 1024);

    [JsonIgnore]
    public bool Valid => Input is { ValidPersonalWire: true } &&
        OutputTokens is > 0 and <= PersonalBuildTechnicalBounds.OutputTokens &&
        ExecutionSeconds is > 0 and <= PersonalBuildTechnicalBounds.TransportSeconds &&
        CoordinationSeconds > ExecutionSeconds && CoordinationSeconds <= PersonalBuildTechnicalBounds.MaximumLeaseSeconds -
            PersonalBuildTechnicalBounds.SettlementMarginSeconds &&
        CatalogueValiditySeconds > ExecutionSeconds && CatalogueValiditySeconds <= PersonalBuildTechnicalBounds.MaximumLeaseSeconds &&
        FinalUtf8Bytes is > 0 and <= PersonalBuildTechnicalBounds.ArtifactBytes &&
        WritableExcerptBytes > 0 && WritableExcerptBytes <= FinalUtf8Bytes &&
        RawStreamBytes >= PersonalBuildTechnicalBounds.ReceiptBytes(FinalUtf8Bytes) &&
        RawStreamBytes <= PersonalBuildTechnicalBounds.ParserBufferBytes;

    public bool Within(PersonalBuildLimits ceiling) => Valid && ceiling.Valid &&
        Input.MaximumWords <= ceiling.Input.MaximumWords &&
        Input.MaximumSerializedBytes <= ceiling.Input.MaximumSerializedBytes &&
        OutputTokens <= ceiling.OutputTokens && ExecutionSeconds <= ceiling.ExecutionSeconds &&
        CoordinationSeconds <= ceiling.CoordinationSeconds && CatalogueValiditySeconds <= ceiling.CatalogueValiditySeconds &&
        FinalUtf8Bytes <= ceiling.FinalUtf8Bytes && WritableExcerptBytes <= ceiling.WritableExcerptBytes &&
        RawStreamBytes <= ceiling.RawStreamBytes;
}

/// <summary>Optional tighter source and proposal limits selected by a pinned Build workflow.</summary>
public sealed record PersonalBuildScopeLimits(SubscriptionInputLimits? Input = null,
    int? FinalUtf8Bytes = null, int? WritableExcerptBytes = null);

/// <summary>Shared wire, allocation and scheduler limits. These are not installation policy.</summary>
public static class PersonalBuildTechnicalBounds
{
    // The managed transport applies this bound to a request body; the native TLS bridge has none of its own. A transfer is
    // bounded by the configured route timeout through the bridge's version 2 revocation transfer, which accepts at most
    // TransportSeconds. Earlier bridge exports keep their fixed FixedNativeTransferSeconds bound, so a longer route
    // requires version 2.
    public const int RequestBytes = 768 * 1024;
    // The range of a stored administrator override (migration 1049). An override only tightens a route's own limit.
    public const int StoredInputBytes = 256 * 1024;
    public const int TransportSeconds = 900;
    public const int FixedNativeTransferSeconds = 300;
    // The verifier uses the same bounded artifact reader on staging and recovery.
    public const int ArtifactBytes = 256 * 1024;
    // A full SSE parse holds the original buffer, UTF-16 text and transient event data.
    public const int ParserBufferBytes = 16 * 1024 * 1024;
    public const int MaximumLeaseSeconds = 60 * 60;
    public const int SettlementMarginSeconds = 10;
    public static readonly TimeSpan SenderProcessOverhead = TimeSpan.FromSeconds(5);
    // Whole-run provisioning sums one reservation for each of the four signed stage roles.
    public const int OutputTokens = int.MaxValue / 4;
    public const int PermitMetadataBytes = 8192;

    // Six ASCII bytes can encode each individual UTF-8 byte in a JSON reply.
    public static int ReceiptBytes(int finalUtf8Bytes) => checked(6 * finalUtf8Bytes + 4096);
    public static int PermitBytes(int requestBytes) => checked(requestBytes + PermitMetadataBytes);
    public static int EnvelopeBytes(int permitBytes) => checked(4 * ((permitBytes + 2) / 3) + 256);
}
