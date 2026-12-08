using System.Collections.Immutable;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Observability;

namespace Orchestrix.Core.Scheduling;

public sealed record ReconciliationCase(Guid Job, Guid Dispatch, long Version, string Reason);
public sealed record ReceiptResolution(SchedulingStatus Status, ScheduledState? State = null);

/// <summary>Review outstanding effects and apply only terminal evidence already persisted by the coordinator.</summary>
public sealed class WorkspaceReconciliation(IAtomicSchedulingStorage storage,
    Func<Guid, CancellationToken, Task<ExecutionRecord?>> readExecution, TimeProvider clock)
{
    public async Task<ImmutableArray<ReconciliationCase>?> ListAsync(Guid workspace, Guid actor, Guid after, int limit,
        CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        return (await ReadAsync(token)).ReconciliationCases(workspace, actor, after, limit);
    }

    public Task<ReceiptResolution> ResolveAsync(Guid workspace, Guid actor, Guid job, Guid dispatch, long version,
        CancellationToken token) => ResolveAsync(workspace, actor, job, dispatch, version, () => true, token);

    public async Task<ReceiptResolution> ResolveAsync(Guid workspace, Guid actor, Guid job, Guid dispatch, long version,
        Func<bool> hasCurrentIdentity, CancellationToken token)
    {
        if (job == Guid.Empty || dispatch == Guid.Empty || version < 1) return new(SchedulingStatus.Denied);
        var state = await ReadAsync(token);
        var initial = hasCurrentIdentity() ? state.CheckResolution(workspace, actor, job, dispatch, version)
            : new ReceiptResolution(SchedulingStatus.NotFound);
        var request = Guid.NewGuid();
        await RecordEvaluation(initial);
        if (initial.Status != SchedulingStatus.Applied) return initial;
        if (!hasCurrentIdentity())
        {
            var denied = new ReceiptResolution(SchedulingStatus.NotFound);
            await RecordEvaluation(denied);
            return denied;
        }
        // Only trusted storage selects the immutable completion. The client supplies identifiers and an expected version.
        var record = await readExecution(dispatch, token);
        var result = await storage.TransactAsync(tx => hasCurrentIdentity()
            ? tx.ApplyReceipt(workspace, actor, job, dispatch, version, record, request)
            : new ReceiptResolution(SchedulingStatus.NotFound), token);
        if (result.Status != SchedulingStatus.Applied)
            await RecordEvaluation(result);
        return result;

        Task RecordEvaluation(ReceiptResolution evaluation)
        {
            if (storage is not IGovernanceDecisionJournal journal) return Task.CompletedTask;
            var (outcome, decision) = evaluation.Status switch
            {
                SchedulingStatus.Applied => (GovernanceOutcome.Allowed, SecurityDecision.ReconciliationRequired),
                SchedulingStatus.AlreadyApplied => (GovernanceOutcome.Replayed, SecurityDecision.FinancialReplay),
                SchedulingStatus.Conflict => (GovernanceOutcome.Conflict, SecurityDecision.ConflictingEvidence),
                _ => (GovernanceOutcome.Denied, SecurityDecision.AuthorizationDenied)
            };
            return journal.RecordGovernanceDecisionAsync(new(GovernanceRule.FinancialAuthority, outcome,
                request, actor == Guid.Empty ? null : actor, After: (int)evaluation.Status), decision, token);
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
            .Select(j => new ReconciliationCase(j.Work.Id, j.DispatchId!.Value, j.Version, j.Reason.ToString()))
            .ToImmutableArray();
    }

    internal ReceiptResolution CheckResolution(Guid workspace, Guid actor, Guid id, Guid dispatch, long version)
    {
        if (!IsWorkspaceAdministrator(workspace, actor) || !jobs.TryGetValue(id, out var job) ||
            clarifications.FirstOrDefault(c => c.JobId == id && c.Kind == ClarificationEventKind.Registered)?.Inputs is not { } binding ||
            !binding.MembershipRevision.HasValue || !TryWorkspace(binding.Authority.Scope.Workspace, out var owner) || owner != workspace)
            return new(SchedulingStatus.NotFound);
        if (!job.Governed || job.DispatchId != dispatch) return new(SchedulingStatus.Conflict);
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
        if (record is null || record.ExecutionId != dispatch || record.TaskId != job.Work.TaskId ||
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
    private static string ResolutionReference(Guid dispatch, long version) =>
        FormattableString.Invariant($"resolution:{dispatch:N}:{version}:");
}
