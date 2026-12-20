using System.Collections.Immutable;
using Confluxor.Core.Persistence;
using Confluxor.Core.Observability;

namespace Confluxor.Core.Scheduling;

public sealed record ReconciliationCase(Guid Job, Guid Dispatch, long Version, string Reason)
{
    public DateTimeOffset? LeaseExpiresAtUtc { get; init; }
    public ReconciliationHeldCapacity? HeldCapacity { get; init; }
}
public sealed record ReconciliationHeldCapacity(decimal? GlobalOutputTokens, decimal? ProviderOutputTokens,
    decimal? GlobalConcurrency, decimal? ProviderConcurrency)
{
    public static ReconciliationHeldCapacity? Create(decimal? globalOutput, decimal? providerOutput,
        decimal? globalConcurrency, decimal? providerConcurrency) =>
        globalOutput is null && providerOutput is null && globalConcurrency is null && providerConcurrency is null
            ? null : new(globalOutput, providerOutput, globalConcurrency, providerConcurrency);
}

public sealed record ReceiptResolution(SchedulingStatus Status, ScheduledState? State = null);

public interface IAuthenticatedWorkspaceReconciliation
{
    Task<ImmutableArray<ReconciliationCase>?> ListAsync(Guid workspace, Guid actor, Guid after, int limit,
        Func<bool> currentIdentity, CancellationToken token);
    Task<ReceiptResolution> ResolveAsync(Guid workspace, Guid actor, Guid job, Guid dispatch, long version,
        Func<bool> hasCurrentIdentity, CancellationToken token);
}

