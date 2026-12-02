namespace Orchestrator.Core;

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
    InvalidOutput
}

public sealed record ExecutionRequest(
    string Prompt,
    string Model,
    ReasoningEffort ReasoningEffort,
    string WorkingDirectory,
    ExecutionSandbox Sandbox = ExecutionSandbox.ReadOnly,
    TimeSpan? Timeout = null);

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

public sealed record ExecutionResult(
    ExecutionStatus Status,
    string? SessionId,
    string? FinalResponse,
    TokenUsage? Usage,
    TimeSpan Duration,
    int? ExitCode);
