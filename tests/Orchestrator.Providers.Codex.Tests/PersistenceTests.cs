using System.Text.Json;
using Orchestrator.Core;
using Orchestrator.Core.Persistence;

internal static class PersistenceTests
{
    private static readonly Guid ExecutionId = Guid.Parse("80000000-0000-0000-0000-000000000001");
    private static readonly Guid AttemptId = Guid.Parse("80000000-0000-0000-0000-000000000002");
    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 2, 13, 0, 0, TimeSpan.FromHours(1));

    internal static (string Name, Func<Task> Run)[] Cases { get; } =
    [
        (nameof(PreservesIdentityAndCorrelatesDispatchIntent), PreservesIdentityAndCorrelatesDispatchIntent),
        (nameof(PersistsKnownLifecycleOutcomes), PersistsKnownLifecycleOutcomes),
        (nameof(PersistsUncertaintyIndependentlyOfCoordinatorDeadline), PersistsUncertaintyIndependentlyOfCoordinatorDeadline),
        (nameof(RejectsInvalidTransitionsAndStaleVersions), RejectsInvalidTransitionsAndStaleVersions),
        (nameof(RejectsInvalidIdentityAndQuotaCorrelation), RejectsInvalidIdentityAndQuotaCorrelation),
        (nameof(DistinguishesUnknownFromMeasuredZero), DistinguishesUnknownFromMeasuredZero),
        (nameof(ValidatesMoneyAndInclusiveTokenAccounting), ValidatesMoneyAndInclusiveTokenAccounting),
        (nameof(BoundsHistoryAndOrdersTiesByCanonicalUuid), BoundsHistoryAndOrdersTiesByCanonicalUuid),
        (nameof(ProjectsOnlyAllowlistedEvidence), ProjectsOnlyAllowlistedEvidence)
    ];

    private static ExecutionRecord Pending() =>
        new(ExecutionId, "Task/A", "Project/A", "Provider/A", ExecutionMode.AgentExecution, CreatedAt);

    private static CoordinatedExecutionResult Result(CoordinatedExecutionOutcome outcome, CoordinationReason reason) =>
        new(outcome, reason, [], TimeSpan.FromSeconds(1), new());

    private static Task PreservesIdentityAndCorrelatesDispatchIntent()
    {
        var pending = Pending();
        var project = new ProjectMetadata(pending.ProjectId!, CreatedAt);
        var task = new TaskMetadata(pending.TaskId, project.ProjectId, CreatedAt);
        var started = pending.Start(1, AttemptId, CreatedAt.AddSeconds(1));
        Check.Equal("Project/A", task.ProjectId);
        Check.Equal("Task/A", task.TaskId);
        Check.Equal("Provider/A", started.ProviderId);
        Check.Equal(new HistoryCursor(CreatedAt, ExecutionId), started.HistoryKey);
        Check.Equal(new ExecutionAttempt(AttemptId, ExecutionId, CreatedAt.AddSeconds(1).ToUniversalTime()), started.Attempt);
        Check.Equal(PersistedExecutionState.Started, started.State);
        Check.Equal(PersistedExecutionState.Pending, pending.State);
        Check.Equal(1L, pending.Version);
        Check.Equal(2L, started.Version);
        return Task.CompletedTask;
    }

    private static Task PersistsKnownLifecycleOutcomes()
    {
        var pending = Pending();
        var started = pending.Start(1, AttemptId, CreatedAt);
        (CoordinatedExecutionOutcome Outcome, PersistedExecutionState State)[] cases =
        [
            (CoordinatedExecutionOutcome.Succeeded, PersistedExecutionState.Completed),
            (CoordinatedExecutionOutcome.ResultValidationFailed, PersistedExecutionState.Failed),
            (CoordinatedExecutionOutcome.Cancelled, PersistedExecutionState.Cancelled),
            (CoordinatedExecutionOutcome.TimedOut, PersistedExecutionState.TimedOut)
        ];
        foreach (var (outcome, state) in cases)
        {
            var completion = ExecutionCompletion.FromResult(Result(outcome, CoordinationReason.ProviderExecutionStatus)
                with { ProviderStatus = ExecutionStatus.Succeeded }, outcomeUncertain: false);
            var terminal = started.Finish(2, CreatedAt.AddSeconds(1), completion);
            Check.Equal(state, terminal.State);
            Check.Equal(3L, terminal.Version);
            Check.Equal<ExecutionStatus?>(ExecutionStatus.Succeeded, terminal.Completion?.ProviderStatus);
        }

        var denied = ExecutionCompletion.FromResult(Result(CoordinatedExecutionOutcome.ExecutionPolicyDenied,
            CoordinationReason.ExecutionPolicy) with { Consumption = new() { Attempts = 0 } }, outcomeUncertain: false);
        var rejected = pending.Finish(1, CreatedAt, denied);
        Check.Equal(PersistedExecutionState.Failed, rejected.State);
        Check.Equal(2L, rejected.Version);
        Check.Equal<ExecutionAttempt?>(null, rejected.Attempt);
        return Task.CompletedTask;
    }

    private static Task PersistsUncertaintyIndependentlyOfCoordinatorDeadline()
    {
        var started = Pending().Start(1, AttemptId, CreatedAt);
        var deadline = ExecutionCompletion.FromResult(Result(CoordinatedExecutionOutcome.TimedOut,
            CoordinationReason.ExecutionDeadlineExceeded), outcomeUncertain: true);
        var interrupted = started.Finish(2, CreatedAt, deadline);
        Check.Equal(PersistedExecutionState.Interrupted, interrupted.State);
        Check.Equal<CoordinatedExecutionOutcome?>(CoordinatedExecutionOutcome.TimedOut, interrupted.Completion?.Outcome);

        var crash = started.Finish(2, CreatedAt, ExecutionCompletion.Interrupted());
        Check.Equal<CoordinatedExecutionOutcome?>(null, crash.Completion?.Outcome);
        Check.Equal(new ObservedExecutionResources(), crash.Completion?.Consumption);
        return Task.CompletedTask;
    }

    private static async Task RejectsInvalidTransitionsAndStaleVersions()
    {
        var pending = Pending();
        var started = pending.Start(1, AttemptId, CreatedAt);
        var completion = ExecutionCompletion.Interrupted();
        await Check.ThrowsAsync<InvalidOperationException>(() => Task.FromResult(pending.Finish(1, CreatedAt, completion)));
        await Check.ThrowsAsync<InvalidOperationException>(() => Task.FromResult(started.Finish(1, CreatedAt, completion)));
        await Check.ThrowsAsync<ArgumentOutOfRangeException>(() => Task.FromResult(started.Finish(2, CreatedAt.AddSeconds(-1), completion)));
        await Check.ThrowsAsync<InvalidOperationException>(() => Task.FromResult(started.Start(2, Guid.NewGuid(), CreatedAt)));
        var terminal = started.Finish(2, CreatedAt, completion);
        await Check.ThrowsAsync<InvalidOperationException>(() => Task.FromResult(terminal.Finish(3, CreatedAt, completion)));
        var failedWithUsage = ExecutionCompletion.FromResult(Result(CoordinatedExecutionOutcome.ExecutionFailed,
            CoordinationReason.ProviderExecutionStatus) with { Consumption = new() { Attempts = 1 } }, outcomeUncertain: false);
        await Check.ThrowsAsync<InvalidOperationException>(() => Task.FromResult(pending.Finish(1, CreatedAt, failedWithUsage)));
    }

    private static async Task RejectsInvalidIdentityAndQuotaCorrelation()
    {
        var quota = new CoordinatedQuotaEvidence(null, [], null, null);
        await Check.ThrowsAsync<ArgumentException>(() => Task.FromResult(new TaskMetadata(" ", null, CreatedAt)));
        await Check.ThrowsAsync<ArgumentException>(() => Task.FromResult(new ExecutionRecord(Guid.Empty, "task",
            null, "provider", ExecutionMode.AgentExecution, CreatedAt)));
        await Check.ThrowsAsync<ArgumentException>(() => Task.FromResult(Pending().Start(1, ExecutionId, CreatedAt)));
        await Check.ThrowsAsync<ArgumentException>(() => Task.FromResult(
            new ProviderQuotaObservation(AttemptId, "provider", CreatedAt, quota, ExecutionId)));
        await Check.ThrowsAsync<ArgumentException>(() => Task.FromResult(
            new ProviderQuotaObservation(AttemptId, "provider", CreatedAt, quota, ExecutionId, ExecutionStage.ExecutionDispatch)));
        var correlated = new ProviderQuotaObservation(AttemptId, "provider", CreatedAt, quota,
            ExecutionId, ExecutionStage.PostExecutionQuotaDiscovery);
        Check.Equal<Guid?>(ExecutionId, correlated.ExecutionId);
    }

    private static Task DistinguishesUnknownFromMeasuredZero()
    {
        var unknown = ExecutionCompletion.Interrupted().Consumption;
        var observed = ExecutionCompletion.Interrupted(new()
        {
            AdditionalUsageCredits = 0m,
            Tokens = new(0, 0, null, 0, null),
            MeteredSpend = new(0m, "GBP")
        }).Consumption;
        Check.Equal<decimal?>(null, unknown.AdditionalUsageCredits);
        Check.Equal<TokenUsage?>(null, unknown.Tokens);
        Check.Equal<MonetaryAmount?>(null, unknown.MeteredSpend);
        Check.Equal<decimal?>(0m, observed.AdditionalUsageCredits);
        Check.Equal<long?>(0L, observed.Tokens?.TotalTokens);
        Check.Equal(new MonetaryAmount(0m, "GBP"), observed.MeteredSpend);
        Check.Equal<MonetaryAmount?>(null, observed.PrepaidCreditDebit);
        return Task.CompletedTask;
    }

    private static async Task ValidatesMoneyAndInclusiveTokenAccounting()
    {
        var consumption = new ObservedExecutionResources
        {
            Tokens = new(100, 20, 30, 50, 10),
            PrepaidCreditDebit = new(0.0000000000000000000000000001m, "GBP")
        };
        var stored = ExecutionCompletion.Interrupted(consumption).Consumption;
        Check.Equal<long?>(150L, stored.Tokens?.TotalTokens);
        Check.Equal(consumption.PrepaidCreditDebit, stored.PrepaidCreditDebit);
        await Check.ThrowsAsync<ArgumentException>(() => Task.FromResult(
            ExecutionCompletion.Interrupted(consumption with { PrepaidCreditDebit = new(1m, "gbp") })));
        await Check.ThrowsAsync<ArgumentException>(() => Task.FromResult(
            ExecutionCompletion.Interrupted(consumption with { Tokens = new(100, 101, null, 50, 10) })));
        await Check.ThrowsAsync<ArgumentException>(() => Task.FromResult(
            ExecutionCompletion.Interrupted(consumption with { Tokens = new(long.MaxValue, 0, null, 1, null) })));
    }

    private static async Task BoundsHistoryAndOrdersTiesByCanonicalUuid()
    {
        await Check.ThrowsAsync<ArgumentOutOfRangeException>(() => Task.FromResult(new HistoryQuery(0)));
        await Check.ThrowsAsync<ArgumentOutOfRangeException>(() => Task.FromResult(new StageHistoryQuery(201)));
        await Check.ThrowsAsync<ArgumentOutOfRangeException>(() => Task.FromResult(new StageHistoryQuery(1, -1)));

        var early = new HistoryCursor(CreatedAt.AddMicroseconds(-1), AttemptId);
        var first = new HistoryCursor(CreatedAt, Guid.Parse("7fffffff-ffff-ffff-ffff-ffffffffffff"));
        var second = new HistoryCursor(CreatedAt.ToUniversalTime().AddTicks(9), ExecutionId);
        Check.Equal(new HistoryCursor(CreatedAt, ExecutionId), second);
        Check.Equal(TimeSpan.Zero, second.Timestamp.Offset);
        HistoryCursor[] keys = [early, second, first];
        Check.Sequence([second, first, early], keys.OrderDescending());
        var query = new HistoryQuery(200, second);
        Check.Sequence([first, early], keys.Where(key => key.CompareTo(query.Before) < 0).OrderDescending());
    }

    private static Task ProjectsOnlyAllowlistedEvidence()
    {
        const string privateText = "synthetic-sensitive-sentinel";
        var result = Result(CoordinatedExecutionOutcome.ResultValidationFailed, CoordinationReason.ExpectedResponseMismatch)
            with
            {
                FinalResponse = privateText,
                PolicyOutcome = ExecutionPolicyOutcome.Allowed,
                PolicyReason = new(ExecutionPolicyReasonCode.Compatible, privateText),
                ProviderStatus = ExecutionStatus.Succeeded,
                ExpectedResponseMatched = false
            };
        var terminal = Pending().Start(1, AttemptId, CreatedAt).Finish(2, CreatedAt,
            ExecutionCompletion.FromResult(result, outcomeUncertain: false));
        var payload = JsonSerializer.Serialize(terminal);
        Check.Equal(false, payload.Contains(privateText, StringComparison.Ordinal));
        foreach (var property in new[] { "FinalResponse", "Prompt", "SessionId", "WorkingDirectory", "RawPayload", "ToolArguments" })
            Check.Equal(false, payload.Contains(property, StringComparison.Ordinal));
        Check.Equal<ExecutionPolicyReasonCode?>(ExecutionPolicyReasonCode.Compatible, terminal.Completion?.PolicyReason);
        Check.Equal<bool?>(false, terminal.Completion?.ExpectedResponseMatched);
        return Task.CompletedTask;
    }
}
