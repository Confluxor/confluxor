using System.Collections.Immutable;

namespace Confluxor.Core;

public enum ExecutionFunding
{
    Unknown = 0,
    Subscription = 1,
    PrepaidMonetaryCredit = 2,
    MeteredMonetary = 3,
    Local = 4
}

public enum ServiceTierKind
{
    Unknown = 0,
    Standard = 1,
    Fast = 2,
    Priority = 3
}

/// <summary>A nonnegative decimal amount in an explicit three-letter uppercase currency code.</summary>
public sealed record MonetaryAmount(decimal Amount, string CurrencyCode);

public enum MonetaryBudgetScope
{
    Global = 0,
    Provider = 1,
    Project = 2,
    Task = 3,
    Daily = 4,
    Monthly = 5
}

/// <summary>Provider, project and task scopes have an exact identifier. The other scopes have none.</summary>
public sealed record MonetaryBudgetKey(MonetaryBudgetScope Scope, string? Id = null);

/// <summary>Remaining uses the limit's currency. Null means capacity is unknown.</summary>
public sealed record MonetaryBudgetLimit(MonetaryBudgetKey Key, MonetaryAmount Limit, decimal? Remaining);

public sealed record BudgetPolicy
{
    public int MinimumSubscriptionRemainingPercent { get; init; } = 5;
    public TimeSpan MaximumQuotaAge { get; init; } = TimeSpan.FromSeconds(60);
    public bool RequireSecondaryWindow { get; init; }
    public bool RequireSpendControlStatus { get; init; } = true;
    public ImmutableArray<string> RequiredAdditionalBucketIds { get; init; } = [];
    public decimal? MaximumAdditionalUsageCredits { get; init; }
    public long? MaximumInputTokens { get; init; }
    public long? MaximumOutputTokens { get; init; }
    public long? MaximumTotalTokens { get; init; }
    public TimeSpan? MaximumDuration { get; init; }
    public int MaximumAttempts { get; init; } = 1;
    public ImmutableArray<MonetaryBudgetLimit> MonetaryLimits { get; init; } = [];
}

/// <summary>Explicit grants for this proposal, supplied by trusted composition.</summary>
public sealed record SpendingAuthorisation
{
    public bool SubscriptionInference { get; init; }
    public string? PersonalSubscriptionQualification { get; init; }
    public bool AdditionalUsageCredits { get; init; }
    public bool RequireNoUsageCreditConsumption { get; init; }
    public UsageCreditAuthorisation? UsageCreditRoute { get; init; }
    public MonetaryRouteAuthorisation? MonetaryRoute { get; init; }
    public bool MonetaryApiSpending { get; init; }
    public MonetaryAmount? MonetaryCeiling { get; init; }
    public bool PaidFallback { get; init; }
    public bool FastTier { get; init; }
    public bool PriorityTier { get; init; }
    public bool CreditRedemption { get; init; }
}

/// <summary>Estimates for the proposed work. Token counts include cached input and reasoning output.</summary>
public sealed record EstimatedExecutionResources
{
    public decimal? AdditionalUsageCredits { get; init; }
    public MonetaryAmount? PrepaidCreditDebit { get; init; }
    public MonetaryAmount? MeteredSpend { get; init; }
    public long? InputTokens { get; init; }
    public long? OutputTokens { get; init; }
    public TimeSpan? Duration { get; init; }
    public int? Attempts { get; init; } = 1;
    public int? LocalComputeSlots { get; init; }
}

/// <summary>Actual consumption when observed. A missing measurement remains unknown.</summary>
public sealed record ObservedExecutionResources
{
    public decimal? AdditionalUsageCredits { get; init; }
    public MonetaryAmount? PrepaidCreditDebit { get; init; }
    public MonetaryAmount? MeteredSpend { get; init; }
    public TokenUsage? Tokens { get; init; }
    public TimeSpan? Duration { get; init; }
    public int? Attempts { get; init; }
    public int? LocalComputeSlots { get; init; }
}

/// <summary>ObservedAt is the oldest required observation incorporated into the supplied snapshot.</summary>
public sealed record SubscriptionQuotaEvidence(QuotaSnapshot Snapshot, DateTimeOffset ObservedAt)
{
    /// <summary>Explicit identity of the main bucket when supplied outside the quota payload.</summary>
    public string? MainBucketId { get; init; }
}