/// <summary>Review outstanding effects using terminal evidence already held in trusted runtime custody.</summary>
public sealed class WorkspaceReconciliation(IAtomicSchedulingStorage storage,
    Func<Guid, CancellationToken, Task<ExecutionRecord?>> readExecution, TimeProvider clock) : IAuthenticatedWorkspaceReconciliation
{
    public IWorkspaceResponseDelivery? ResponseDelivery => storage as IWorkspaceResponseDelivery;
    public ProviderRegistry? Providers { get; init; }

    public Task<ImmutableArray<ReconciliationCase>?> ListAsync(Guid workspace, Guid actor, Guid after, int limit,
        Func<bool> currentIdentity, CancellationToken token) =>
        ListAsync(Guid.NewGuid(), workspace, actor, after, limit, currentIdentity, token);

    public async Task<ImmutableArray<ReconciliationCase>?> ListAsync(Guid decisionId, Guid workspace, Guid actor, Guid after,
        int limit, Func<bool> currentIdentity, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        if (decisionId == Guid.Empty || workspace == Guid.Empty || actor == Guid.Empty ||
            storage is not IReconciliationDecisionStore authority) return null;
        var request = new ReconciliationDecision(decisionId, workspace, actor, default, default, 0,
            ReconciliationPhase.CaseDisclosure, after, limit);
        var result = await authority.DecideReconciliationAsync(request, null, currentIdentity, token);
        return currentIdentity() ? result.Cases : null;
    }

    public async Task<ImmutableArray<ReconciliationCase>?> ListAsync(Guid workspace, Guid actor, Guid after, int limit,
        CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        if (storage is IReconciliationDecisionStore) return await ListAsync(workspace, actor, after, limit, () => true, token);
        return (await ReadAsync(token)).ReconciliationCases(workspace, actor, after, limit);
    }

    public Task<ReceiptResolution> ResolveAsync(Guid workspace, Guid actor, Guid job, Guid dispatch, long version,
        CancellationToken token) => ResolveAsync(workspace, actor, job, dispatch, version, () => true, false, token);

    public Task<ReceiptResolution> ResolveAsync(Guid workspace, Guid actor, Guid job, Guid dispatch, long version,
        Func<bool> hasCurrentIdentity, CancellationToken token) =>
        ResolveAsync(workspace, actor, job, dispatch, version, hasCurrentIdentity, true, token);

    public Task<ReceiptResolution> ResolveBillingReceiptAsync(Guid decisionId, Guid workspace, Guid actor, Guid job,
        Guid dispatch, long version, Func<bool> currentIdentity, CancellationToken token) =>
        ResolveAsync(decisionId, workspace, actor, job, dispatch, version, currentIdentity, token);

    public Task<ReceiptResolution> ResolveAsync(Guid decisionId, Guid workspace, Guid actor, Guid job,
        Guid dispatch, long version, Func<bool> currentIdentity, CancellationToken token) =>
        decisionId == Guid.Empty ? throw new ArgumentException("A reconciliation decision must be identified.", nameof(decisionId)) :
        ResolveAsync(workspace, actor, job, dispatch, version, currentIdentity, true, token, decisionId);

    private async Task<ReceiptResolution> ResolveAsync(Guid workspace, Guid actor, Guid job, Guid dispatch, long version,
        Func<bool> hasCurrentIdentity, bool requireDurableDecision, CancellationToken token, Guid? decisionId = null)
    {
        if (workspace == Guid.Empty || actor == Guid.Empty || job == Guid.Empty || dispatch == Guid.Empty || version < 1 ||
            requireDurableDecision && storage is not IReconciliationDecisionStore) return new(SchedulingStatus.Denied);
        var decision = new ReconciliationDecision(decisionId ?? Guid.NewGuid(), workspace, actor, job, dispatch, version,
            ReconciliationPhase.ReceiptAdmission);
        var admission = await DecideAsync(decision, null);
        var result = admission.Resolution;
        if (result.Status == SchedulingStatus.Applied)
        {
            AuthoritativeProviderOutcome? outcome = null;
            var checkpoint = await new DurableScheduling(storage).ReadCheckpointAsync(job, 0, token);
            var verifiedSenderRequired = checkpoint.Current?.ProviderDispatch is { PersonalProviderManagedSubscription: true };
            var receipt = !verifiedSenderRequired && hasCurrentIdentity() ? await readExecution(dispatch, token) : null;
            if (Providers is { } providers && hasCurrentIdentity() &&
                (receipt?.FinishedAt is null || receipt.Completion?.State == PersistedExecutionState.Interrupted))
            {
                if (checkpoint is { Job: { State: ScheduledState.ReconciliationRequired } scheduled,
                        Current.ProviderDispatch: { } binding } &&
                    scheduled.Version == version && scheduled.DispatchId == dispatch &&
                    scheduled.Lease?.Epoch == binding.LeaseEpoch && binding.Workspace == workspace &&
                    binding.Job == job && binding.Dispatch == dispatch && hasCurrentIdentity() &&
                    providers.FindRegistration(binding.Provider)?.OutcomeAuthority is { } provider &&
                    provider.CanRead(binding))
                    outcome = await provider.LookupAsync(binding, token);
            }
            result = (await DecideAsync(decision with { Phase = ReconciliationPhase.Settlement, ProviderOutcome = outcome },
                outcome is null ? receipt : null)).Resolution;
        }
        if (result.Status is SchedulingStatus.NotFound or SchedulingStatus.Denied) return new(SchedulingStatus.NotFound);
        var disclosure = await DecideAsync(decision with { Phase = ReconciliationPhase.ResultDisclosure }, null);
        if (!hasCurrentIdentity() || disclosure.Resolution.Status is SchedulingStatus.NotFound or SchedulingStatus.Denied)
            return new(SchedulingStatus.NotFound);
        return disclosure.Resolution.Status == SchedulingStatus.Conflict ? new(SchedulingStatus.Conflict) : result;

        Task<ReconciliationDecisionResult> DecideAsync(ReconciliationDecision step, ExecutionRecord? receipt)
        {
            if (storage is IReconciliationDecisionStore authority)
                return authority.DecideReconciliationAsync(step, receipt, hasCurrentIdentity, token);
            // Storage-only callers retain the same atomic membership and receipt checks. The authenticated
            // management entry point above requires durable decision support before reaching this path.
            return storage.TransactAsync(tx => step.Evaluate(tx, hasCurrentIdentity(), receipt), token);
        }
    }

    private async Task<SchedulingTransaction> ReadAsync(CancellationToken token)
    {
        var snapshot = await storage.ReadAsync(token);
        var now = clock.GetUtcNow();
        return new(snapshot, now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)));
    }
}

