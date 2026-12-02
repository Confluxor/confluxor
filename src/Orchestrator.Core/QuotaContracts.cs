namespace Orchestrator.Core;

public sealed record RateLimitWindow(int UsedPercent, long? WindowDurationMinutes, DateTimeOffset? ResetsAt);

/// <summary>Non-monetary usage credits reported alongside a subscription quota.</summary>
public sealed record CreditBalance(decimal? Amount, bool HasCredits, bool Unlimited)
{
    /// <summary>The exact reported balance, including values outside the range or precision of <see cref="decimal"/>.</summary>
    public string? ReportedAmount { get; init; }
}

public sealed record MonetaryApiCreditBalance(decimal Amount, string CurrencyCode);

public enum RateLimitResetCreditStatus
{
    Unknown,
    Available,
    Redeeming,
    Redeemed
}

public enum RateLimitResetType
{
    Unknown,
    CodexRateLimits
}

public sealed record RateLimitResetCredit(
    string Id,
    RateLimitResetType ResetType,
    RateLimitResetCreditStatus Status,
    DateTimeOffset GrantedAt,
    DateTimeOffset? ExpiresAt,
    string? Title,
    string? Description);

/// <summary>Details can be absent or can contain fewer entries than the available count.</summary>
public sealed record RateLimitResetCredits(long AvailableCount, IReadOnlyList<RateLimitResetCredit>? Credits);

public sealed record SpendControlLimit(
    string Limit, string Used, int RemainingPercent, DateTimeOffset ResetsAt);

public sealed record RateLimitBucket(
    string? LimitId = null,
    string? LimitName = null,
    string? NormalModelSlug = null,
    RateLimitWindow? Primary = null,
    RateLimitWindow? Secondary = null,
    CreditBalance? Credits = null,
    bool? SpendControlReached = null,
    SpendControlLimit? IndividualLimit = null,
    string? RateLimitReachedType = null);

public enum QuotaObservationSource
{
    ExplicitRead,
    ProviderNotification
}

/// <summary>Origin and receipt of the latest update incorporated into a quota snapshot.</summary>
public sealed record QuotaObservation(
    QuotaObservationSource Source,
    DateTimeOffset ReceivedAt,
    DateTimeOffset? ProviderObservedAt = null)
{
    public bool FromCache { get; init; }
}

public sealed record QuotaSnapshot(
    bool? OrdinaryUsageAllowed,
    RateLimitBucket RateLimits,
    IReadOnlyDictionary<string, RateLimitBucket> RateLimitsByLimitId,
    RateLimitResetCredits? ResetCredits)
{
    /// <summary>Oldest observation in this snapshot, supplied by the source when known.</summary>
    public DateTimeOffset? ObservedAt { get; init; }
    public QuotaObservation? Observation { get; init; }
}
