using System.Collections.Immutable;
using System.Text.Json;
using Orchestrator.Core;
using Orchestrator.Core.Persistence;
using static Orchestrator.Core.Persistence.PersistenceWriteResult;

internal static partial class CoordinatorTests
{
    internal static readonly (string Name, Func<Task> Run)[] DurableCases =
    [
        (nameof(DurableStartPrecedesDispatch), DurableStartPrecedesDispatch),
        (nameof(DurableCreateFailureStopsProviderAcquisition), DurableCreateFailureStopsProviderAcquisition),
        (nameof(DurableConcurrentInvocationCannotDispatchTwice), DurableConcurrentInvocationCannotDispatchTwice),
        (nameof(DurableUnconfirmedStartDoesNotDispatchOrFinalise), DurableUnconfirmedStartDoesNotDispatchOrFinalise),
        (nameof(DurableSettlementFailureDoesNotRetryOrReturnOutput), DurableSettlementFailureDoesNotRetryOrReturnOutput),
        (nameof(DurablePolicyDenialLeavesNoAttempt), DurablePolicyDenialLeavesNoAttempt),
        (nameof(DurableCancellationPreservesUncertainOutcome), DurableCancellationPreservesUncertainOutcome),
        (nameof(DurableMissingQuotaRetainsKnownResult), DurableMissingQuotaRetainsKnownResult),
        (nameof(DurableRequestRequiresExplicitIdentity), DurableRequestRequiresExplicitIdentity)
    ];

    private static async Task DurableStartPrecedesDispatch()
    {
        await using var fixture = new Fixture();
        var store = new DurableStore();
        var start = new TaskCompletionSource<PersistenceWriteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = Signal();
        store.StartResult = () => { entered.TrySetResult(); return start.Task; };
        fixture.Provider.Execute = (_, _) =>
        {
            Check.Equal(true, start.Task.IsCompletedSuccessfully);
            Check.Equal(PersistedExecutionState.Started, store.Current?.State);
            return Task.FromResult(Success() with { SessionId = PrivateText, FinalResponse = PrivateText });
        };

        var request = DurableRequest(fixture);
        var operation = new ExecutionCoordinator(fixture.Registry, fixture.Clock, store).ExecuteAsync(request);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Check.Equal(false, fixture.Calls.Contains("execute"));
        start.SetResult(Applied);
        var result = await operation;
        Check.Equal(CoordinatedExecutionOutcome.Succeeded, result.Outcome);
        Check.Equal(ExecutionPersistenceStatus.Recorded, result.PersistenceStatus);
        Check.Equal(request.PersistenceExecutionId, result.PersistenceExecutionId);
        Check.Equal(PersistedExecutionState.Completed, store.Current?.State);
        Check.Equal(3L, store.Current?.Version);
        Check.Equal(15L, store.Current?.Completion?.Consumption.Tokens?.TotalTokens);
        Check.Sequence(result.Lifecycle, store.StartStages.Concat(store.FinishStages));
        Check.Equal(1, store.QuotaCount);
        Check.Equal(false, JsonSerializer.Serialize(store.Current).Contains(PrivateText, StringComparison.Ordinal));
    }

    private static async Task DurableCreateFailureStopsProviderAcquisition()
    {
        await using var fixture = new Fixture();
        var store = new DurableStore { CreateResult = NotFound };
        var result = await new ExecutionCoordinator(fixture.Registry, fixture.Clock, store).ExecuteAsync(DurableRequest(fixture));
        Check.Equal(ExecutionPersistenceStatus.Rejected, result.PersistenceStatus);
        Check.Equal(CoordinationReason.PersistenceConflict, result.Reason);
        Check.Equal(0, fixture.Calls.Count);
        Check.Equal(0, store.FinishCount);
    }

