using System.Collections.Immutable;
using Orchestrator.Core.Persistence;

namespace Orchestrator.Core;

public sealed partial class ExecutionCoordinator
{
    private sealed class DurableExecution(IOrchestrationPersistence storage, ExecutionRecord record, TimeProvider clock)
    {
        private static readonly TimeSpan SettlementTimeout = TimeSpan.FromSeconds(10);
        private ExecutionRecord current = record;
        private int stagesRecorded;
        private ExecutionPersistenceStatus? failure;

        internal CoordinationReason FailureReason => failure == ExecutionPersistenceStatus.Rejected
            ? CoordinationReason.PersistenceConflict : CoordinationReason.PersistenceUnavailable;

        internal Task<bool> CreateAsync(CancellationToken token) =>
            RequireNewWriteAsync(() => storage.CreateExecutionAsync(current, token), token);

        internal async Task<bool> StartAsync(ImmutableArray<ExecutionStageEvidence> evidence, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var time = AtLeast(current.CreatedAt);
            var attemptId = Guid.NewGuid();
            if (!await RequireNewWriteAsync(
                () => storage.StartExecutionAsync(current.ExecutionId, current.Version, attemptId, time, evidence, token),
                token).ConfigureAwait(false))
                return false;

            current = current.Start(current.Version, attemptId, time);
            stagesRecorded = evidence.Length;
            return true;
        }

        internal async Task<CoordinatedExecutionResult> SettleAsync(CoordinatedExecutionResult result, bool invoked)
        {
            if (failure is not null)
                return Failure(result);

            using var budget = new CancellationTokenSource(SettlementTimeout, clock);
            var token = budget.Token;
            // A local exception, cancellation or unsuccessful provider result may leave external usage unknown.
            var uncertain = invoked && result.ProviderStatus != ExecutionStatus.Succeeded;
            var completion = ExecutionCompletion.FromResult(result,
                outcomeUncertain: uncertain);
            var finishedAt = AtLeast(current.Attempt?.StartedAt ?? current.CreatedAt);
            if (!await RequireNewWriteAsync(() => storage.FinishExecutionAsync(current.ExecutionId, current.Version,
                finishedAt, completion, result.Lifecycle[stagesRecorded..], token), token).ConfigureAwait(false))
                return Failure(result);

            var quotaBefore = await RecordQuotaAsync(result.QuotaBefore, ExecutionStage.RuntimeQuotaDiscovery, token)
                .ConfigureAwait(false);
            var quotaAfter = await RecordQuotaAsync(result.QuotaAfter, ExecutionStage.PostExecutionQuotaDiscovery, token)
                .ConfigureAwait(false);
            return result with
            {
                PersistenceExecutionId = current.ExecutionId,
                PersistenceStatus = quotaBefore && quotaAfter
                    ? ExecutionPersistenceStatus.Recorded : ExecutionPersistenceStatus.RecordedWithMissingQuota
            };
        }

        internal CoordinatedExecutionResult Failure(CoordinatedExecutionResult result) => result with
        {
            Outcome = CoordinatedExecutionOutcome.PersistenceUnavailable,
            Reason = FailureReason,
            PersistenceExecutionId = current.ExecutionId,
            PersistenceStatus = failure ?? ExecutionPersistenceStatus.Unconfirmed,
            FinalResponse = null
        };

        private async Task<bool> RequireNewWriteAsync(Func<Task<PersistenceWriteResult>> write, CancellationToken token)
        {
            var result = await TryWriteAsync(write, token).ConfigureAwait(false);
            if (result == PersistenceWriteResult.Applied)
                return true;

            failure = result is null ? ExecutionPersistenceStatus.Unconfirmed : ExecutionPersistenceStatus.Rejected;
            return false;
        }

        private async Task<bool> RecordQuotaAsync(CoordinatedQuotaEvidence? evidence, ExecutionStage stage, CancellationToken token)
        {
            if (evidence is null)
                return true;
            if (token.IsCancellationRequested)
                return false;
            var result = await TryWriteAsync(() => storage.AppendQuotaObservationAsync(
                new ProviderQuotaObservation(Guid.NewGuid(), current.ProviderId, AtLeast(current.CreatedAt),
                    evidence, current.ExecutionId, stage), token), token).ConfigureAwait(false);
            return result == PersistenceWriteResult.Applied;
        }

        private static async Task<PersistenceWriteResult?> TryWriteAsync(Func<Task<PersistenceWriteResult>> write,
            CancellationToken token)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                return await write().WaitAsync(token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The store can fail after commit. Never redispatch or finalise on an unconfirmed start.
                return null;
            }
        }

        private DateTimeOffset AtLeast(DateTimeOffset earliest)
        {
            var now = clock.GetUtcNow();
            return now < earliest ? earliest : now;
        }
    }
}
