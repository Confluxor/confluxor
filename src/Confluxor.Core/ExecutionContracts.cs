namespace Confluxor.Core;

public enum ExecutionMode
{
    AgentExecution,
    PureInference
}

public enum ExecutionSandbox
{
    ReadOnly,
    WorkspaceWrite
}

public enum ExecutionStatus
{
    Succeeded,
    Cancelled,
    TimedOut,
    StartFailed,
    AuthenticationUnavailable,
    ProcessFailed,
    AgentFailed,
    InvalidOutput,
    PolicyUnavailable,
    UnsupportedExecutionMode,
    RateLimited,
    InvalidProviderRequest,
    ProviderUnavailable,
    UnsupportedModel,
    ContextOverflow,
    PartialOutput,
    UnknownProviderOutcome,
    FundingUnavailable
}

public sealed record ScheduledProviderScope(Guid Dispatch, Guid Workspace, Guid Member, Guid WorkId, string Task, string Revision);

public sealed record ExecutionRequest(
    string Prompt,
    string Model,
    ReasoningEffort? ReasoningEffort,
    string? WorkingDirectory,
    ExecutionSandbox? Sandbox = ExecutionSandbox.ReadOnly,
    TimeSpan? Timeout = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ScheduledProviderScope? ScheduledScope { get; internal init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Scheduling.ProviderDispatchBinding? DurableProviderDispatch { get; internal init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public SubscriptionInputLimits? WorkspaceSubscriptionInputLimits { get; internal init; }

    public ExecutionRequest WithSubscriptionInputCeiling(SubscriptionInputLimits? ceiling)
    {
        if (ceiling is null) return this;
        if (!ceiling.ValidPersonalWire) throw new ArgumentException("Invalid subscription input ceiling.", nameof(ceiling));
        return this with { WorkspaceSubscriptionInputLimits = WorkspaceSubscriptionInputLimits?.Tighten(ceiling) ?? ceiling };
    }
    /// <summary>Expiry supplied by the trusted run-grant resolver for a qualified request.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTimeOffset? AuthorityExpiresAt { get; init; }
    /// <summary>Absolute finish time of a durable attempt. Applies in addition to provider and grant limits.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTimeOffset? ExecutionDeadlineUtc { get; init; }

    public TimeSpan LimitExecutionDuration(DateTimeOffset now, TimeSpan limit) =>
        ExecutionDeadlineUtc is { } deadline && deadline - now < limit ? deadline - now : limit;

    [System.Text.Json.Serialization.JsonIgnore]
    public Context.ExecutionContextBudget? ContextBudget { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Context.ExecutionContextReceipt? ContextReceipt { get; init; }
    public ExecutionMode Mode { get; init; } = ExecutionMode.AgentExecution;

    [System.Text.Json.Serialization.JsonIgnore]
    internal Scheduling.ProviderHandoff? ProviderHandoff { get; init; }

    /// <summary>Starts a credential or transport operation under the scheduled authority, when present.</summary>
    public Task<T> StartProviderOperationAsync<T>(Func<CancellationToken, Task<T>> begin, CancellationToken token) =>
        ProviderHandoff is { } handoff ? handoff.StartAsync(begin, token) : begin(token);

    public Task<T> StartSubscriptionProviderOperationAsync<T>(Scheduling.SubscriptionInputDispatchCheck check,
        Func<CancellationToken, Task<T>> begin, CancellationToken token)
    {
        if (check.CommittedDispatch is { } binding && (ProviderHandoff is null || DurableProviderDispatch != binding))
            throw new Scheduling.ProviderHandoffDeniedException();
        return ProviderHandoff is { } handoff ? handoff.StartAsync(begin, token, check) : begin(token);
    }

    /// <summary>Creates a tool-free request without an agent workspace, sandbox setting or reasoning control.</summary>
    public static ExecutionRequest ForPureInference(string prompt, string model, TimeSpan? timeout = null) =>
        new(prompt, model, null, null, null, timeout) { Mode = ExecutionMode.PureInference };
}

/// <summary>Input and output are inclusive totals. The other counters are breakdowns.</summary>
public sealed record TokenUsage(
    long InputTokens,
    long CachedInputTokens,
    long? CacheWriteInputTokens,
    long OutputTokens,
    long? ReasoningOutputTokens)
{
    public long TotalTokens => checked(InputTokens + OutputTokens);
}

/// <summary>Coverage of the provider event stream, independent of which tools it can report.</summary>
public enum ToolEventCoverage
{
    Unavailable,
    Incomplete,
    CompletedStream
}

/// <summary>Counts of observed tool items, including attempts. Zero counts cannot establish absence of tool use.</summary>
public sealed record ToolActivity(
    ToolEventCoverage Coverage,
    int ShellCommands = 0,
    int McpCalls = 0,
    int FileChanges = 0,
    int WebSearches = 0,
    int Other = 0)
{
    public bool AnyObserved => ShellCommands > 0 || McpCalls > 0 || FileChanges > 0 || WebSearches > 0 || Other > 0;
}

public sealed record ExecutionResult(
    ExecutionStatus Status,
    string? SessionId,
    string? FinalResponse,
    TokenUsage? Usage,
    TimeSpan Duration,
    int? ExitCode)
{
    public Observability.GovernanceAdapter? UnavailableAdapter { get; init; }
    public UsageCreditReceipt? UsageCreditReceipt { get; init; }
    public MonetaryChargeReceipt? ChargeReceipt { get; init; }
    public decimal? AdditionalUsageCreditsConsumed { get; init; }
    public int? LocalComputeSlotsUsed { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool OutputLimitExceeded { get; init; }
    public ToolActivity ToolActivity { get; init; } = new(ToolEventCoverage.Unavailable);
}
