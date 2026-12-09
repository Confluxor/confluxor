using System.Collections.Immutable;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Core.Scheduling;

public readonly record struct ReservationTotals(decimal Held, decimal Actual);

/// <summary>Closed set of transitions with known storage dependencies. Arbitrary callbacks use the complete ledger.</summary>
public abstract record SchedulingMutation
{
    private SchedulingMutation() { }

    // Only the scheduling facade can construct a registration. Storage sees the declared read scope,
    // while the Core transition owns every membership, workflow, fallback and replay decision.
    public sealed record RegistrationScope(ScheduledWork Work, Guid? Workspace, Guid? EngineeringTask,
        Guid? FallbackFrom, Guid? AllowanceMember, bool MayWakeCapacityWaiters);

    public RegistrationScope? Registration => this switch
    {
        RegisterPlain p => new(p.Work, null, null, null, null, false),
        RegisterGoverned g => new(g.Work, Guid.TryParse(g.Inputs.Authority.Scope.Workspace, out var workspace)
            ? workspace : null, null, null, null, true),
        RegisterEngineering e => new(e.Work, e.Workspace, e.Task, e.FallbackFrom, e.Requester, true),
        _ => null
    };

    internal sealed record RegisterPlain(ScheduledWork Work) : SchedulingMutation;
    internal sealed record RegisterGoverned(ScheduledWork Work, ScheduledStepInputs Inputs, bool RequireWorkspace) : SchedulingMutation;
    internal sealed record RegisterEngineering(ScheduledWork Work, Guid Workspace, Guid Task, Guid Requester,
        StepInputDefinition Definition, ImmutableArray<StepInputEvidence> Evidence, MemberUsageQuote Quote,
        string PolicyDigest, EngineeringOperationalControls? Controls, EngineeringStageGraph? StageGraph,
        EngineeringConcurrency? Capacity, Guid? FallbackFrom, RoutingDecision? RoutingEvidence,
        Func<bool>? HasCurrentIdentity) : SchedulingMutation
    {
        internal SchedulingResult Register(SchedulingTransaction tx)
        {
            if (Capacity is { Valid: false }) return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.InvalidInput);
            if (Controls is not null && (!Controls.AdmissionEnabled || !Controls.MayDispatch(Work.ProviderId)))
                return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDeferred);
            if (HasCurrentIdentity?.Invoke() == false)
                return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
            var authority = tx.ResolveBacklogAuthority(Workspace, Task, Requester);
            if (authority is null || tx.GetMemberCredit(Workspace, Requester) is null)
                return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.MissingCapacity);
            // A caller can only target the current imported task revision. Owner answers enter
            // exclusively through the scheduler's question operation.
            var inputs = new ScheduledStepInputs(Definition, authority, Work.Id.ToString("N"),
                Evidence.IsDefault ? [] : Evidence.Where(fact => fact.Provenance.Origin !=
                    Context.ContextOrigin.OwnerDecision).ToImmutableArray())
            {
                UsageQuote = Quote, EngineeringPolicyDigest = PolicyDigest, StageGraph = StageGraph,
                Capacity = Capacity, FallbackFrom = FallbackFrom, RoutingEvidence = RoutingEvidence
            };
            if (FallbackFrom is { } predecessor && !tx.MayScheduleFallback(predecessor, Work, inputs))
                return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
            if (tx.CheckGeneratedStageAdmission(Work, inputs) is { } denied) return denied;
            if (!tx.MatchesEngineeringCheckpoint(Work.Id, inputs))
                return new SchedulingResult(SchedulingStatus.Conflict, SchedulingReason.PolicyDenied);
            return DurableScheduling.Enqueue(tx, Work, inputs, true);
        }
    }

    public sealed record ApproveDraft(DraftReviewManifest Manifest, string Digest, Func<bool> HasCurrentIdentity, Guid Request = default) : SchedulingMutation;
    public sealed record ClaimDraft(Guid Run, string Digest, Func<bool> HasCurrentIdentity, Guid Request = default) : SchedulingMutation
    {
        public bool Continuable { get; init; }
    }
    public sealed record AdvanceDraft(Guid Run, string Digest, DraftContinuationStage Stage,
        Func<bool> HasCurrentIdentity) : SchedulingMutation;
    public sealed record DraftReceipt(Guid Run, string Digest, PublishedDraft Receipt, Guid Request = default) : SchedulingMutation
    {
        public bool IsReconciliation { get; init; }
    }
    public sealed record Acquire(Guid Job, string Worker, Guid Token, TimeSpan Duration) : SchedulingMutation;
    public sealed record Dispatch(LeaseIdentity Lease, Guid Identity) : SchedulingMutation;
    public sealed record GovernedDispatch(ScheduledJob Job, Guid Identity, ScheduledStepInputs Inputs) : SchedulingMutation
    {
        internal ProviderDispatchBinding? Provider { get; init; }
    }
    public sealed record RecordProviderOutcome : SchedulingMutation
    {
        internal RecordProviderOutcome(AuthoritativeProviderOutcome observation) => Observation = observation;
        public AuthoritativeProviderOutcome Observation { get; }
    }
    public sealed record ResumeGeneratedBuild(ScheduledJob Job) : SchedulingMutation;
    public sealed record Prerequisites(ScheduledJob Job, ScheduledStepInputs Inputs, WorkflowBoundary Boundary) : SchedulingMutation;
    public sealed record Defer(LeaseIdentity Lease, DateTimeOffset? Until) : SchedulingMutation;
    public sealed record Cancel(Guid Job) : SchedulingMutation;
    public sealed record ConfigureWorkspaceFunding(Guid Workspace, Guid Actor, CapacityDefinition Definition) : SchedulingMutation
    {
        internal Func<bool>? HasCurrentIdentity { get; init; }
        public bool IdentityIsCurrent() => HasCurrentIdentity?.Invoke() != false;
    }
    public sealed record CancelEngineering(Guid Workspace, Guid Task, Guid Principal, Guid Run) : SchedulingMutation
    {
        internal Func<bool>? HasCurrentIdentity { get; init; }
    }
    public sealed record Settle(LeaseIdentity Lease, SettlementEvidence Evidence) : SchedulingMutation;
    public sealed record Reconcile(SettlementEvidence Evidence) : SchedulingMutation;

    public SchedulingResult Apply(SchedulingTransaction tx) => this switch
    {
        RegisterPlain p => tx.Enqueue(p.Work),
        RegisterGoverned g => g.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal)
            ? new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied)
            : DurableScheduling.Enqueue(tx, g.Work, g.Inputs, g.RequireWorkspace),
        RegisterEngineering e => e.Register(tx),
        ApproveDraft a => a.HasCurrentIdentity() ? tx.RecordDraftIntent(a.Manifest, a.Digest) : new(SchedulingStatus.Denied),
        ClaimDraft c => new(c.HasCurrentIdentity() && tx.ClaimDraftCreate(c.Digest, c.Continuable) ? SchedulingStatus.Applied : SchedulingStatus.Conflict),
        AdvanceDraft a => new(a.Stage != DraftContinuationStage.DraftIntent || a.HasCurrentIdentity()
            ? tx.AdvanceDraft(a.Run, a.Digest, a.Stage) : SchedulingStatus.Conflict),
        DraftReceipt r => new(tx.RecordDraftReceipt(r.Run, r.Digest, r.Receipt) ? SchedulingStatus.Applied : SchedulingStatus.Conflict),
        Acquire a => tx.Acquire(a.Job, a.Worker, a.Token, a.Duration),
        Dispatch d => tx.Dispatch(d.Lease, d.Identity),
        GovernedDispatch g => tx.DispatchGoverned(g.Job, g.Identity, g.Inputs, g.Provider),
        RecordProviderOutcome p => tx.RecordProviderOutcome(p.Observation),
        ResumeGeneratedBuild r => tx.ResumeEligibleGeneratedBuild(r.Job),
        Prerequisites p => tx.CheckPrerequisites(p.Job.Work.Id, p.Job.Version, p.Inputs, p.Boundary),
        Defer d => tx.Defer(d.Lease, d.Until),
        Cancel c => tx.Cancel(c.Job),
        ConfigureWorkspaceFunding c => c.IdentityIsCurrent() && tx.FindMembership(c.Workspace, c.Actor) is
            { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator } &&
            c.Definition.WorkspaceFundingOwner == c.Workspace
                ? tx.Configure(c.Definition) : new(SchedulingStatus.NotFound),
        CancelEngineering c => c.HasCurrentIdentity?.Invoke() == false ? new(SchedulingStatus.NotFound)
            : tx.CancelEngineering(c.Workspace, c.Task, c.Principal, c.Run),
        Settle s => tx.Settle(s.Lease, s.Evidence),
        Reconcile r => tx.Reconcile(r.Evidence),
        _ => throw new InvalidOperationException("Unsupported scheduling operation.")
    };
}

public interface ISchedulingMutations
{
    Task<SchedulingResult> ApplyAsync(SchedulingMutation mutation, CancellationToken token);
    Task<int> RecoverExpiredAsync(CancellationToken token);
}

public sealed partial class DurableScheduling
{
    public Task<SchedulingResult> ConfigureWorkspaceFundingAsync(Guid workspace, Guid actor, CapacityDefinition definition,
        CancellationToken token) => ApplyAsync(new SchedulingMutation.ConfigureWorkspaceFunding(workspace, actor, definition), token);

    public Task<SchedulingResult> ConfigureWorkspaceFundingAsync(Guid workspace, Guid actor, CapacityDefinition definition,
        Func<bool> hasCurrentIdentity, CancellationToken token) =>
        ApplyAsync(new SchedulingMutation.ConfigureWorkspaceFunding(workspace, actor, definition)
            { HasCurrentIdentity = hasCurrentIdentity }, token);

    internal Task<SchedulingResult> ApplyAsync(SchedulingMutation mutation, CancellationToken token) =>
        storage is ISchedulingMutations operations ? operations.ApplyAsync(mutation, token) :
            storage.TransactAsync(mutation.Apply, token);
}
