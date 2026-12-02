namespace Orchestrator.Core.Persistence;

public sealed record ProjectMetadata
{
    public ProjectMetadata(string projectId, DateTimeOffset registeredAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ProjectId = projectId;
        RegisteredAt = registeredAt.ToUniversalTime();
    }

    public string ProjectId { get; }
    public DateTimeOffset RegisteredAt { get; }
}

/// <summary>Task IDs retain their exact spelling within the optional project scope.</summary>
public sealed record TaskMetadata
{
    public TaskMetadata(string taskId, string? projectId, DateTimeOffset registeredAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        if (projectId is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(projectId);

        TaskId = taskId;
        ProjectId = projectId;
        RegisteredAt = registeredAt.ToUniversalTime();
    }

    public string TaskId { get; }
    public string? ProjectId { get; }
    public DateTimeOffset RegisteredAt { get; }
}

public enum PersistedExecutionState
{
    Pending = 0,
    Started = 1,
    Completed = 2,
    Failed = 3,
    Cancelled = 4,
    TimedOut = 5,
    Interrupted = 6
}

/// <summary>Durable dispatch intent. This alone does not prove the provider received the request.</summary>
public sealed record ExecutionAttempt(Guid AttemptId, Guid ExecutionId, DateTimeOffset StartedAt);

/// <summary>One record per coordinated invocation, with at most one dispatch attempt.</summary>
public sealed record ExecutionRecord
{
    public ExecutionRecord(Guid executionId, string taskId, string? projectId, string providerId,
        ExecutionMode mode, DateTimeOffset createdAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        if (projectId is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));

        HistoryKey = new(createdAt, executionId);
        TaskId = taskId;
        ProjectId = projectId;
        ProviderId = providerId;
        Mode = mode;
    }

    public Guid ExecutionId => HistoryKey.Id;
    public DateTimeOffset CreatedAt => HistoryKey.Timestamp;
    public HistoryCursor HistoryKey { get; }
    public string TaskId { get; }
    public string? ProjectId { get; }
    public string ProviderId { get; }
    public ExecutionMode Mode { get; }
    public long Version { get; private init; } = 1;
    public PersistedExecutionState State { get; private init; } = PersistedExecutionState.Pending;
    public ExecutionAttempt? Attempt { get; private init; }
    public DateTimeOffset? FinishedAt { get; private init; }
    public ExecutionCompletion? Completion { get; private init; }

    public ExecutionRecord Start(long expectedVersion, Guid attemptId, DateTimeOffset startedAt)
    {
        RequireVersion(expectedVersion);
        if (State != PersistedExecutionState.Pending)
            throw new InvalidOperationException("Only a pending execution can start.");
        if (attemptId == Guid.Empty || attemptId == ExecutionId)
            throw new ArgumentException("A distinct, nonempty attempt ID is required.", nameof(attemptId));
        if (startedAt < CreatedAt)
            throw new ArgumentOutOfRangeException(nameof(startedAt));

        return this with
        {
            Version = Version + 1,
            State = PersistedExecutionState.Started,
            Attempt = new(attemptId, ExecutionId, startedAt.ToUniversalTime())
        };
    }

    public ExecutionRecord Finish(long expectedVersion, DateTimeOffset finishedAt, ExecutionCompletion completion)
    {
        ArgumentNullException.ThrowIfNull(completion);
        RequireVersion(expectedVersion);
        if (State is not (PersistedExecutionState.Pending or PersistedExecutionState.Started))
            throw new InvalidOperationException("An execution can be finalised only once.");
        if (finishedAt < (Attempt?.StartedAt ?? CreatedAt))
            throw new ArgumentOutOfRangeException(nameof(finishedAt));
        if (Attempt is null && (completion.State is PersistedExecutionState.Completed or PersistedExecutionState.Interrupted ||
            completion.ProviderStatus is not null || completion.ProviderExitCode is not null ||
            completion.Consumption is { Attempts: > 0 } or
                { Tokens: not null } or { AdditionalUsageCredits: not null } or { PrepaidCreditDebit: not null } or
                { MeteredSpend: not null } or { Duration: not null } or { LocalComputeSlots: not null }))
            throw new InvalidOperationException("Dispatch or provider consumption requires a recorded start.");

        return this with
        {
            Version = Version + 1,
            State = completion.State,
            FinishedAt = finishedAt.ToUniversalTime(),
            Completion = completion
        };
    }

