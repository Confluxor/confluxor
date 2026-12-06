using Orchestrix.Core.Observability;
using System.Collections.Immutable;

namespace Orchestrix.Core.Scheduling;

public enum ResourceKind
{
    MonetarySpend, PrepaidDebit, UsageCredits, SubscriptionPercent,
    InputTokens, OutputTokens, TotalTokens, DurationTicks, Attempts,
    ConcurrentExecutions, LocalComputeSlots, MemberAllowanceUsd
}

public enum CapacityScope { Global, Provider, Project, Task, Daily, Monthly }
public enum ScheduledState { Queued, Deferred, Leased, Dispatching, ReconciliationRequired, Completed, Cancelled, Rejected, AwaitingClarification }
public enum SchedulingStatus { Applied, AlreadyApplied, Conflict, NotFound, Denied, Deferred, NoEligibleWork }
public enum SchedulingReason
{
    None, InvalidInput, MissingCapacity, MissingEstimate, CapacityExhausted, NotEligible,
    LeaseExpired, StaleLease, AttemptLimit, UnknownConsumption, UncertainDispatch,
    ResourceOverrun, PolicyDenied, PolicyDeferred, WorkUnavailable, Replay, Cancelled
}

/// <summary>Currency, usage credits and provider quota windows are distinct resource identities.</summary>
public sealed record ResourceKey(ResourceKind Kind, string? Currency = null, string? QuotaWindow = null);
public sealed record ResourceQuantity(ResourceKey Resource, decimal Amount);
public sealed record ResourceObservation(ResourceKey Resource, decimal? Amount);

/// <summary>Immutable operator capacity. An additional matching limit can only constrain admission.</summary>
public sealed record CapacityDefinition(Guid Id, CapacityScope Scope, string? ScopeId,
    ResourceKey Resource, decimal Limit, decimal InitialConsumed = 0,
    DateTimeOffset? StartsAt = null, DateTimeOffset? EndsAt = null, string? TaskProjectId = null)
{
    // '@' is outside the existing ScheduledWork.ProjectId alphabet. Only a registered team
    // checkpoint can select a workspace allowance; legacy project identifiers keep their meaning.
    private const string WorkspacePrefix = "@workspace:";

    [System.Text.Json.Serialization.JsonIgnore]
    public Guid? WorkspaceFundingOwner => Scope == CapacityScope.Project &&
        ScopeId?.StartsWith(WorkspacePrefix, StringComparison.Ordinal) == true &&
        Guid.TryParseExact(ScopeId[WorkspacePrefix.Length..], "N", out var owner) && owner != Guid.Empty &&
        ScopeId == WorkspacePrefix + owner.ToString("N") ? owner : null;

    public static CapacityDefinition WorkspaceFunding(Guid id, Guid workspace, ResourceKey resource, decimal limit,
        decimal initialConsumed = 0) => new(id, CapacityScope.Project, WorkspacePrefix + workspace.ToString("N"),
            resource, limit, initialConsumed);
}
public sealed record CapacityAccount(CapacityDefinition Definition, decimal Consumed, decimal Reserved);

/// <summary>
/// A durable work reference, never a prompt, credential, access grant or provider payload.
/// Trusted composition must resolve this exact version and re-evaluate its authority before dispatch.
/// </summary>
public sealed record ScheduledWork(Guid Id, string ProviderId, string TaskId, string? ProjectId,
    string WorkReference, string WorkVersion, ExecutionFunding Funding,
    ImmutableArray<ResourceQuantity> Resources, DateTimeOffset EligibleAt, int Priority = 0, int MaximumClaims = 3);

public sealed record LeaseIdentity(Guid JobId, string WorkerId, Guid Token, long Epoch);
public sealed record ScheduledJob(ScheduledWork Work, ScheduledState State, DateTimeOffset EnqueuedAt,
    DateTimeOffset? EligibleAt, int Claims, long Version, LeaseIdentity? Lease = null,
    DateTimeOffset? LeaseExpiresAt = null, Guid? DispatchId = null, bool TerminalConfirmed = false,
    SchedulingReason Reason = SchedulingReason.None, bool Governed = false);
public sealed record ResourceReservation(Guid JobId, long Epoch, Guid AccountId, decimal Reserved,
    decimal Held, decimal? Actual);

/// <summary>Versioned, append-only numerical evidence. Unknown amounts retain their reservations.</summary>
public sealed record SettlementEvidence(Guid Id, Guid JobId, bool TerminalConfirmed,
    ImmutableArray<ResourceObservation> Observations, string EvidenceReference, int FormatVersion = 1);
public sealed record RecordedSettlement(SettlementEvidence Evidence, DateTimeOffset RecordedAt);

