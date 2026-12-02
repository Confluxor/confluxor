using System.Text.Json;
using static Orchestrator.Core.CoordinatedExecutionOutcome;
using static Orchestrator.Core.CoordinationReason;

namespace Orchestrator.Core;

internal static class ExecutionResultValidation
{
    internal static (CoordinatedExecutionOutcome Outcome, CoordinationReason Reason) Validate(
        CoordinatedExecutionRequest request, ProviderCapabilities capabilities, ExecutionResult? result, bool resourceOverrun)
    {
        if (result is null || !Enum.IsDefined(result.Status))
            return (ResultValidationFailed, InvalidProviderResult);

        // Execution status remains visible independently of coordinated acceptance and accounting.
        if (result.Status != ExecutionStatus.Succeeded)
            return result.Status switch
            {
                ExecutionStatus.Cancelled => (Cancelled, ProviderCancelled),
                ExecutionStatus.TimedOut => (TimedOut, ProviderExecutionStatus),
                ExecutionStatus.InvalidOutput => (ResultValidationFailed, InvalidProviderResult),
                _ => (ExecutionFailed, ProviderExecutionStatus)
            };

        if (string.IsNullOrWhiteSpace(result.FinalResponse) || result.ExitCode is not (null or 0) ||
            result.Duration < TimeSpan.Zero || result.AdditionalUsageCreditsConsumed is < 0 ||
            result.LocalComputeSlotsUsed is < 0 || !ValidTokens(result.Usage) || !ValidTelemetry(result.ToolActivity))
            return (ResultValidationFailed, InvalidProviderResult);

        var task = request.Requirements;
        if (task.Enforcement.RequireStructuredOutput && !IsJson(result.FinalResponse))
            return (ResultValidationFailed, InvalidProviderResult);
        if (task.Enforcement.RequireToolActivityTelemetry && result.ToolActivity.Coverage != ToolEventCoverage.CompletedStream)
            return (ResultValidationFailed, RequiredToolTelemetryUnavailable);

        if ((request.Acceptance.RequireZeroObservedToolActivity && result.ToolActivity.AnyObserved) ||
            ViolatesTools(task, capabilities, result.ToolActivity))
            return (ResultValidationFailed, ReportedToolPolicyViolation);

        if (request.Acceptance.ExpectedTrimmedResponse is { } expected && !ResponseMatches(result, expected))
            return (ResultValidationFailed, ExpectedResponseMismatch);
        if (request.Acceptance.RequireTokenUsage && result.Usage is null)
            return (ResultValidationFailed, RequiredTokenUsageUnavailable);

        return resourceOverrun ? (ResultValidationFailed, ObservedResourceLimitExceeded) : (Succeeded, Completed);
    }

    internal static bool ResponseMatches(ExecutionResult result, string expected) =>
        string.Equals(result.FinalResponse?.Trim(), expected, StringComparison.Ordinal);

    internal static bool HasResourceOverrun(CoordinatedExecutionRequest request,
        ProviderCapabilities capabilities, ObservedExecutionResources consumption)
    {
        var budget = request.Budget;
        var usage = consumption.Tokens;
        return usage?.InputTokens > budget.MaximumInputTokens || usage?.OutputTokens > budget.MaximumOutputTokens ||
            usage?.TotalTokens > budget.MaximumTotalTokens || consumption.Duration > budget.MaximumDuration ||
            consumption.Duration > request.Execution.Timeout ||
            consumption.AdditionalUsageCredits > budget.MaximumAdditionalUsageCredits ||
            consumption.LocalComputeSlots > request.LocalComputeSlotsAvailable ||
            (consumption.LocalComputeSlots > 0 && capabilities.Funding != ExecutionFunding.Local) ||
            (consumption.AdditionalUsageCredits > 0 && (capabilities.Funding != ExecutionFunding.Subscription ||
                !request.SpendingAuthorisation.AdditionalUsageCredits ||
                request.SpendingAuthorisation.RequireNoUsageCreditConsumption ||
                capabilities.PreventsAdditionalUsageCredits == CapabilitySupport.Supported));
    }

    internal static ObservedExecutionResources Observed(ExecutionResult? result) => new()
    {
        Tokens = ValidTokens(result?.Usage) ? result?.Usage : null,
        Duration = result?.Duration < TimeSpan.Zero ? null : result?.Duration,
        AdditionalUsageCredits = result?.AdditionalUsageCreditsConsumed is < 0 ? null : result?.AdditionalUsageCreditsConsumed,
        LocalComputeSlots = result?.LocalComputeSlotsUsed is < 0 ? null : result?.LocalComputeSlotsUsed
    };

    private static bool IsJson(string output)
    {
        try
        {
            using var document = JsonDocument.Parse(output);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool ValidTokens(TokenUsage? usage) =>
        usage is null || (usage.InputTokens >= 0 && usage.OutputTokens >= 0 &&
            usage.InputTokens <= long.MaxValue - usage.OutputTokens &&
            usage.CachedInputTokens >= 0 && usage.CachedInputTokens <= usage.InputTokens &&
            usage.CacheWriteInputTokens is not < 0 && !(usage.CacheWriteInputTokens > usage.InputTokens) &&
            usage.ReasoningOutputTokens is not < 0 && !(usage.ReasoningOutputTokens > usage.OutputTokens));

    internal static bool ValidTelemetry(ToolActivity? tools) =>
        tools is not null && Enum.IsDefined(tools.Coverage) && tools.ShellCommands >= 0 &&
        tools.McpCalls >= 0 && tools.FileChanges >= 0 && tools.WebSearches >= 0 && tools.Other >= 0;

    private static bool ViolatesTools(TaskExecutionRequirements task, ProviderCapabilities capabilities, ToolActivity tools)
    {
        var access = task.RequiredAccess.Access;
        var blocksAllTools = (access & ExecutionPolicy.ToolAccess) == 0 &&
            capabilities.ToolIsolation.GetValueOrDefault(ToolIsolationGuarantee.BlocksAllToolExecution) == CapabilitySupport.Supported;
        return (task.Mode == ExecutionMode.PureInference && tools.AnyObserved) ||
            (tools.ShellCommands > 0 && !access.HasFlag(ExecutionAccess.Shell)) ||
            (tools.McpCalls > 0 && !access.HasFlag(ExecutionAccess.Mcp)) ||
            (tools.FileChanges > 0 && !access.HasFlag(ExecutionAccess.FilesystemWrite)) ||
            (tools.WebSearches > 0 && !access.HasFlag(ExecutionAccess.WebSearch)) ||
            (tools.Other > 0 && blocksAllTools);
    }
}
