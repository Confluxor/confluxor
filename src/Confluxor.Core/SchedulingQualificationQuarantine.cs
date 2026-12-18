namespace Confluxor.Core.Scheduling;

public sealed partial class SchedulingTransaction
{
    public PersonalQualificationQuarantine? QualificationQuarantine { private get; init; }
    public Func<bool>? QualificationQuarantineCurrent { private get; init; }

    private LeaseIdentity? QuarantinedLeaseFor(ScheduledJob claimant,
        ScheduledStepInputs? inputs, PersonalProviderQualification? qualification)
    {
        if (QualificationQuarantine is null) return null;
        var intent = inputs?.EngineeringIntent ?? GeneratedStageIntent(claimant.Work.WorkReference);
        if (qualification is null && intent is not { Intent.Imported: true } ||
            !claimant.Governed || claimant.Work.Id == QualificationQuarantine?.Operation)
            return null;
        return QuarantinedLease(claimant.Work.ProviderId, RegisteredWorkspace(inputs), inputs?.Authority.Requester);
    }

    private LeaseIdentity? QuarantinedLease(string provider, Guid? workspace, Guid? owner)
    {
        if (QualificationQuarantine is not { } plan || plan.Provider != provider ||
            plan.Workspace != workspace || plan.Owner != owner || QualificationQuarantineCurrent?.Invoke() != true ||
            !jobs.TryGetValue(plan.Operation, out var original) ||
            original is not { Governed: true, State: ScheduledState.ReconciliationRequired, TerminalConfirmed: false,
                Claims: 1, Lease: { } lease, LeaseExpiresAt: { } expiry } ||
            original.Work.WorkReference != PersonalProviderQualification.WorkReference ||
            original.Work.Funding != ExecutionFunding.Subscription ||
            original.Work.ProviderId != plan.Provider || original.DispatchId != plan.Dispatch || expiry > now ||
            clarifications.LastOrDefault(entry => entry.JobId == plan.Operation && entry.Kind == ClarificationEventKind.Dispatched)
                ?.ProviderDispatch is not { PersonalProviderManagedSubscription: true } dispatch ||
            dispatch.Job != plan.Operation || dispatch.Dispatch != plan.Dispatch || dispatch.LeaseEpoch != lease.Epoch ||
            dispatch.Provider != plan.Provider || dispatch.Workspace != plan.Workspace || dispatch.Principal != plan.Owner ||
            dispatch.Qualification != plan.Qualification || ReservationDigest(lease) != dispatch.ReservationDigest)
            return null;
        return lease;
    }

    private decimal QuarantinedOccupancy(CapacityAccount account, LeaseIdentity? lease)
    {
        // Treat the expired local occupancy as isolated for this acquisition only.
        // The original capacity account and reservation rows retain their full amounts.
        return lease is not null && account.Definition.Resource.Kind == ResourceKind.ConcurrentExecutions &&
            reservations.TryGetValue((lease.JobId, lease.Epoch, account.Definition.Id), out var row) &&
            row is { Reserved: 1, Held: 1, Actual: null } ? row.Held : 0;
    }
}