    private static async Task DurableConcurrentInvocationCannotDispatchTwice()
    {
        await using var fixture = new Fixture();
        var entered = Signal();
        var release = Signal();
        var store = new DurableStore();
        fixture.Provider.Execute = async (_, token) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return Success();
        };
        var coordinator = new ExecutionCoordinator(fixture.Registry, fixture.Clock, store);
        var request = DurableRequest(fixture);
        using var cancellation = new CancellationTokenSource();
        var first = coordinator.ExecuteAsync(request, cancellation.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var duplicate = await coordinator.ExecuteAsync(request);
            Check.Equal(ExecutionPersistenceStatus.Rejected, duplicate.PersistenceStatus);
            Check.Equal(CoordinationReason.PersistenceConflict, duplicate.Reason);
            Check.Equal(1, fixture.Calls.Count(item => item == "execute"));
            Check.Equal(0, store.FinishCount);
        }
        finally
        {
            release.TrySetResult();
        }
        Check.Equal(ExecutionPersistenceStatus.Recorded, (await first).PersistenceStatus);
    }

    private static async Task DurableUnconfirmedStartDoesNotDispatchOrFinalise()
    {
        await using var fixture = new Fixture();
        var store = new DurableStore
        {
            StartResult = () => Task.FromException<PersistenceWriteResult>(new IOException(PrivateText))
        };
        var result = await new ExecutionCoordinator(fixture.Registry, fixture.Clock, store).ExecuteAsync(DurableRequest(fixture));
        Check.Equal(ExecutionPersistenceStatus.Unconfirmed, result.PersistenceStatus);
        Check.Equal(CoordinationReason.PersistenceUnavailable, result.Reason);
        Check.Equal(PersistedExecutionState.Started, store.Current?.State);
        Check.Equal(false, fixture.Calls.Contains("execute"));
        Check.Equal(0, store.FinishCount);
        Check.Equal(false, JsonSerializer.Serialize(result).Contains(PrivateText, StringComparison.Ordinal));
    }

    private static async Task DurableSettlementFailureDoesNotRetryOrReturnOutput()
    {
        await using var fixture = new Fixture();
        var store = new DurableStore { LoseFinishAcknowledgement = true };
        var result = await new ExecutionCoordinator(fixture.Registry, fixture.Clock, store).ExecuteAsync(DurableRequest(fixture));
        Check.Equal(ExecutionPersistenceStatus.Unconfirmed, result.PersistenceStatus);
        Check.Equal(CoordinatedExecutionOutcome.PersistenceUnavailable, result.Outcome);
        Check.Equal(ExecutionStatus.Succeeded, result.ProviderStatus);
        Check.Equal(PersistedExecutionState.Completed, store.Current?.State);
        Check.Equal<string?>(null, result.FinalResponse);
        Check.Equal(1, store.FinishCount);
        Check.Equal(0, store.QuotaCount);
        Check.Equal(1, fixture.Calls.Count(item => item == "execute"));
    }

    private static async Task DurablePolicyDenialLeavesNoAttempt()
    {
        await using var fixture = new Fixture();
        var store = new DurableStore();
        var request = DurableRequest(fixture) with { ExecutionAuthorisation = new() };
        var result = await new ExecutionCoordinator(fixture.Registry, fixture.Clock, store).ExecuteAsync(request);
        Check.Equal(CoordinatedExecutionOutcome.ExecutionPolicyDenied, result.Outcome);
        Check.Equal(ExecutionPersistenceStatus.Recorded, result.PersistenceStatus);
        Check.Equal(PersistedExecutionState.Failed, store.Current?.State);
        Check.Equal(2L, store.Current?.Version);
        Check.Equal<ExecutionAttempt?>(null, store.Current?.Attempt);
        Check.Equal(0, store.Current?.Completion?.Consumption.Attempts);
        Check.Equal(ExecutionPolicyOutcome.Denied, store.Current?.Completion?.PolicyOutcome);
        Check.Equal(0, fixture.Calls.Count);
    }

    private static async Task DurableCancellationPreservesUncertainOutcome()
    {
        await using var fixture = new Fixture();
        using var cancel = new CancellationTokenSource();
        var store = new DurableStore();
        fixture.Provider.Execute = async (_, token) =>
        {
            cancel.Cancel();
            await Task.Delay(Timeout.Infinite, token);
            return Success();
        };
        var result = await new ExecutionCoordinator(fixture.Registry, fixture.Clock, store)
            .ExecuteAsync(DurableRequest(fixture), cancel.Token);
        Check.Equal(CoordinatedExecutionOutcome.Cancelled, result.Outcome);
        Check.Equal(PersistedExecutionState.Interrupted, store.Current?.State);
        Check.Equal(ExecutionPersistenceStatus.Recorded, result.PersistenceStatus);
        Check.Equal(1, store.Current?.Completion?.Consumption.Attempts);
        Check.Equal<TokenUsage?>(null, store.Current?.Completion?.Consumption.Tokens);
        Check.Equal(1, store.FinishCount);
    }

    private static async Task DurableMissingQuotaRetainsKnownResult()
    {
        await using var fixture = new Fixture();
        var store = new DurableStore { QuotaResult = Conflict };
        var result = await new ExecutionCoordinator(fixture.Registry, fixture.Clock, store).ExecuteAsync(DurableRequest(fixture));
        Check.Equal(CoordinatedExecutionOutcome.Succeeded, result.Outcome);
        Check.Equal(ExecutionPersistenceStatus.RecordedWithMissingQuota, result.PersistenceStatus);
        Check.Equal(PersistedExecutionState.Completed, store.Current?.State);
        Check.Equal(1, store.FinishCount);
        Check.Equal(1, store.QuotaCount);
    }

    private static async Task DurableRequestRequiresExplicitIdentity()
    {
        await using var fixture = new Fixture();
        var store = new DurableStore();
        var coordinator = new ExecutionCoordinator(fixture.Registry, fixture.Clock, store);
        Check.Equal(CoordinatedExecutionOutcome.InvalidRequest, (await coordinator.ExecuteAsync(fixture.Request)).Outcome);
        Check.Equal(CoordinatedExecutionOutcome.InvalidRequest, (await fixture.Run(DurableRequest(fixture))).Outcome);
        Check.Equal(0, fixture.Calls.Count);
        Check.Equal<ExecutionRecord?>(null, store.Current);
    }

    private static CoordinatedExecutionRequest DurableRequest(Fixture fixture) =>
        fixture.Request with { PersistenceExecutionId = Guid.NewGuid() };

    private sealed class DurableStore : IOrchestrationPersistence
    {
        internal ExecutionRecord? Current { get; private set; }
        internal PersistenceWriteResult CreateResult { get; init; } = Applied;
        internal Func<Task<PersistenceWriteResult>> StartResult { get; set; } = () => Task.FromResult(Applied);
        internal PersistenceWriteResult QuotaResult { get; init; } = Applied;
        internal bool LoseFinishAcknowledgement { get; init; }
        internal int FinishCount { get; private set; }
        internal int QuotaCount { get; private set; }
        internal ImmutableArray<ExecutionStageEvidence> StartStages { get; private set; } = [];
        internal ImmutableArray<ExecutionStageEvidence> FinishStages { get; private set; } = [];

        public Task<PersistenceWriteResult> CreateExecutionAsync(ExecutionRecord execution, CancellationToken token)
        {
            if (Current is not null)
                return Task.FromResult(AlreadyApplied);
            if (CreateResult == Applied)
                Current = execution;
            return Task.FromResult(CreateResult);
        }

        public Task<PersistenceWriteResult> StartExecutionAsync(Guid id, long version, Guid attemptId, DateTimeOffset at,
            ImmutableArray<ExecutionStageEvidence> evidence, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Current = Current!.Start(version, attemptId, at);
            StartStages = evidence;
            return StartResult();
        }

        public Task<PersistenceWriteResult> FinishExecutionAsync(Guid id, long version, DateTimeOffset at,
            ExecutionCompletion completion, ImmutableArray<ExecutionStageEvidence> evidence, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            FinishCount++;
            Current = Current!.Finish(version, at, completion);
            FinishStages = evidence;
            return LoseFinishAcknowledgement ? Task.FromException<PersistenceWriteResult>(new IOException(PrivateText))
                : Task.FromResult(Applied);
        }

        public Task<PersistenceWriteResult> AppendQuotaObservationAsync(ProviderQuotaObservation observation, CancellationToken token)
        {
            Check.Equal(Current?.ExecutionId, observation.ExecutionId);
            Check.Equal(ExecutionStage.RuntimeQuotaDiscovery, observation.Stage);
            Check.Equal(true, Current?.Completion is not null);
            QuotaCount++;
            return Task.FromResult(QuotaResult);
        }

        public Task<PersistenceWriteResult> RegisterProjectAsync(ProjectMetadata project, CancellationToken token) => throw new NotSupportedException();
        public Task<PersistenceWriteResult> RegisterTaskAsync(TaskMetadata task, CancellationToken token) => throw new NotSupportedException();
        public Task<ExecutionRecord?> GetExecutionAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public Task<HistoryPage<ExecutionRecord, HistoryCursor>> ReadExecutionHistoryAsync(string taskId, string? projectId, HistoryQuery query,
            CancellationToken token) => throw new NotSupportedException();
        public Task<HistoryPage<PersistedStageEvidence, StageHistoryQuery>> ReadStageHistoryAsync(Guid id, StageHistoryQuery query,
            CancellationToken token) => throw new NotSupportedException();
        public Task<HistoryPage<ProviderQuotaObservation, HistoryCursor>> ReadQuotaHistoryAsync(string providerId, HistoryQuery query,
            CancellationToken token) => throw new NotSupportedException();
    }
}
