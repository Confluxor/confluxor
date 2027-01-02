using System.Collections.Immutable;
using Confluxor.Core.Workflows;

namespace Confluxor.Core.Scheduling;

public readonly record struct ReservationTotals(decimal Held, decimal Actual, decimal AssumedCeiling = 0);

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
        RegisterPersonalQualification q => new(q.Work, q.Qualification.Workspace, null, null, q.Qualification.Owner, true),
        RegisterEngineeringIntent i => i.Engineering.Registration,
        _ => null
    };

    public BuildStageRecovery? StageRecovery => (this as RegisterEngineering)?.BuildRecovery;

    internal sealed record RegisterPlain(ScheduledWork Work) : SchedulingMutation;
    internal sealed record RegisterGoverned(ScheduledWork Work, ScheduledStepInputs Inputs, bool RequireWorkspace) : SchedulingMutation;
    internal sealed record RegisterPersonalQualification(PersonalProviderQualification Qualification, ScheduledWork Work,
        ScheduledStepInputs Inputs, Func<bool> HasCurrentAuthority) : SchedulingMutation;
    internal sealed record RegisterEngineering(ScheduledWork Work, Guid Workspace, Guid Task, Guid Requester,
        StepInputDefinition Definition, ImmutableArray<StepInputEvidence> Evidence, MemberUsageQuote Quote,
        string PolicyDigest, EngineeringOperationalControls? Controls, EngineeringStageGraph? StageGraph,
        EngineeringConcurrency? Capacity, Guid? FallbackFrom, RoutingDecision? RoutingEvidence,
        Func<bool>? HasCurrentIdentity) : SchedulingMutation
    {
        internal BuildStageRecovery? BuildRecovery { get; init; }

        internal SchedulingResult Register(SchedulingTransaction tx, EngineeringIntentExecution? intent = null)
        {
            if (Capacity is { Valid: false } || Work.WorkReference == PersonalProviderQualification.WorkReference)
                return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.InvalidInput);
            if (Controls is not null && (!Controls.AdmissionEnabled ||
                (!(intent is { } pending && Controls.MayAdmitPendingAdoption(pending.Intent, Work.ProviderId)) &&
                    !Controls.MayDispatch(Work.ProviderId))))
                return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDeferred);
            if (HasCurrentIdentity?.Invoke() == false)
                return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
            var binding = intent ?? tx.GeneratedStageIntent(Work.WorkReference);
            var authority = binding?.Intent is { Imported: false } direct && direct.Workspace == Workspace &&
                direct.Task == Task && direct.Principal == Requester
                ? direct.DirectAuthority() : tx.ResolveBacklogAuthority(Workspace, Task, Requester, binding?.Intent);
            if (authority is null || tx.GetMemberCredit(Workspace, Requester) is null)
                return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.MissingCapacity);
            if (binding is { Intent: var exact } &&
                (authority.Scope.Revision != exact.TaskRevision || !authority.MayAnswer(authority.Scope, Requester) ||
                 !Quote.Enforceable || Quote.MaximumUsd > binding.MaximumAllowanceUsd || Quote.ValidFrom > tx.TransactionTime || Quote.ExpiresAt <= tx.TransactionTime))
                return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
            BuildStageAttempt? buildAttempt = null;
            if (binding?.Intent.Policy.BuildPolicy is not null &&
                SchedulingTransaction.TryGeneratedStage(Work.WorkReference, out var run, out _, out var role))
            {
                if (run != binding.Intent.Run ||
                    BuildStageAttempt.First(run, role, Work.WorkReference[(Work.WorkReference.LastIndexOf(':') + 1)..]) is not { } attempt)
                    return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.InvalidInput);
                buildAttempt = BuildRecovery is { } recovery ? attempt with { Number = recovery.Attempt, Recovery = recovery } :
                    tx.RetiredStage(Work.WorkReference) is { } retired
                        ? attempt with { Number = retired.Attempt + 1, Retired = retired } : attempt;
            }
            if (BuildRecovery is not null && buildAttempt is null)
                return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
            // A caller can only target the current imported task revision. Owner answers enter
            // exclusively through the scheduler's question operation.
            var inputs = new ScheduledStepInputs(Definition, authority, Work.Id.ToString("N"),
                Evidence.IsDefault ? [] : Evidence.Where(fact => fact.Provenance.Origin !=
                    Context.ContextOrigin.OwnerDecision).ToImmutableArray())
            {
                UsageQuote = Quote, EngineeringPolicyDigest = PolicyDigest, StageGraph = StageGraph,
                Capacity = Capacity, FallbackFrom = FallbackFrom, RoutingEvidence = RoutingEvidence, EngineeringIntent = intent,
                BuildAttempt = buildAttempt
            };
            if (FallbackFrom is { } predecessor && !tx.MayScheduleFallback(predecessor, Work, inputs))
                return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
            if (tx.CheckGeneratedStageAdmission(Work, inputs) is { } denied) return denied;
            if (intent is { AuthorRecovery: not null })
                return tx.RecoverAcceptedAuthor(Work, inputs, intent);
            if (!tx.MatchesEngineeringCheckpoint(Work.Id, inputs))
                return new SchedulingResult(SchedulingStatus.Conflict, SchedulingReason.PolicyDenied);
            return tx.CheckImportedRunFunding(Work, inputs) ?? DurableScheduling.Enqueue(tx, Work, inputs, true);
        }
    }

    public sealed record RegisterEngineeringIntent : SchedulingMutation
    {
        internal RegisterEngineeringIntent(RegisterEngineering engineering, EngineeringIntentExecution binding,
            Func<EngineeringProfileBinding, EngineeringProfilePolicy?> resolvePolicy)
        {
            Engineering = engineering;
            Binding = binding;
            this.resolvePolicy = resolvePolicy;
        }

        internal RegisterEngineering Engineering { get; }
        public EngineeringIntentExecution Binding { get; }
        public bool RequiresWholeRunCapacity => Binding.Intent.Imported &&
            (Binding.MaximumAllowanceUsd > 0 || Engineering.StageGraph?.HasProviderManagedSubscriptionCompute() == true);
        private readonly Func<EngineeringProfileBinding, EngineeringProfilePolicy?> resolvePolicy;

        public bool AuthorityIsCurrent() => Engineering.HasCurrentIdentity?.Invoke() == true &&
            resolvePolicy(Binding.Intent.Policy.Binding) == Binding.Intent.Policy;

        // Only a dedicated store may run this transition after checking persisted intake and source authority.
        public SchedulingResult ApplyVerified(SchedulingTransaction tx) => AuthorityIsCurrent()
            ? Engineering.Register(tx, Binding) : new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
    }

    public sealed record CompleteIntentBuild(ScheduledJob Job, Guid Checkpoint, string Artifact, Guid Author, Guid Reviewer,
        Guid? Coauthor, bool Passed, EngineeringIntentExecution Binding, Func<bool> HasCurrentIdentity) : SchedulingMutation
    {
        public bool Revised { get; init; }
        public int RevisionRound { get; init; }

        /// <summary>Set when the failed checks return the run to a remaining revision round instead of ending it.</summary>
        public BuildVerificationFailure? RevisionRequest { get; init; }
    }

    public sealed record RejectBuildOutput(ScheduledJob Job, Guid Checkpoint, EngineeringIntentExecution Binding,
        Guid StageJob, Guid StageDispatch, BuildStage Stage, BuildReasonCode Reason, Func<bool> HasCurrentIdentity) : SchedulingMutation;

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
    public sealed record Acquire(Guid Job, string Worker, Guid Token, TimeSpan Duration) : SchedulingMutation
    {
        public EngineeringIntentExecution? EngineeringIntent { get; internal init; }
        internal PersonalProviderQualification? Qualification { get; init; }
        internal Func<bool>? HasCurrentQualificationAuthority { get; init; }
    }
    public sealed record Dispatch(LeaseIdentity Lease, Guid Identity) : SchedulingMutation;
    public sealed record GovernedDispatch(ScheduledJob Job, Guid Identity, ScheduledStepInputs Inputs) : SchedulingMutation
    {
        internal ProviderDispatchBinding? Provider { get; init; }
        internal bool RetainsEngineeringOutput { get; init; }
        [System.Text.Json.Serialization.JsonIgnore]
        public ProviderDispatchBinding? PlannedProviderDispatch => Provider;
    }
    public sealed record RecordProviderOutcome : SchedulingMutation
    {
        internal RecordProviderOutcome(AuthoritativeProviderOutcome observation) => Observation = observation;
        public AuthoritativeProviderOutcome Observation { get; }
    }
    public sealed record RecordHeldComputation : SchedulingMutation
    {
        internal RecordHeldComputation(PendingMeteredComputation computation, Guid eventId) =>
            (Computation, EventId) = (computation, eventId);
        public PendingMeteredComputation Computation { get; }
        public Guid EventId { get; }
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
        RegisterGoverned g => g.Inputs.BuildAttempt is not null ||
            g.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal) ||
            g.Work.WorkReference == PersonalProviderQualification.WorkReference
            ? new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied)
            : DurableScheduling.Enqueue(tx, g.Work, g.Inputs, g.RequireWorkspace),
        RegisterPersonalQualification q => q.Inputs.BuildAttempt is null &&
            q.Qualification.Current(tx.TransactionTime) && q.HasCurrentAuthority() &&
            tx.FindMembership(q.Qualification.Workspace, q.Qualification.Owner) is
                { Role: WorkspaceRole.Administrator, Status: MembershipStatus.Active } &&
            tx.GetMemberCredit(q.Qualification.Workspace, q.Qualification.Owner) is not null
            ? DurableScheduling.Enqueue(tx, q.Work, q.Inputs, requireWorkspace: true)
            : new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied),
        RegisterEngineering e => e.Register(tx),
        CompleteIntentBuild c => c.HasCurrentIdentity()
            ? tx.CompleteGeneratedVerification(c.Job, c.Checkpoint, c.Artifact, c.Author, c.Reviewer, c.Passed,
                revised: c.Revised, coauthor: c.Coauthor, intent: c.Binding, revisionRound: c.RevisionRound,
                revisionRequest: c.RevisionRequest)
            : new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied),
        RejectBuildOutput r => r.HasCurrentIdentity() ? tx.RejectInvalidBuildOutput(r)
            : new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied),
        RegisterEngineeringIntent => new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied),
        ApproveDraft a => a.HasCurrentIdentity() ? tx.RecordDraftIntent(a.Manifest, a.Digest) : new(SchedulingStatus.Denied),
        ClaimDraft c => new(c.HasCurrentIdentity() && tx.ClaimDraftCreate(c.Digest, c.Continuable) ? SchedulingStatus.Applied : SchedulingStatus.Conflict),
        AdvanceDraft a => new(a.Stage != DraftContinuationStage.DraftIntent || a.HasCurrentIdentity()
            ? tx.AdvanceDraft(a.Run, a.Digest, a.Stage) : SchedulingStatus.Conflict),
        DraftReceipt r => new(tx.RecordDraftReceipt(r.Run, r.Digest, r.Receipt) ? SchedulingStatus.Applied : SchedulingStatus.Conflict),
        Acquire a => tx.Acquire(a.Job, a.Worker, a.Token, a.Duration, a.EngineeringIntent,
            a.Qualification, a.HasCurrentQualificationAuthority),
        Dispatch d => tx.Dispatch(d.Lease, d.Identity),
        GovernedDispatch g => tx.DispatchGoverned(g.Job, g.Identity, g.Inputs, g.Provider, retainsEngineeringOutput: g.RetainsEngineeringOutput),
        RecordProviderOutcome p => tx.RecordProviderOutcome(p.Observation),
        RecordHeldComputation p => tx.RecordHeldComputation(p.Computation, p.EventId),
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

