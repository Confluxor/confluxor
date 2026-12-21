using Confluxor.Core.Workflows;

namespace Confluxor.Core.Scheduling;

/// <summary>Deployment-pinned identity of the consumed author permit for one accepted personal Build.</summary>
public sealed record AcceptedAuthorRecovery(Guid Job, Guid Dispatch, string PermitSha256)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PreviousQualification { get; init; }

    public bool Valid => Job != Guid.Empty && Dispatch != Guid.Empty && Job != Dispatch &&
        WorkspaceProviderPolicy.ValidRevision(PermitSha256) &&
        (PreviousQualification is null || PreviousQualification is { Length: 64 } &&
            PreviousQualification.All(c => char.IsAsciiDigit(c) || c is >= 'A' and <= 'F'));
}

public sealed partial class SchedulingTransaction
{
    internal SchedulingResult RecoverAcceptedAuthor(ScheduledWork work, ScheduledStepInputs proposed,
        EngineeringIntentExecution binding)
    {
        var denied = new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        if (binding.AuthorRecovery is not { Valid: true } recovery ||
            binding.Intent is not { Imported: true, Mode: WorkflowMode.Build, Policy.SourceKind: "remote-git" } ||
            binding.Intent.Run != work.Id || !jobs.TryGetValue(work.Id, out var parent) ||
            (work with { EligibleAt = parent.Work.EligibleAt, Resources = parent.Work.Resources }) != parent.Work ||
            !work.Resources.SequenceEqual(parent.Work.Resources) ||
            clarifications.LastOrDefault(e => e.JobId == parent.Work.Id) is not { } checkpoint ||
            checkpoint.Inputs.EngineeringIntent is not { } original ||
            !MatchesScope(work, proposed) || !BindMembership(work, proposed, true, out var bound) ||
            !ProviderPolicyAllows(work, bound) ||
            !bound.Evaluate(WorkflowBoundary.Enqueue, now).Covered)
            return denied;

        if (original == binding && checkpoint.Inputs.EngineeringPolicyDigest == proposed.EngineeringPolicyDigest)
            return new(SchedulingStatus.AlreadyApplied, SchedulingReason.Replay, parent);

        if (original.AuthorRecovery is not null || parent is not { State: ScheduledState.Queued, Governed: true,
                Claims: 0, DispatchId: null, Lease: null, TerminalConfirmed: false } ||
            draftIntents.Values.Any(item => item.Manifest.Run == work.Id) ||
            original.Source != binding.Source || original.Route != binding.Route ||
            original.RouteVersion != (recovery.PreviousQualification ?? binding.RouteVersion) ||
            recovery.PreviousQualification == binding.RouteVersion ||
            original.MaximumAllowanceUsd != 0 || binding.MaximumAllowanceUsd != 0 ||
            !binding.Intent.MatchesAcceptedSource(original.Intent, binding.Source) ||
            !SameDefinition(checkpoint.Inputs.Definition, proposed.Definition) ||
            checkpoint.Inputs.MembershipRevision != bound.MembershipRevision ||
            checkpoint.Inputs.Authority.Scope != proposed.Authority.Scope ||
            checkpoint.Inputs.Authority.Requester != proposed.Authority.Requester ||
            checkpoint.Inputs.Authority.Owner != proposed.Authority.Owner ||
            !checkpoint.Inputs.Authority.Delegates.SequenceEqual(proposed.Authority.Delegates) ||
            checkpoint.Inputs.StageGraph is not { ProviderManagedSubscriptionCompute: true, LocalVerificationWithoutInference: true,
                QualifiedGrantExpiresAt: { } priorExpiry } previous ||
            proposed.StageGraph is not { ProviderManagedSubscriptionCompute: true, LocalVerificationWithoutInference: true,
                QualifiedGrantExpiresAt: { } expires } graph ||
            priorExpiry > now || expires <= now || previous.ParallelAuthors || graph.ParallelAuthors ||
            !RecoveryGrantsMatch(previous, graph, binding.RouteVersion, recovery.PreviousQualification) ||
            jobs.Values.Where(child => DispatchAuthorityEvidence.ReferencedParent(child.Work) == parent.Work.Id)
                .Take(2).Select(child => child.Work.Id).ToArray() is not [var childId] || childId != recovery.Job ||
            UnresolvedAuthorLease(parent, recovery, binding, checkpoint.Id) is not { } originalLease)
            return denied;

        if (CheckImportedOutputCapacity(work, graph, binding.Intent.Workspace, binding.Intent.Principal) is { } unavailable)
            return unavailable;
        var isolated = QuarantinedLeases(work.ProviderId, binding.Intent.Workspace, binding.Intent.Principal)
            .Append(originalLease).ToArray();
        var occupancy = ApplicableAccounts(work, binding.Intent.Workspace).Where(account =>
            Active(account.Definition) && account.Definition.Resource.Kind == ResourceKind.ConcurrentExecutions).ToArray();
        if (!occupancy.Any(a => a.Definition.Scope == CapacityScope.Global) ||
            !occupancy.Any(a => a.Definition.Scope == CapacityScope.Provider) ||
            occupancy.Any(a => a.EffectiveLimit - a.Reserved - a.Consumed + QuarantinedOccupancy(a, isolated) < 1))
            return new(SchedulingStatus.Denied, SchedulingReason.CapacityExhausted);
        var updated = Save(parent with { Version = parent.Version + 1 }, SchedulingStatus.Applied);
        Record(updated.Job!, ClarificationEventKind.Superseded, binding.Intent.Principal, bound, []);
        return updated;
    }