    private void RequireVersion(long expectedVersion)
    {
        if (expectedVersion != Version)
            throw new InvalidOperationException("The expected execution version does not match.");
    }
}

/// <summary>Allowlisted final evidence. Coordinator acceptance and provider status remain independent.</summary>
public sealed record ExecutionCompletion
{
    private ExecutionCompletion(CoordinatedExecutionResult? result, bool outcomeUncertain,
        ObservedExecutionResources consumption)
    {
        ArgumentNullException.ThrowIfNull(consumption);
        if (consumption.Attempts is < 0 or > 1 || consumption.Duration < TimeSpan.Zero ||
            consumption.AdditionalUsageCredits < 0 || consumption.LocalComputeSlots < 0 ||
            !ExecutionResultValidation.ValidTokens(consumption.Tokens) ||
            !BudgetPolicyEngine.ValidMoney(consumption.PrepaidCreditDebit) ||
            !BudgetPolicyEngine.ValidMoney(consumption.MeteredSpend))
            throw new ArgumentException("Invalid observed consumption.", nameof(consumption));

        State = outcomeUncertain ? PersistedExecutionState.Interrupted : result!.Outcome switch
        {
            CoordinatedExecutionOutcome.Succeeded => PersistedExecutionState.Completed,
            CoordinatedExecutionOutcome.Cancelled => PersistedExecutionState.Cancelled,
            CoordinatedExecutionOutcome.TimedOut => PersistedExecutionState.TimedOut,
            _ => PersistedExecutionState.Failed
        };
        Outcome = result?.Outcome;
        Reason = result?.Reason;
        PolicyOutcome = result?.PolicyOutcome;
        PolicyReason = result?.PolicyReason?.Code;
        PolicyCapability = result?.PolicyReason?.Capability;
        PolicyIsolation = result?.PolicyReason?.Isolation;
        PolicyAccess = result?.PolicyReason?.Access;
        InitialBudget = result?.InitialBudget;
        FinalBudget = result?.FinalBudget;
        InitialBudgetEvaluatedAt = result?.InitialBudgetEvaluatedAt?.ToUniversalTime();
        FinalBudgetEvaluatedAt = result?.FinalBudgetEvaluatedAt?.ToUniversalTime();
        ProviderStatus = result?.ProviderStatus;
        ProviderExitCode = result?.ProviderExitCode;
        CoordinationDuration = result?.CoordinationDuration;
        ToolActivity = result?.ToolActivity;
        ExpectedResponseMatched = result?.ExpectedResponseMatched;
        ObservedResourceLimitExceeded = result?.ObservedResourceLimitExceeded;
        Consumption = consumption;
    }

    public PersistedExecutionState State { get; }
    public CoordinatedExecutionOutcome? Outcome { get; }
    public CoordinationReason? Reason { get; }
    public ExecutionPolicyOutcome? PolicyOutcome { get; }
    public ExecutionPolicyReasonCode? PolicyReason { get; }
    public ExecutionPolicyCapability? PolicyCapability { get; }
    public ToolIsolationGuarantee? PolicyIsolation { get; }
    public ExecutionAccess? PolicyAccess { get; }
    public BudgetEvaluationResult? InitialBudget { get; }
    public BudgetEvaluationResult? FinalBudget { get; }
    public DateTimeOffset? InitialBudgetEvaluatedAt { get; }
    public DateTimeOffset? FinalBudgetEvaluatedAt { get; }
    public ExecutionStatus? ProviderStatus { get; }
    public int? ProviderExitCode { get; }
    public TimeSpan? CoordinationDuration { get; }
    public ToolActivity? ToolActivity { get; }
    public bool? ExpectedResponseMatched { get; }
    public bool? ObservedResourceLimitExceeded { get; }
    public ObservedExecutionResources Consumption { get; }