public sealed partial class SchedulingTransaction
{
    internal ImmutableArray<ReconciliationCase>? ReconciliationCases(Guid workspace, Guid actor, Guid after, int limit)
    {
        if (!IsWorkspaceAdministrator(workspace, actor)) return null;
        var registered = clarifications.Where(c => c.Kind == ClarificationEventKind.Registered &&
            TryWorkspace(c.Inputs.Authority.Scope.Workspace, out var owner) && owner == workspace &&
            c.Inputs.MembershipRevision.HasValue).Select(c => c.JobId).ToHashSet();
        return jobs.Values.Where(j => j.State == ScheduledState.ReconciliationRequired && j.DispatchId.HasValue &&
                j.Work.Id.CompareTo(after) > 0 && registered.Contains(j.Work.Id))
            .OrderBy(j => j.Work.Id).Take(limit)
            .Select(j => new ReconciliationCase(j.Work.Id, j.DispatchId!.Value, j.Version, j.Reason.ToString())
                { LeaseExpiresAtUtc = j.LeaseExpiresAt, HeldCapacity = HeldCapacity(j) })
            .ToImmutableArray();

        ReconciliationHeldCapacity? HeldCapacity(ScheduledJob job)
        {
            var held = reservations.Values.Where(row => row.JobId == job.Work.Id && row.Epoch == job.Lease?.Epoch && row.Held > 0)
                .Join(accounts.Values, row => row.AccountId, account => account.Definition.Id,
                    (row, account) => (row.Held, account.Definition))
                .ToArray();
            decimal? ScopeTotal(CapacityScope scope, ResourceKind kind)
            {
                var total = held.Where(row => row.Definition.Scope == scope && row.Definition.Resource.Kind == kind &&
                    (scope != CapacityScope.Provider || row.Definition.ScopeId == job.Work.ProviderId)).Sum(row => row.Held);
                return total > 0 ? total : null;
            }
            return ReconciliationHeldCapacity.Create(ScopeTotal(CapacityScope.Global, ResourceKind.OutputTokens),
                ScopeTotal(CapacityScope.Provider, ResourceKind.OutputTokens),
                ScopeTotal(CapacityScope.Global, ResourceKind.ConcurrentExecutions),
                ScopeTotal(CapacityScope.Provider, ResourceKind.ConcurrentExecutions));
        }
    }

    internal ReceiptResolution CheckResolution(Guid workspace, Guid actor, Guid id, Guid dispatch, long version)
    {
        if (!IsWorkspaceAdministrator(workspace, actor) || !jobs.TryGetValue(id, out var job) ||
            clarifications.FirstOrDefault(c => c.JobId == id && c.Kind == ClarificationEventKind.Registered)?.Inputs is not { } binding ||
            !binding.MembershipRevision.HasValue || !TryWorkspace(binding.Authority.Scope.Workspace, out var owner) || owner != workspace)
            return new(SchedulingStatus.NotFound);
        if (!job.Governed || job.DispatchId != dispatch) return new(SchedulingStatus.Conflict);
        // Either authorized recovery path may have won. A completed provider settlement
        // acknowledges the exact preceding case without writing a second terminal event.
        var senderAttestationRequired = RequiresPersonalSenderReceipt(id);
        if (job is { State: ScheduledState.Completed, TerminalConfirmed: true } &&
            version == job.Version - 1 && (ProviderCostKind(job.Work.Funding) is not null || senderAttestationRequired) &&
            settlements.Values.Any(row => row.Evidence.JobId == id && row.Evidence.TerminalConfirmed &&
                (row.Evidence.EvidenceReference == $"execution:{dispatch:N}" ||
                 row.Evidence.EvidenceReference.StartsWith($"late-provider:{dispatch:N}:", StringComparison.Ordinal) ||
                 senderAttestationRequired && row.Evidence.EvidenceReference == BuildOutputLimitReference(dispatch) ||
                 senderAttestationRequired && row.Evidence.EvidenceReference == BuildNotSentReference(dispatch))))
            return new(SchedulingStatus.AlreadyApplied, job.State);
        // One terminal execution receipt per dispatch. Preserve the first resolving actor even across retries.
        if (settlements.TryGetValue(dispatch, out var prior))
            return prior.Evidence.JobId == id && prior.Evidence.EvidenceReference.StartsWith(ResolutionReference(dispatch, version), StringComparison.Ordinal)
                ? new(SchedulingStatus.AlreadyApplied, job.State) : new(SchedulingStatus.Conflict);
        return job.State == ScheduledState.ReconciliationRequired && job.Version == version
            ? new(SchedulingStatus.Applied, job.State) : new(SchedulingStatus.Conflict);
    }