public sealed record SchedulingSnapshot(ImmutableArray<CapacityAccount> Accounts,
    ImmutableArray<ScheduledJob> Jobs, ImmutableArray<ResourceReservation> Reservations,
    ImmutableArray<RecordedSettlement> Settlements)
{
    public ImmutableArray<ClarificationEvent> Clarifications { get; init; } = [];

    public ImmutableArray<MembershipEvent> MembershipEvents { get; init; } = [];

    public ImmutableArray<WorkSourceState> WorkSources { get; init; } = [];

    public ImmutableArray<Workflows.DraftPublicationEvent> DraftEvents { get; init; } = [];
    public ImmutableArray<Workflows.DraftPublicationIntent> DraftIntents { get; init; } = [];

    public ImmutableArray<MemberCreditEvent> MemberCreditEvents { get; init; } = [];

    public static SchedulingSnapshot Empty { get; } = new([], [], [], []);
}

public sealed record SchedulingResult(SchedulingStatus Status, SchedulingReason Reason = SchedulingReason.None,
    ScheduledJob? Job = null);

/// <summary>
/// Serializes a pure state transition and commits all resulting reservations, queue and settlement
/// changes atomically. A failed acknowledgement may follow a successful commit: inspect by identity,
/// and never infer authority to dispatch from a replay. Provider calls must remain outside this callback.
/// </summary>
public interface IAtomicSchedulingStorage
{
    Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default);
    Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default);
}

/// <summary>Durable admission and recovery facade; the storage adapter supplies the transaction clock.</summary>
public sealed partial class DurableScheduling(IAtomicSchedulingStorage storage)
{
    private readonly IAtomicSchedulingStorage storage = storage ?? throw new ArgumentNullException(nameof(storage));

    public Task<SchedulingResult> EnqueueGovernedAsync(ScheduledWork work, ScheduledStepInputs inputs,
        CancellationToken token = default) => EnqueueAsync(work, inputs, false, token);

    /// <summary>Team admission requires a provisioned workspace and an active requesting member.</summary>
    public Task<SchedulingResult> EnqueueWorkspaceAsync(ScheduledWork work, ScheduledStepInputs inputs,
        CancellationToken token = default) => EnqueueAsync(work, inputs, true, token);

