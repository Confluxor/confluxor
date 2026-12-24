namespace Confluxor.Core;

/// <summary>Pre-dispatch limits for locally assembled subscription input.</summary>
public sealed record SubscriptionInputLimits(int MaximumWords, int MaximumSerializedBytes)
{
    public const int MaximumStored = 65536;
    public const int MaximumSupportedSerializedBytes = MaximumStored;
    public static SubscriptionInputLimits Default { get; } = new(2000, 16 * 1024);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => MaximumWords is >= 1 and <= MaximumStored && MaximumSerializedBytes is >= 1 and <= MaximumStored;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool ValidPersonalWire => MaximumWords is > 0 and <= PersonalBuildTechnicalBounds.RequestBytes &&
        MaximumSerializedBytes is > 0 and <= PersonalBuildTechnicalBounds.RequestBytes;

    /// <summary>Whether the limits can be stored as an installation override of a personal route's own limits.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ValidStoredOverride => MaximumWords is > 0 and <= PersonalBuildTechnicalBounds.StoredInputBytes &&
        MaximumSerializedBytes is > 0 and <= PersonalBuildTechnicalBounds.StoredInputBytes;

    public bool Within(SubscriptionInputLimits ceiling) => ValidPersonalWire && ceiling.ValidPersonalWire &&
        MaximumWords <= ceiling.MaximumWords && MaximumSerializedBytes <= ceiling.MaximumSerializedBytes;

    public SubscriptionInputLimits ForLegacyRoute() =>
        Tighten(new(MaximumStored, MaximumStored));

    public SubscriptionInputLimits Tighten(SubscriptionInputLimits other) =>
        new(Math.Min(MaximumWords, other.MaximumWords), Math.Min(MaximumSerializedBytes, other.MaximumSerializedBytes));
}