public sealed record BudgetEvaluationRequest(
    ProviderRegistration? Provider,
    BudgetPolicy Policy,
    SpendingAuthorisation Authorisation,
    EstimatedExecutionResources Estimate,
    DateTimeOffset EvaluationTime)
{
    public string? ProjectId { get; init; }
    public string? TaskId { get; init; }
    public SubscriptionQuotaEvidence? SubscriptionQuota { get; init; }
    public MonetaryApiCreditBalance? PrepaidBalance { get; init; }
    public int? LocalComputeSlotsAvailable { get; init; }
    public int? AttemptsAlreadyUsed { get; init; } = 0;
    public ServiceTier? Tier { get; init; }
    public bool IsFallback { get; init; }
    public bool RedeemCredit { get; init; }
}

public enum BudgetOutcome
{
    Allowed = 0,
    Denied = 1,
    Deferred = 2
}

public enum BudgetReasonCode
{
    WithinBudget = 0,
    InvalidInput = 1,
    ArithmeticOverflow = 2,
    ProviderNotRegistered = 3,
    ProviderDisabled = 4,
    UnknownFunding = 5,
    CreditRedemptionDisabled = 6,
    UnknownServiceTier = 7,
    FastTierNotAuthorised = 8,
    PriorityTierNotAuthorised = 9,
    PaidFallbackNotAuthorised = 10,
    ResourceEstimateUnavailable = 11,
    InputTokenLimitExceeded = 12,
    OutputTokenLimitExceeded = 13,
    TotalTokenLimitExceeded = 14,
    DurationLimitExceeded = 15,
    AttemptLimitExceeded = 16,
    FundingEstimateMismatch = 17,
    SubscriptionNotAuthorised = 18,
    UsageCreditsNotAuthorised = 19,
    UsageCreditPreventionUnconfirmed = 20,
    UsageCreditLimitExceeded = 21,
    UsageCreditCapacityUnavailable = 22,
    UsageCreditCapacityExceeded = 23,
    QuotaUnavailable = 24,
    QuotaStale = 25,
    QuotaInvalid = 26,
    QuotaContradictory = 27,
    OrdinaryUsageDisallowed = 28,
    SpendControlReached = 29,
    SubscriptionReserveInsufficient = 30,
    SubscriptionCapacityExhausted = 31,
    MonetarySpendingNotAuthorised = 32,
    MonetaryCeilingMissing = 33,
    MonetaryCostUnknown = 34,
    CurrencyIncompatible = 35,
    MonetaryCeilingExceeded = 36,
    MonetaryCapacityUnavailable = 37,
    MonetaryLimitExceeded = 38,
    PrepaidBalanceUnavailable = 39,
    PrepaidBalanceInsufficient = 40,
    LocalCapacityUnavailable = 41,
    LocalCapacityInsufficient = 42
}

public enum SubscriptionCreditProtection
{
    NotEvaluated = 0,
    BestEffortQuota = 1,
    ConfirmedPrevention = 2,
    ProviderManaged = 3
}

public sealed record BudgetEvaluationResult(
    BudgetOutcome Outcome,
    BudgetReasonCode Reason,
    DateTimeOffset? EarliestReconsideration = null,
    MonetaryBudgetScope? Scope = null)
{
    public SubscriptionCreditProtection CreditProtection { get; init; }
}

/// <summary>Future atomic reservation command. OperationId identifies an idempotent proposal.</summary>
public sealed record BudgetReservationRequest(Guid OperationId, BudgetEvaluationRequest Evaluation);

public enum BudgetReservationStatus
{
    Unknown = 0,
    Reserved = 1,
    Denied = 2,
    Deferred = 3,
    Conflict = 4
}

/// <summary>A reservation ID is returned only after all applicable resources have been reserved atomically.</summary>
public sealed record BudgetReservationResult(
    BudgetReservationStatus Status, Guid? ReservationId, BudgetEvaluationResult Decision);

/// <summary>Future final settlement keyed by reservation ID. Missing observations require reconciliation.</summary>
public sealed record BudgetReconciliationRequest(Guid ReservationId, ObservedExecutionResources Consumption);
