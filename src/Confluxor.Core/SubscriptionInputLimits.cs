namespace Confluxor.Core;

/// <summary>Pre-dispatch limits for locally assembled subscription input.</summary>
public sealed record SubscriptionInputLimits(int MaximumWords, int MaximumSerializedBytes)
{
    public const int MaximumSupportedSerializedBytes = 65536;
    public static SubscriptionInputLimits Default { get; } = new(2000, 16 * 1024);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => MaximumWords is >= 1 and <= 65536 && MaximumSerializedBytes is >= 1 and <= 65536;

    public bool Within(SubscriptionInputLimits ceiling) => Valid &&
        MaximumWords <= ceiling.MaximumWords && MaximumSerializedBytes <= ceiling.MaximumSerializedBytes;

    public SubscriptionInputLimits Tighten(SubscriptionInputLimits other) =>
        new(Math.Min(MaximumWords, other.MaximumWords), Math.Min(MaximumSerializedBytes, other.MaximumSerializedBytes));
}