    internal ReceiptResolution ApplyReceipt(Guid workspace, Guid actor, Guid id, Guid dispatch, long version, ExecutionRecord? record, Guid request)
    {
        var check = CheckResolution(workspace, actor, id, dispatch, version);
        if (check.Status != SchedulingStatus.Applied) return check;
        var job = jobs[id];
        if (RequiresPersonalSenderReceipt(id) || record is null || record.ExecutionId != dispatch || record.TaskId != job.Work.TaskId ||
            record.ProjectId != job.Work.ProjectId || record.ProviderId != job.Work.ProviderId || record.FinishedAt is null ||
            record.Completion is not { } final || final.State == PersistedExecutionState.Interrupted)
            return new(SchedulingStatus.Conflict, job.State);
        var zero = record.Attempt is null && final.Consumption.Attempts == 0;
        if (!zero && !(record.Attempt?.ExecutionId == dispatch && final.ProviderStatus == ExecutionStatus.Succeeded &&
            final.Consumption.Attempts == 1)) return new(SchedulingStatus.Conflict, job.State);

        var credit = CreditFor(job);
        var observed = job.Work.Resources.Where(q => !Occupancy(q.Resource.Kind))
            .Select(q => new ResourceObservation(q.Resource, zero ? 0 : ScheduledExecution.Observed(q.Resource, final.Consumption)))
            .ToImmutableArray();
        if (credit.Account is not null && ProviderCostKind(job.Work.Funding) is null &&
            reservations.ContainsKey((id, job.Lease!.Epoch, credit.Account.Definition.Id)))
            observed = observed.Add(new(MemberAllowanceUsd, zero ? 0 : credit.Quote?.MaximumUsd));

        // A receipt can settle accounting; its reference cannot authorize a result, a candidate or a publication.
        var result = Reconcile(new SettlementEvidence(dispatch, id, true, observed, ResolutionReference(dispatch, version) + actor.ToString("N"))
        {
            Governance = new(GovernanceRule.FinancialAuthority, GovernanceOutcome.Resolved, request, actor)
        });
        return new(result.Status, result.Job?.State);
    }
    internal ReceiptResolution ApplyProviderReceipt(Guid workspace, Guid actor, Guid id, Guid dispatch, long version,
        AuthoritativeProviderOutcome outcome)
    {
        var check = CheckResolution(workspace, actor, id, dispatch, version);
        if (check.Status != SchedulingStatus.Applied) return check;
        var job = jobs[id];
        var binding = outcome.Dispatch;
        // The provider receipt is independent of the scheduler dispatch. The trusted authority's
        // exact dispatch binding and the committed lease and reservations authorize settlement.
        if (binding.Job != id || binding.Workspace != workspace || binding.Dispatch != dispatch ||
            ProviderCostKind(job.Work.Funding) is null && !RequiresPersonalSenderReceipt(id) ||
            !DurableScheduling.ValidProviderObservation(binding, outcome) || !MatchesProviderDispatch(job, binding) ||
            !outcome.SenderAttestedNotSent && job.Work.Resources.Any(demand => !Occupancy(demand.Resource.Kind) &&
                !outcome.Observations.Any(value => value.Resource == demand.Resource && value.Amount.HasValue)))
            return new(SchedulingStatus.Conflict, job.State);
        // Use the scheduler's exact receipt identity and retained-output disposition. The
        // management decision is audited separately and does not disclose or approve output.
        var result = RecordProviderOutcome(outcome);
        return new(result.Status, result.Job?.State);
    }

    private bool RequiresPersonalSenderReceipt(Guid job) =>
        clarifications.LastOrDefault(row => row.JobId == job && row.Kind == ClarificationEventKind.Dispatched)
            ?.ProviderDispatch is { Funding: ExecutionFunding.Subscription, PersonalProviderManagedSubscription: true };

    private static string ResolutionReference(Guid dispatch, long version) =>
        FormattableString.Invariant($"resolution:{dispatch:N}:{version}:");
}