/// <summary>Durable verification after the remote author has settled.</summary>
public interface IRemoteBuildVerification
{
    Task<bool> RemoteBuildVerificationAvailableAsync(CancellationToken token);

    Task<SchedulingStatus> ClaimRemoteBuildVerificationAsync(EngineeringIntentExecution binding, Guid checkpoint,
        Guid dispatch, CancellationToken token);

    Task<bool> CompleteRemoteBuildVerificationAsync(EngineeringIntentExecution binding, Guid checkpoint,
        Guid dispatch, string? candidateReference, CancellationToken token);

    Task<string?> ReadRemoteBuildVerificationAsync(Guid run, Guid dispatch, CancellationToken token);
}

/// <summary>
/// Durable continuation of a Build without stages. Its author has settled before its checks, so it has no queued job left
/// and a worker finds its outstanding checks only through this record, also after a restart.
/// </summary>
public interface IBuildVerificationQueue
{
    /// <summary>
    /// Records that the checks of a local Build are outstanding, and after which time a worker may continue them. Without a
    /// time only an explicit request does. False when the checks were cancelled or the Build's authority is not current.
    /// </summary>
    Task<bool> QueueLocalBuildVerificationAsync(EngineeringIntentExecution binding, Guid dispatch, TimeSpan? retryAfter,
        CancellationToken token);

