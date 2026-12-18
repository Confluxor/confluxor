namespace Confluxor.Core.Scheduling;

public sealed partial class SchedulingTransaction
{
    public PersonalQualificationQuarantine? QualificationQuarantine { private get; init; }
    public Func<bool>? QualificationQuarantineCurrent { private get; init; }

    public PersonalQualificationQuarantine? AdditionalQualificationQuarantine { private get; init; }

    public PersonalQualificationQuarantine? ThirdQualificationQuarantine { private get; init; }

    public PersonalQualificationQuarantine? FourthQualificationQuarantine { private get; init; }

    public PersonalQualificationQuarantine? FifthQualificationQuarantine { private get; init; }

    private IReadOnlyList<LeaseIdentity> QuarantinedLeasesFor(ScheduledJob claimant,
        ScheduledStepInputs? inputs, PersonalProviderQualification? qualification)
    {
        if (QualificationQuarantine is null) return [];
        var intent = inputs?.EngineeringIntent ?? GeneratedStageIntent(claimant.Work.WorkReference);
        if (qualification is null && intent is not { Intent.Imported: true } ||
            !claimant.Governed || claimant.Work.Id == QualificationQuarantine.Operation ||
            claimant.Work.Id == AdditionalQualificationQuarantine?.Operation ||
            claimant.Work.Id == ThirdQualificationQuarantine?.Operation ||
            claimant.Work.Id == FourthQualificationQuarantine?.Operation ||
            claimant.Work.Id == FifthQualificationQuarantine?.Operation ||
            PersonalOutputPolicy is { Version: 2, Valid: true, Quarantines: { } upgrade } &&
                upgrade.Any(plan => plan.Operation == claimant.Work.Id))
            return [];
        var isolated = QuarantinedLeases(claimant.Work.ProviderId, RegisteredWorkspace(inputs), inputs?.Authority.Requester);
        if (isolated.Count == 0 || intent is not { AuthorRecovery: { } recovery } ||
            !jobs.TryGetValue(intent.Intent.Run, out var parent) || claimant.Work.Id == recovery.Job ||
            UnresolvedAuthorLease(parent, recovery, intent) is not { } original)
            return isolated;
        return isolated.Contains(original) ? isolated : [.. isolated, original];
    }

    private IReadOnlyList<LeaseIdentity> QuarantinedLeases(string provider, Guid? workspace, Guid? owner)
    {
        if (QualificationQuarantine is not { } primary || QualificationQuarantineCurrent?.Invoke() != true)
            return [];
        if (FifthQualificationQuarantine is not null && FourthQualificationQuarantine is null ||
            FourthQualificationQuarantine is not null && ThirdQualificationQuarantine is null ||
            ThirdQualificationQuarantine is not null && AdditionalQualificationQuarantine is null)
            return [];
        var plans = new[] { primary, AdditionalQualificationQuarantine, ThirdQualificationQuarantine, FourthQualificationQuarantine, FifthQualificationQuarantine }.OfType<PersonalQualificationQuarantine>().ToArray();
        bool mixed = PersonalOutputPolicy is { Version: 2, Valid: true };
        if (mixed && PersonalOutputPolicy?.Quarantines is { } authorized && plans.All(authorized.Contains))
            plans = authorized;
        else if (PersonalOutputPolicy is { Version: 2 })
            return [];
        if (plans.Select(plan => plan.Operation).Distinct().Count() != plans.Length ||
            plans.Select(plan => plan.Dispatch).Distinct().Count() != plans.Length)
            return [];
        var leases = plans.Select(plan => QuarantinedLease(plan, provider, workspace, owner, mixed)).OfType<LeaseIdentity>().ToArray();
        return leases.Length == plans.Length ? leases : [];
    }

    private LeaseIdentity? QuarantinedLease(PersonalQualificationQuarantine plan, string provider, Guid? workspace, Guid? owner, bool mixed)
    {
        if (plan.Provider != provider || plan.Workspace != workspace || plan.Owner != owner ||
            !jobs.TryGetValue(plan.Operation, out var original) ||
            original is not { Governed: true, State: ScheduledState.ReconciliationRequired, TerminalConfirmed: false,
                Claims: 1, Lease: { } lease, LeaseExpiresAt: { } expiry } ||
            original.Work.Funding != ExecutionFunding.Subscription ||
            original.Work.ProviderId != plan.Provider || original.DispatchId != plan.Dispatch || expiry > now ||
            clarifications.LastOrDefault(entry => entry.JobId == plan.Operation && entry.Kind == ClarificationEventKind.Dispatched)
                ?.ProviderDispatch is not { PersonalProviderManagedSubscription: true } dispatch ||
            dispatch.Job != plan.Operation || dispatch.Dispatch != plan.Dispatch || dispatch.LeaseEpoch != lease.Epoch ||
            dispatch.Provider != plan.Provider || dispatch.Workspace != plan.Workspace || dispatch.Principal != plan.Owner ||
            dispatch.Qualification != plan.Qualification || ReservationDigest(lease) != dispatch.ReservationDigest)
            return null;
        if (original.Work.WorkReference != PersonalProviderQualification.WorkReference)
        {
            // Author occupancy may be isolated only by the pinned V2 set. Reuse
            // the exact historical author checks used by accepted-author recovery.
            if (!mixed || !TryGeneratedStage(original.Work.WorkReference, out var parentId, out var checkpoint, out var role) ||
                role != "author" || !jobs.TryGetValue(parentId, out var parent) ||
                clarifications.SingleOrDefault(entry => entry.Id == checkpoint && entry.JobId == parentId)
                    ?.Inputs.EngineeringIntent is not { Intent.Imported: true } binding ||
                binding.Intent.Run != parentId || binding.Intent.Workspace != plan.Workspace || binding.Intent.Principal != plan.Owner ||
                binding.RouteVersion != plan.Qualification)
                return null;
            return UnresolvedAuthorLease(parent, plan.Operation, plan.Dispatch, plan.Qualification, binding, checkpoint);
        }
        // The signature binds the original reservation amounts. Verify that
        // those amounts are still held before isolating local occupancy.
        var held = reservations.Values.Where(row => row.JobId == lease.JobId && row.Epoch == lease.Epoch).ToArray();
        if (held.Length == 0 || held.Any(row => row.Held != row.Reserved || row.Actual is not null))
            return null;
        return lease;
    }

    private decimal QuarantinedOccupancy(CapacityAccount account, IReadOnlyList<LeaseIdentity> leases)
    {
        // Treat the expired local occupancy as isolated for this acquisition only.
        // The original capacity account and reservation rows retain their full amounts.
        return account.Definition.Resource.Kind == ResourceKind.ConcurrentExecutions
            ? leases.Count(lease => reservations.TryGetValue((lease.JobId, lease.Epoch, account.Definition.Id), out var row) &&
                row is { Reserved: 1, Held: 1, Actual: null })
            : 0;
    }
}