    public static ExecutionCompletion FromResult(CoordinatedExecutionResult result, bool outcomeUncertain)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!Enum.IsDefined(result.Outcome) || !Enum.IsDefined(result.Reason) ||
            (outcomeUncertain && result.Outcome == CoordinatedExecutionOutcome.Succeeded) ||
            (result.ProviderStatus is { } status && !Enum.IsDefined(status)) ||
            (result.PolicyOutcome is { } policyOutcome && !Enum.IsDefined(policyOutcome)) ||
            (result.PolicyReason is { } reason && (!Enum.IsDefined(reason.Code) ||
                (reason.Capability is { } capability && !Enum.IsDefined(capability)) ||
                (reason.Isolation is { } isolation && !Enum.IsDefined(isolation)))) ||
            !ValidBudget(result.InitialBudget) || !ValidBudget(result.FinalBudget) ||
            result.CoordinationDuration < TimeSpan.Zero ||
            (result.ToolActivity is { } tools && !ExecutionResultValidation.ValidTelemetry(tools)))
            throw new ArgumentException("Invalid coordinated execution result.", nameof(result));

        return new(result, outcomeUncertain, result.Consumption);
    }

    public static ExecutionCompletion Interrupted(ObservedExecutionResources? consumption = null) =>
        new(null, true, consumption ?? new());

    private static bool ValidBudget(BudgetEvaluationResult? budget) => budget is null ||
        (Enum.IsDefined(budget.Outcome) && Enum.IsDefined(budget.Reason) && Enum.IsDefined(budget.CreditProtection) &&
         (budget.Scope is null || Enum.IsDefined(budget.Scope.Value)));
}

/// <summary>Execution-local, one-based sequence assigned in write order. Timestamps can tie or regress.</summary>
public sealed record PersistedStageEvidence(Guid ExecutionId, long Sequence, ExecutionStageEvidence Evidence);

/// <summary>Numeric, allowlisted quota evidence and its provenance, with optional execution correlation.</summary>
public sealed record ProviderQuotaObservation
{
    public ProviderQuotaObservation(Guid observationId, string providerId, DateTimeOffset recordedAt,
        CoordinatedQuotaEvidence evidence, Guid? executionId = null, ExecutionStage? stage = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentNullException.ThrowIfNull(evidence);
        if (executionId == Guid.Empty || (executionId is null) != (stage is null) ||
            stage is not (null or ExecutionStage.RuntimeQuotaDiscovery or ExecutionStage.PostExecutionQuotaDiscovery))
            throw new ArgumentException("Quota correlation requires an execution ID and a quota discovery stage.", nameof(stage));
        if (evidence.Buckets.IsDefault || evidence.Buckets.Any(bucket => bucket is null) ||
            (evidence.Observation is { } source && !Enum.IsDefined(source.Source)))
            throw new ArgumentException("Invalid quota observation.", nameof(evidence));

        HistoryKey = new(recordedAt, observationId);
        ProviderId = providerId;
        Evidence = evidence;
        ExecutionId = executionId;
        Stage = stage;
    }

    public Guid ObservationId => HistoryKey.Id;
    public DateTimeOffset RecordedAt => HistoryKey.Timestamp;
    public HistoryCursor HistoryKey { get; }
    public string ProviderId { get; }
    public CoordinatedQuotaEvidence Evidence { get; }
    public Guid? ExecutionId { get; }
    public ExecutionStage? Stage { get; }
}