    /// <summary>Records the outcome of a local Build's checks. No worker continues them afterwards.</summary>
    Task CompleteLocalBuildVerificationAsync(EngineeringIntentExecution binding, Guid dispatch, string? candidateReference,
        CancellationToken token);

    /// <summary>
    /// Cancels the outstanding checks of a local or remote Build. The caller must keep every worker from running them
    /// meanwhile. Conflict when no checks are outstanding.
    /// </summary>
    Task<SchedulingStatus> CancelBuildVerificationAsync(EngineeringIntentExecution binding, Guid dispatch,
        CancellationToken token);
}

public interface IEngineeringIntentScheduling
{
    Task<SchedulingResult> RegisterEngineeringIntentAsync(SchedulingMutation.RegisterEngineeringIntent mutation,
        CancellationToken token);

    Task<bool> IsEngineeringRunSupersededAsync(Guid run, CancellationToken token) => Task.FromResult(false);

    Task<bool> IsUnclassifiedLegacyBuildAsync(EngineeringRunIntent intent, CancellationToken token) =>
        Task.FromResult(false);

    Task<BuildReasonCode?> ReadImportedBuildSourceRefusalAsync(EngineeringRunIntent intent, CancellationToken token) =>
        Task.FromResult<BuildReasonCode?>(null);

