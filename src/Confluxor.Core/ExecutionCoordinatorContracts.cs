using System.Collections.Immutable;

namespace Confluxor.Core;

/// <summary>Supplied by trusted application composition for a single proposed attempt.</summary>
public sealed record CoordinatedExecutionRequest(
    string ProviderId,
    string TaskId,
    ExecutionRequest Execution,
    TaskExecutionRequirements Requirements,
    ExecutionAuthorisation ExecutionAuthorisation,
    BudgetPolicy Budget,
    SpendingAuthorisation SpendingAuthorisation,
    EstimatedExecutionResources Estimate,
    TimeSpan CoordinationTimeout)
{
    internal Func<ExecutionResult, Task>? ObserveLateResponse { get; init; }

    /// <summary>Trusted composition attaches a resolved contract for governed execution.</summary>
    public Scheduling.ScheduledStepInputs? StepInputs { get; init; }
    public bool ValidateModelAndReasoningEffort { get; init; }
    public ExecutionAcceptanceCriteria Acceptance { get; init; } = new();
    public string? ProjectId { get; init; }
    /// <summary>Stable caller-allocated invocation identity when durable storage is configured.</summary>
    public Guid? PersistenceExecutionId { get; init; }
    internal UsageCreditInvocationLimit? ReservedCreditInvocation { get; init; }
    internal MonetaryInvocationLimit? ReservedMonetaryInvocation { get; init; }
    public ServiceTier? Tier { get; init; }
    /// <summary>Prior attempts supplied by the caller for the applicable budget.</summary>
    public bool IsFallback { get; init; }
    public int? AttemptsAlreadyUsed { get; init; } = 0;
    public MonetaryApiCreditBalance? PrepaidBalance { get; init; }
    public int? LocalComputeSlotsAvailable { get; init; }
}

/// <summary>Retrospective acceptance criteria. Preventive requirements still apply independently.</summary>
public sealed record ExecutionAcceptanceCriteria
{
    public string? ExpectedTrimmedResponse { get; init; }
    public bool RequireZeroObservedToolActivity { get; init; }
    public bool RequireTokenUsage { get; init; }
    public bool RequirePostExecutionQuota { get; init; }
}

public enum CoordinatedExecutionOutcome
{
    Succeeded,
    InvalidRequest,
    ProviderUnavailable,
    CapabilityIncompatible,
    ExecutionPolicyDenied,
    ApprovalRequired,
    BudgetDenied,
    BudgetDeferred,
    RuntimeEvidenceUnavailable,
    ExecutionFailed,
    Cancelled,
    TimedOut,
    ResultValidationFailed,
    PersistenceUnavailable
}

public enum CoordinationReason
{
    Completed = 0,
    InvalidRequest = 1,
    WorkingDirectoryOutsidePolicy = 2,
    ProviderUnknown = 3,
    ProviderDisabled = 4,
    RegistryUnavailable = 5,
    ExecutionModeUnsupported = 6,
    PolicyBindingUnsupported = 7,
    ExecutionPolicy = 8,
    ProviderCapabilityMismatch = 9,
    ProviderAcquisitionFailed = 10,
    BudgetPolicy = 11,
    MonetaryEnforcementUnavailable = 12,
    ExecutionDurationExhausted = 13,
    HealthUnavailable = 14,
    ProviderUnhealthy = 15,
    QuotaDiscoveryUnavailable = 16,
    ProviderExecutionStatus = 17,
    ProviderExecutionException = 18,
    ProviderOperationTimedOut = 19,
    CallerCancelled = 20,
    ProviderCancelled = 21,
    CoordinationDeadlineExceeded = 22,
    ExecutionDeadlineExceeded = 23,
    InvalidProviderResult = 24,
    RequiredToolTelemetryUnavailable = 25,
    ReportedToolPolicyViolation = 26,
    ObservedResourceLimitExceeded = 27,
    ModelCatalogueUnavailable = 28,
    ModelOrReasoningEffortUnsupported = 29,
    ExpectedResponseMismatch = 30,
    RequiredTokenUsageUnavailable = 31,
    PostExecutionQuotaUnavailable = 32,
    PersistenceUnavailable = 33,
    PersistenceConflict = 34,
    MonetaryReceiptUnavailable = 35,
    UsageCreditEnforcementUnavailable = 36,
    UsageCreditReceiptUnavailable = 37
}

