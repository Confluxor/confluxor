using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrator.Core;
using Orchestrator.Core.Persistence;

namespace Orchestrator.Persistence.PostgreSql;

// These storage types are deliberate allowlists. Never serialise requests or provider results.
internal static class PersistenceEvidence
{
    private static readonly JsonSerializerOptions Options = new() { Converters = { new UtcInstantConverter() } };

    internal static string Encode<T>(T evidence) => JsonSerializer.Serialize(evidence, Options);

    internal static T Decode<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new InvalidOperationException("Missing persisted evidence.");

    private sealed class UtcInstantConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.GetDateTimeOffset().ToUniversalTime();

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToUniversalTime());
    }
}

internal sealed record CompletionEvidence(
    CoordinatedExecutionOutcome? Outcome,
    CoordinationReason? Reason,
    ExecutionPolicyOutcome? PolicyOutcome,
    ExecutionPolicyReasonCode? PolicyReason,
    ExecutionPolicyCapability? PolicyCapability,
    ToolIsolationGuarantee? PolicyIsolation,
    ExecutionAccess? PolicyAccess,
    BudgetEvaluationResult? InitialBudget,
    BudgetEvaluationResult? FinalBudget,
    DateTimeOffset? InitialBudgetEvaluatedAt,
    DateTimeOffset? FinalBudgetEvaluatedAt,
    ExecutionStatus? ProviderStatus,
    int? ProviderExitCode,
    TimeSpan? CoordinationDuration,
    ToolActivity? ToolActivity,
    bool? ExpectedResponseMatched,
    bool? ObservedResourceLimitExceeded)
{
    internal static CompletionEvidence From(ExecutionCompletion completion) =>
        new(completion.Outcome, completion.Reason, completion.PolicyOutcome, completion.PolicyReason,
            completion.PolicyCapability, completion.PolicyIsolation, completion.PolicyAccess,
            completion.InitialBudget, completion.FinalBudget, completion.InitialBudgetEvaluatedAt,
            completion.FinalBudgetEvaluatedAt, completion.ProviderStatus, completion.ProviderExitCode,
            completion.CoordinationDuration, completion.ToolActivity, completion.ExpectedResponseMatched,
            completion.ObservedResourceLimitExceeded);

    internal ExecutionCompletion Restore(PersistedExecutionState state, ObservedExecutionResources resources)
    {
        if (Outcome is null && state == PersistedExecutionState.Interrupted)
            return ExecutionCompletion.Interrupted(resources);

        var result = new CoordinatedExecutionResult(
            Outcome ?? throw new InvalidOperationException("Missing coordinated outcome."),
            Reason ?? throw new InvalidOperationException("Missing coordinated reason."),
            [], CoordinationDuration ?? throw new InvalidOperationException("Missing coordination duration."), resources)
        {
            PolicyOutcome = PolicyOutcome,
            PolicyReason = PolicyReason is { } reason
                ? new(reason, string.Empty)
                {
                    Capability = PolicyCapability, Isolation = PolicyIsolation, Access = PolicyAccess!.Value
                }
                : null,
            InitialBudget = InitialBudget,
            FinalBudget = FinalBudget,
            InitialBudgetEvaluatedAt = InitialBudgetEvaluatedAt,
            FinalBudgetEvaluatedAt = FinalBudgetEvaluatedAt,
            ProviderStatus = ProviderStatus,
            ProviderExitCode = ProviderExitCode,
            ToolActivity = ToolActivity,
            ExpectedResponseMatched = ExpectedResponseMatched,
            ObservedResourceLimitExceeded = ObservedResourceLimitExceeded!.Value
        };
        return ExecutionCompletion.FromResult(result, state == PersistedExecutionState.Interrupted);
    }
}