    Task<SchedulingResult?> ReadEngineeringAdmissionAsync(EngineeringRunIntent intent, CancellationToken token) =>
        Task.FromResult<SchedulingResult?>(null);

    Task RecordEngineeringTaskConflictAsync(EngineeringRunIntent intent, CancellationToken token) => Task.CompletedTask;

    Task<bool> IsEngineeringIntentCurrentAsync(EngineeringRunIntent intent, EngineeringSourceBaseline source,
        CancellationToken token);

    Task<bool> IsAdmittedBuildCurrentAsync(EngineeringRunIntent intent, EngineeringSourceBaseline source,
        CancellationToken token) => IsEngineeringIntentCurrentAsync(intent, source, token);
}

public sealed partial class DurableScheduling
{
    public Task<SchedulingResult> ConfigureWorkspaceFundingAsync(Guid workspace, Guid actor, CapacityDefinition definition,
        CancellationToken token) => ApplyAsync(new SchedulingMutation.ConfigureWorkspaceFunding(workspace, actor, definition), token);

    public Task<SchedulingResult> ConfigureWorkspaceFundingAsync(Guid workspace, Guid actor, CapacityDefinition definition,
        Func<bool> hasCurrentIdentity, CancellationToken token) =>
        ApplyAsync(new SchedulingMutation.ConfigureWorkspaceFunding(workspace, actor, definition)
            { HasCurrentIdentity = hasCurrentIdentity }, token);

    internal Task<SchedulingResult> EnqueueEngineeringIntentAsync(SchedulingMutation.RegisterEngineeringIntent mutation,
        CancellationToken token) => storage is IEngineeringIntentScheduling intents
            ? intents.RegisterEngineeringIntentAsync(mutation, token)
            : Task.FromResult(new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDenied));

    internal Task<SchedulingResult> ApplyAsync(SchedulingMutation mutation, CancellationToken token) =>
        storage is ISchedulingMutations operations ? operations.ApplyAsync(mutation, token) :
            storage.TransactAsync(mutation.Apply, token);
}