public enum ExecutionPersistenceStatus
{
    NotConfigured,
    Rejected,
    Unconfirmed,
    Recorded,
    RecordedWithMissingQuota
}

public enum ExecutionStage
{
    RequestValidation = 0,
    StaticProviderDiscovery = 1,
    CapabilityValidation = 2,
    ExecutionPolicyEvaluation = 3,
    InitialBudgetPreflight = 4,
    ProviderAcquisition = 5,
    RuntimeHealthDiscovery = 6,
    RuntimeQuotaDiscovery = 7,
    FinalBudgetEvaluation = 8,
    ExecutionDispatch = 9,
    ResultValidation = 10,
    ResourceAccounting = 11,
    Completion = 12,
    RuntimeModelValidation = 13,
    PostExecutionQuotaDiscovery = 14
}

public enum ExecutionStageOutcome
{
    Passed = 0,
    Rejected = 1,
    EvidenceRequired = 2,
    Skipped = 3,
    Cancelled = 4,
    TimedOut = 5
}

/// <summary>Allowlisted stage evidence. Raw provider data and effective access paths are omitted.</summary>
public sealed record ExecutionStageEvidence(
    ExecutionStage Stage,
    ExecutionStageOutcome Outcome,
    DateTimeOffset Timestamp,
    CoordinationReason? Reason = null);

public sealed record QuotaBucketEvidence(RateLimitWindow? Primary, RateLimitWindow? Secondary, bool? SpendControlReached,
    int? IndividualRemainingPercent, DateTimeOffset? IndividualResetsAt);

/// <summary>Numeric quota evidence without provider identifiers or free-text labels.</summary>
public sealed record CoordinatedQuotaEvidence(bool? OrdinaryUsageAllowed,
    ImmutableArray<QuotaBucketEvidence> Buckets, DateTimeOffset? ObservedAt, QuotaObservation? Observation);

public sealed record CoordinatedExecutionResult(
    CoordinatedExecutionOutcome Outcome,
    CoordinationReason Reason,
    ImmutableArray<ExecutionStageEvidence> Lifecycle,
    TimeSpan CoordinationDuration,
    ObservedExecutionResources Consumption)
{
    public ExecutionPolicyReason? PolicyReason { get; init; }
    public ExecutionPolicyOutcome? PolicyOutcome { get; init; }
    public BudgetEvaluationResult? InitialBudget { get; init; }
    public BudgetEvaluationResult? FinalBudget { get; init; }
    public DateTimeOffset? InitialBudgetEvaluatedAt { get; init; }
    public DateTimeOffset? FinalBudgetEvaluatedAt { get; init; }
    public DateTimeOffset? QuotaObservedAt { get; init; }
    public CoordinatedQuotaEvidence? QuotaBefore { get; init; }
    public CoordinatedQuotaEvidence? QuotaAfter { get; init; }
    public decimal? UsageCreditBalanceDelta { get; init; }
    public bool? ExpectedResponseMatched { get; init; }
    internal Observability.GovernanceAdapter? UnavailableAdapter { get; init; }
    public ExecutionStatus? ProviderStatus { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool OutputLimitExceeded { get; init; }
    public int? ProviderExitCode { get; init; }
    public ToolActivity? ToolActivity { get; init; }
    public bool ObservedResourceLimitExceeded { get; init; }
    public Guid? PersistenceExecutionId { get; init; }
    public ExecutionPersistenceStatus PersistenceStatus { get; init; }

    /// <summary>Application output available only on acceptance. Keep it out of diagnostic logs.</summary>
    public string? FinalResponse { get; init; }
}