    private Task<SchedulingResult> EnqueueAsync(ScheduledWork work, ScheduledStepInputs inputs,
        bool requireWorkspace, CancellationToken token) => storage.TransactAsync(
            tx => work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal)
                ? new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied) : Enqueue(tx, work, inputs, requireWorkspace), token);

    internal Task<SchedulingResult> EnqueueEngineeringAsync(ScheduledWork work, Guid workspace, Guid task,
        Guid requester, Workflows.StepInputDefinition definition,
        ImmutableArray<Workflows.StepInputEvidence> evidence, MemberUsageQuote quote, string policyDigest, CancellationToken token,
        Workflows.EngineeringOperationalControls? controls = null, Workflows.EngineeringStageGraph? stageGraph = null, EngineeringConcurrency? capacity = null, Guid? fallbackFrom = null, RoutingDecision? routingEvidence = null) =>
        storage.TransactAsync(tx =>
        {
            if (capacity is { Valid: false }) return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.InvalidInput);
            if (controls is not null && (!controls.AdmissionEnabled || !controls.MayDispatch(work.ProviderId)))
                return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDeferred);
            var authority = tx.ResolveBacklogAuthority(workspace, task, requester);
            if (authority is null || tx.GetMemberCredit(workspace, requester) is null)
                return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.MissingCapacity);
            // A caller can only target the current imported task revision. Owner answers enter
            // exclusively through the scheduler's question operation.
            var inputs = new ScheduledStepInputs(definition, authority, work.Id.ToString("N"),
                evidence.IsDefault ? [] : evidence.Where(fact => fact.Provenance.Origin !=
                    Context.ContextOrigin.OwnerDecision).ToImmutableArray()) { UsageQuote = quote, EngineeringPolicyDigest = policyDigest, StageGraph = stageGraph, Capacity = capacity, FallbackFrom = fallbackFrom, RoutingEvidence = routingEvidence };
            if (fallbackFrom is { } predecessor && !tx.MayScheduleFallback(predecessor, work, inputs))
                return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
            if (tx.CheckGeneratedStageAdmission(work, inputs) is { } denied) return denied;
            if (!tx.MatchesEngineeringCheckpoint(work.Id, inputs))
                return new SchedulingResult(SchedulingStatus.Conflict, SchedulingReason.PolicyDenied);
            return Enqueue(tx, work, inputs, true);
        }, token);

    private static SchedulingResult Enqueue(SchedulingTransaction tx, ScheduledWork work,
        ScheduledStepInputs inputs, bool requireWorkspace)
    {
        if (inputs.Capacity is { Valid: false } || !SchedulingTransaction.MatchesScope(work, inputs) ||
            !tx.BindMembership(inputs, requireWorkspace, out var bound))
            return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        if (!tx.MayReplayGovernedWork(work.Id, bound))
            return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        if (bound.UsageQuote is { } quote)
        {
            if (string.IsNullOrWhiteSpace(quote.PriceVersion) || quote.PriceVersion.Length > 120 ||
                !quote.PriceVersion.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') ||
                !SchedulingTransaction.IsAllowanceUsd(quote.MaximumUsd) ||
                quote.ValidFrom >= quote.ExpiresAt)
                return new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.InvalidInput);
        }
        var result = tx.EnqueueGoverned(work);
        if (result.Status != SchedulingStatus.Applied) return result;
        tx.RegisterPrerequisites(result.Job!, bound);
        return tx.CheckPrerequisites(work.Id, result.Job!.Version, inputs, Workflows.WorkflowBoundary.Enqueue);
    }

    internal Task<bool> MayRunBuildChecksAsync(ScheduledJob job, CancellationToken token) =>
        storage.TransactAsync(tx => tx.MayRunBuildChecks(job), token);

    internal Task<SchedulingResult> AcceptBuildCandidateAsync(ScheduledJob job, string reference, CancellationToken token) =>
        storage.TransactAsync(tx => tx.AcceptBuildCandidate(job, reference), token);

    public Task<SchedulingResult> CheckPrerequisitesAsync(ScheduledJob job, ScheduledStepInputs inputs,
        Workflows.WorkflowBoundary boundary, CancellationToken token = default) =>
        ApplyAsync(new SchedulingMutation.Prerequisites(job, inputs, boundary), token);

    public Task<SchedulingResult> ConfigureAsync(CapacityDefinition capacity, CancellationToken token = default) =>
        storage.TransactAsync(tx => tx.Configure(capacity), token);
    public Task<SchedulingResult> EnqueueAsync(ScheduledWork work, CancellationToken token = default) =>
        storage.TransactAsync(tx => tx.Enqueue(work), token);
    public async Task<SchedulingResult> AcquireAsync(Guid jobId, string worker, Guid leaseToken, TimeSpan leaseDuration,
        CancellationToken token = default)
    {
        using var span = EngineTrace.Start(EngineOperation.WorkerAcquisition, jobId);
        return await ApplyAsync(new SchedulingMutation.Acquire(jobId, worker, leaseToken, leaseDuration), token).ConfigureAwait(false);
    }
    public Task<SchedulingResult> RenewAsync(LeaseIdentity lease, TimeSpan duration, CancellationToken token = default) =>
        storage is IJobSchedulingTransitions jobs ? jobs.RenewAsync(lease, duration, token) :
            storage.TransactAsync(tx => tx.Renew(lease, duration), token);
    public Task<SchedulingResult> DispatchAsync(LeaseIdentity lease, Guid dispatchId, CancellationToken token = default) =>
        ApplyAsync(new SchedulingMutation.Dispatch(lease, dispatchId), token);
    public Task<SchedulingResult> DispatchGovernedAsync(ScheduledJob job, Guid dispatchId, ScheduledStepInputs inputs,
        CancellationToken token = default) => ApplyAsync(new SchedulingMutation.GovernedDispatch(job, dispatchId, inputs), token);
    public Task<SchedulingResult> DeferAsync(LeaseIdentity lease, DateTimeOffset? until, CancellationToken token = default) =>
        ApplyAsync(new SchedulingMutation.Defer(lease, until), token);
    public Task<SchedulingResult> WakeAsync(Guid jobId, DateTimeOffset eligibleAt, CancellationToken token = default) =>
        storage is IJobSchedulingTransitions jobs ? jobs.WakeAsync(jobId, eligibleAt, token) :
            storage.TransactAsync(tx => tx.Wake(jobId, eligibleAt), token);
    public async Task<ImmutableArray<ScheduledJob>> EligibleAsync(int limit = 100, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 200);
        if (!await MayHaveWorkAsync(SchedulingProbe.Eligible, token)) return [];
        return (await ReadEligibleCandidatesAsync(false, limit, token)).Select(c => c.Job).ToImmutableArray();
    }
    public Task<SchedulingResult> CancelAsync(Guid jobId, CancellationToken token = default) =>
        ApplyAsync(new SchedulingMutation.Cancel(jobId), token);
    public async Task<SchedulingResult> SettleAsync(LeaseIdentity lease, SettlementEvidence evidence,
        CancellationToken token = default)
    {
        using var span = EngineTrace.Start(EngineOperation.Settlement, lease.JobId);
        return await ApplyAsync(new SchedulingMutation.Settle(lease, evidence), token).ConfigureAwait(false);
    }
    /// <summary>Trusted reconciliation requires attributable evidence; it never redispatches a job.</summary>
    public async Task<SchedulingResult> ReconcileAsync(SettlementEvidence evidence, CancellationToken token = default)
    {
        using var span = EngineTrace.Start(EngineOperation.Reconciliation, evidence.JobId);
        return await ApplyAsync(new SchedulingMutation.Reconcile(evidence), token).ConfigureAwait(false);
    }
    public async Task<int> RecoverAsync(CancellationToken token = default)
    {
        using var span = EngineTrace.Start(EngineOperation.Recovery);
        if (!await MayHaveWorkAsync(SchedulingProbe.Expired, token)) return 0;
        if (storage is ISchedulingMutations operations) return await operations.RecoverExpiredAsync(token);
        return await storage.TransactAsync(tx => tx.Recover(), token).ConfigureAwait(false);
    }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => storage.ReadAsync(token);
}
