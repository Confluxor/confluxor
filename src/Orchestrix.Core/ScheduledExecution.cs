using System.Collections.Immutable;
using Orchestrix.Core.Persistence;

namespace Orchestrix.Core.Scheduling;

/// <summary>Trusted composition resolves an exact immutable work version and fresh caller authority.</summary>
public interface IScheduledExecutionResolver
{
    Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, CancellationToken cancellationToken);
}

public sealed record ScheduledExecutionResult(SchedulingResult Scheduling, CoordinatedExecutionResult? Execution = null);

/// <summary>
/// Executes at most one attempt after a newly acknowledged lease and dispatch intent. Replayed or
/// unconfirmed writes never authorize invocation. The existing coordinator retains all policy gates,
/// including its monetary-dispatch denial. Resolution must not invoke a provider or spend resources.
/// </summary>
public sealed class ScheduledExecution(
    DurableScheduling scheduling, IOrchestrationPersistence persistence, ProviderRegistry registry,
    IScheduledExecutionResolver resolver, TimeProvider timeProvider)
{
    private readonly DurableScheduling scheduling = scheduling ?? throw new ArgumentNullException(nameof(scheduling));
    private readonly ExecutionCoordinator coordinator = new(registry, timeProvider,
        persistence ?? throw new ArgumentNullException(nameof(persistence)));
    private readonly ProviderRegistry registry = registry ?? throw new ArgumentNullException(nameof(registry));
    private readonly IScheduledExecutionResolver resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));

    public async Task<ScheduledExecutionResult> RunNextAsync(string worker, TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        await scheduling.RecoverAsync(cancellationToken).ConfigureAwait(false);
        var eligible = await scheduling.EligibleAsync(1, cancellationToken).ConfigureAwait(false);
        return eligible.IsEmpty ? new(new(SchedulingStatus.NoEligibleWork)) :
            await RunAsync(eligible[0].Work.Id, worker, leaseDuration, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ScheduledExecutionResult> RunAsync(Guid jobId, string worker, TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        var acquired = await scheduling.AcquireAsync(jobId, worker, Guid.NewGuid(), leaseDuration, cancellationToken).ConfigureAwait(false);
        if (acquired.Status != SchedulingStatus.Applied) return new(acquired);
        var job = acquired.Job!;
        // A failed resolver leaves an undispatched lease recoverable after its deadline.
        var request = await resolver.ResolveAsync(job.Work, cancellationToken).ConfigureAwait(false);
        if (request is null || !Matches(job.Work, request))
        {
            var deferred = await scheduling.DeferAsync(job.Lease!, null, cancellationToken).ConfigureAwait(false);
            return new(deferred with { Reason = request is null ? SchedulingReason.WorkUnavailable : SchedulingReason.PolicyDenied });
        }
        // Keep a settlement margin inside the lease. A timeout or stopped worker still leaves an
        // intent for reconciliation, never an automatically retryable external operation.
        if (request.CoordinationTimeout <= TimeSpan.Zero || request.CoordinationTimeout + TimeSpan.FromSeconds(10) > leaseDuration)
        {
            var deferred = await scheduling.DeferAsync(job.Lease!, null, cancellationToken).ConfigureAwait(false);
            return new(deferred with { Reason = SchedulingReason.PolicyDenied });
        }
        var dispatchId = Guid.NewGuid();
        var dispatch = await scheduling.DispatchAsync(job.Lease!, dispatchId, cancellationToken).ConfigureAwait(false);
        if (dispatch.Status != SchedulingStatus.Applied) return new(dispatch);
        // A distinct durable execution identity per admitted attempt. The coordinator will reject
        // an existing identity rather than redispatch it. The work reference never carries grants.
        var result = await coordinator.ExecuteAsync(request with { PersistenceExecutionId = dispatchId }, cancellationToken).ConfigureAwait(false);
        var noDispatch = result.Consumption.Attempts == 0;
        var terminal = noDispatch || result.ProviderStatus == ExecutionStatus.Succeeded;
        var observations = job.Work.Resources.Where(r => r.Resource.Kind is not
                (ResourceKind.ConcurrentExecutions or ResourceKind.LocalComputeSlots))
            .Select(r => new ResourceObservation(r.Resource, noDispatch ? 0 : Observed(r.Resource, result.Consumption))).ToImmutableArray();
        var evidence = new SettlementEvidence(Guid.NewGuid(), jobId, terminal, observations, $"execution:{dispatchId:N}");
        using var settlement = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        // Reconciliation is deliberate here: the worker may have completed after its lease expired.
        // Only attributable terminal evidence can release its remaining reservations.
        var settled = await scheduling.ReconcileAsync(evidence, settlement.Token).ConfigureAwait(false);
        return new(settled, result);
    }

    private bool Matches(ScheduledWork work, CoordinatedExecutionRequest request)
    {
        if (request.ProviderId != work.ProviderId || request.TaskId != work.TaskId || request.ProjectId != work.ProjectId ||
            request.PersistenceExecutionId is not null || registry.FindRegistration(work.ProviderId) is not { Enabled: true } registration ||
            registration.Capabilities.Funding != work.Funding)
            return false;
        foreach (var quantity in work.Resources)
        {
            var r = quantity.Resource;
            decimal? bound = r.Kind switch
            {
                ResourceKind.MonetarySpend or ResourceKind.PrepaidDebit => request.SpendingAuthorisation.MonetaryCeiling is { } ceiling &&
                    ceiling.CurrencyCode == r.Currency ? ceiling.Amount : null,
                ResourceKind.UsageCredits => request.SpendingAuthorisation.RequireNoUsageCreditConsumption ? 0 : request.Budget.MaximumAdditionalUsageCredits,
                ResourceKind.SubscriptionPercent => quantity.Amount, // Explicit admission budget; never inferred from tokens or currency.
                ResourceKind.InputTokens => request.Budget.MaximumInputTokens,
                ResourceKind.OutputTokens => request.Budget.MaximumOutputTokens,
                ResourceKind.TotalTokens => request.Budget.MaximumTotalTokens,
                ResourceKind.DurationTicks => request.CoordinationTimeout.Ticks,
                ResourceKind.Attempts => 1,
                ResourceKind.ConcurrentExecutions => 1,
                ResourceKind.LocalComputeSlots => request.Estimate.LocalComputeSlots,
                _ => null
            };
            if (bound is null or < 0 || quantity.Amount < bound) return false;
        }
        return true;
    }

    private static decimal? Observed(ResourceKey key, ObservedExecutionResources value) => key.Kind switch
    {
        ResourceKind.MonetarySpend => value.MeteredSpend is { } spend && spend.CurrencyCode == key.Currency ? spend.Amount : null,
        ResourceKind.PrepaidDebit => value.PrepaidCreditDebit is { } debit && debit.CurrencyCode == key.Currency ? debit.Amount : null,
        ResourceKind.UsageCredits => value.AdditionalUsageCredits,
        ResourceKind.InputTokens => value.Tokens?.InputTokens,
        ResourceKind.OutputTokens => value.Tokens?.OutputTokens,
        ResourceKind.TotalTokens => value.Tokens?.TotalTokens,
        ResourceKind.DurationTicks => value.Duration?.Ticks,
        ResourceKind.Attempts => value.Attempts,
        // Shared quota snapshots cannot establish request-level consumption.
        _ => null
    };
}