    private LeaseIdentity? UnresolvedAuthorLease(ScheduledJob parent, AcceptedAuthorRecovery recovery,
        EngineeringIntentExecution binding, Guid? originalCheckpoint = null) =>
        UnresolvedAuthorLease(parent, recovery.Job, recovery.Dispatch,
            recovery.PreviousQualification ?? binding.RouteVersion, binding, originalCheckpoint);

    private LeaseIdentity? UnresolvedAuthorLease(ScheduledJob parent, Guid originalJob, Guid originalDispatch,
        string qualification, EngineeringIntentExecution binding, Guid? originalCheckpoint)
    {
        if (!jobs.TryGetValue(originalJob, out var original) ||
            original is not { Governed: true, State: ScheduledState.ReconciliationRequired,
                Reason: SchedulingReason.UncertainDispatch, Claims: 1, TerminalConfirmed: false,
                Lease: { } lease, LeaseExpiresAt: { } leaseExpiry } ||
            original.DispatchId != originalDispatch || original.Work.Funding != ExecutionFunding.Subscription ||
            original.Work.ProviderId != binding.Route.ProviderId || leaseExpiry > now ||
            original.Work.TaskId != parent.Work.TaskId || original.Work.WorkVersion != parent.Work.WorkVersion ||
            !TryGeneratedStage(original.Work.WorkReference, out var parentId, out var checkpoint, out var role) ||
            parentId != parent.Work.Id || role != "author" || originalCheckpoint is { } expected && checkpoint != expected ||
            settlements.Values.Any(s => s.Evidence.JobId == original.Work.Id &&
                (s.Evidence.TerminalConfirmed || s.Evidence.Observations.Any(o => o.Amount.HasValue && (o.Resource != MemberAllowanceUsd || o.Amount != 0)))) ||
            clarifications.LastOrDefault(c => c.JobId == original.Work.Id) is not
                { ProviderDispatch: { PersonalProviderManagedSubscription: true } dispatch, RetainsEngineeringOutput: false } ||
            dispatch.Job != originalJob || dispatch.Dispatch != originalDispatch || dispatch.LeaseEpoch != lease.Epoch ||
            dispatch.Workspace != binding.Intent.Workspace || dispatch.Principal != binding.Intent.Principal ||
            dispatch.Provider != binding.Route.ProviderId || dispatch.Model != binding.Route.Model ||
            dispatch.Qualification != qualification || dispatch.FundingAuthority is not null ||
            ReservationDigest(lease) != dispatch.ReservationDigest)
            return null;
        var held = reservations.Values.Where(row => row.JobId == lease.JobId && row.Epoch == lease.Epoch).ToArray();
        return held.Length > 0 && held.All(row => row.Held == row.Reserved && row.Actual is null) &&
            new[] { CapacityScope.Global, CapacityScope.Provider }.All(scope =>
                held.Any(row => row.Held == 1 && accounts[row.AccountId].Definition is { Resource.Kind: ResourceKind.ConcurrentExecutions } account && account.Scope == scope) &&
                held.Any(row => row.Held > 0 && accounts[row.AccountId].Definition is { Resource.Kind: ResourceKind.OutputTokens } account && account.Scope == scope))
            ? lease : null;
    }

    private static bool RecoveryGrantsMatch(EngineeringStageGraph previous, EngineeringStageGraph current,
        string currentQualification, string? previousQualification)
    {
        // Single-provider graphs bind qualification on the parent route instead
        // of repeating it on every stage. Those grants must match byte for byte.
        if (previousQualification is null || previous.Grants.All(grant => grant.Qualification is null))
            return previous.Grants.SequenceEqual(current.Grants);
        return previous.Grants.All(grant => grant.Qualification == previousQualification) &&
            current.Grants.All(grant => grant.Qualification == currentQualification) &&
            previous.Grants.Select(grant => grant with { Qualification = currentQualification })
                .SequenceEqual(current.Grants);
    }

    private static bool IsAuthorRecoveryCheckpoint(ClarificationEvent entry) =>
        entry.Kind == ClarificationEventKind.Superseded && entry.Inputs.EngineeringIntent?.AuthorRecovery is not null;

    private static bool IsBuildAuthorityCheckpoint(ClarificationEvent entry) =>
        entry.Kind is ClarificationEventKind.Registered or ClarificationEventKind.AuthorityRenewed ||
        IsAuthorRecoveryCheckpoint(entry);
}
