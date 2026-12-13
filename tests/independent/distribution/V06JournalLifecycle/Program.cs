using System.Diagnostics;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Observability;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;

var clock = new FixtureClock(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));
var at = clock.GetUtcNow();
var store = new ProjectingStore(SchedulingSnapshot.Empty, clock);
var original = Guid.NewGuid();
var foreign = Guid.NewGuid();
var workspace = Guid.NewGuid();
var foreignWorkspace = Guid.NewGuid();
var task = Guid.NewGuid();
var dispatch = Guid.NewGuid();
var policy = new string('a', 64);
var tokens = new ResourceKey(ResourceKind.TotalTokens);
var slots = new ResourceKey(ResourceKind.ConcurrentExecutions);
const string provider = "offline-fixture";
var work = new ScheduledWork(Guid.NewGuid(), provider, task.ToString("D"), null, "fixture", "revision",
    ExecutionFunding.Local, [new(tokens, 8)], at);
var scope = new StepInputScope(workspace.ToString("D"), work.TaskId, work.WorkVersion);
var inputs = new ScheduledStepInputs(new(1, "policy", "step", WorkflowMode.Analyze,
    [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch],
    [new("approved", "Approved?", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "fixture")], ["yes"])]),
    new(scope, original, original, []), "checkpoint",
    [new(scope, "approved", "yes", new(ContextOrigin.Repository, "fixture", at, "revision"))])
{
    EngineeringPolicyDigest = policy,
};

Need(Activity.Current is null, "The governance fixture must never start optional tracing.");
using (var trace = EngineTrace.Start(EngineOperation.Admission))
    Need(trace is null, "Optional tracing is unexpectedly subscribed in the test process.");

await store.TransactAsync(tx =>
{
    Need(tx.BootstrapWorkspace(workspace, original) == SchedulingStatus.Applied &&
        tx.BootstrapWorkspace(foreignWorkspace, foreign) == SchedulingStatus.Applied,
        "Could not create the fixture workspace memberships.");
    foreach (var (capacity, route) in new[] { (CapacityScope.Global, (string?)null), (CapacityScope.Provider, provider) })
    foreach (var resource in new[] { slots, tokens })
        Need(tx.Configure(new(Guid.NewGuid(), capacity, route, resource, 10)).Status == SchedulingStatus.Applied,
            "Could not configure exact fixture capacity.");
    return true;
});

var scheduler = new DurableScheduling(store);
Need((await scheduler.EnqueueWorkspaceAsync(work, inputs)).Status == SchedulingStatus.Applied, "Admission failed.");
var leased = (await scheduler.AcquireAsync(work.Id, "fixture", Guid.NewGuid(), TimeSpan.FromMinutes(1))).Job
    ?? throw new InvalidOperationException("No persisted lease.");
Need((await scheduler.DispatchGovernedAsync(leased, dispatch, inputs)).Status == SchedulingStatus.Applied, "Dispatch failed.");
var admitted = store.Events.Single(row => row.Job == work.Id &&
    row.Governance?.Rule == GovernanceRule.EngineeringAdmission);
var handedOff = store.Events.Single(row => row.Job == work.Id && row.Kind == "dispatch-input");
Need(admitted.Governance == new GovernanceAttribution(GovernanceRule.EngineeringAdmission, GovernanceOutcome.Allowed,
            admitted.SourceId!.Value, original, PolicyDigest: policy, After: (int)ClarificationEventKind.Registered) &&
    handedOff.Governance == new GovernanceAttribution(GovernanceRule.DispatchAuthority, GovernanceOutcome.Allowed,
        handedOff.SourceId!.Value, original, PolicyDigest: policy, After: (int)ClarificationEventKind.Dispatched) &&
    ExactScope(admitted) && ExactScope(handedOff) && admitted.Dispatch is null && handedOff.Dispatch == dispatch &&
    handedOff.LeaseEpoch == leased.Lease!.Epoch, "Typed admission and dispatch journal lineage diverged.");
Pass("typed admission and dispatch share exact scoped lineage without tracing");

var cancellation = await scheduler.CancelAsync(work.Id);
Need(cancellation is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.ReconciliationRequired },
    "Cancellation discarded an in-flight dispatch.");
var version = cancellation.Job!.Version;
var uncertain = store.Events.Single(row => row.Job == work.Id &&
    row.Governance?.Outcome == GovernanceOutcome.Unconfirmed);
var beforeRestart = await store.ReadAsync();
Need(ExactScope(uncertain) && uncertain.Dispatch == dispatch &&
    uncertain.State == (int)SecurityDecision.ReconciliationRequired &&
    uncertain.Governance == new GovernanceAttribution(GovernanceRule.DispatchAuthority, GovernanceOutcome.Unconfirmed,
        dispatch, original, PolicyDigest: policy, Before: (int)ScheduledState.Dispatching, After: (int)ScheduledState.ReconciliationRequired) &&
    beforeRestart.Reservations.Where(r => r.Reserved == 8).ToArray() is [{ Held: 8, Actual: null }, { Held: 8, Actual: null }],
    "Uncertain cancellation no longer preserves exact dispatch authority or both token holds.");
Pass("in-flight cancellation journals uncertainty and preserves both token holds");

var restarted = new ProjectingStore(beforeRestart, clock);
var lookup = 0;
var terminal = new ExecutionRecord(dispatch, work.TaskId, work.ProjectId, provider, ExecutionMode.PureInference, at)
    .Start(1, Guid.NewGuid(), at)
    .Finish(2, at, ExecutionCompletion.FromResult(
        new(CoordinatedExecutionOutcome.Succeeded, CoordinationReason.Completed, [], TimeSpan.Zero,
            new() { Attempts = 1, Tokens = new(2, 0, null, 3, null) }) { ProviderStatus = ExecutionStatus.Succeeded }, false));
var service = new WorkspaceReconciliation(restarted, (id, _) =>
{
    Need(id == dispatch, "Read authority crossed the exact dispatch boundary.");
    lookup++;
    return Task.FromResult<ExecutionRecord?>(terminal);
}, clock);

var deniedRequest = Guid.NewGuid();
var denied = await service.ResolveAsync(deniedRequest, foreignWorkspace, foreign, work.Id, dispatch, version, () => true, default);
var masked = restarted.Events.Single(row => row.Governance?.Request == deniedRequest);
Need(denied.Status == SchedulingStatus.NotFound && lookup == 0 && masked is
    { Workspace: null, TaskId: null, Run: null, Job: null, Dispatch: null, TraceId: null, SpanId: null } &&
    masked.Governance is { Rule: GovernanceRule.FinancialAuthority, Outcome: GovernanceOutcome.Denied, Workspace: null } &&
    masked.Governance.Actor == foreign && (await restarted.ReadAsync()).Reservations.SequenceEqual(beforeRestart.Reservations),
    "Foreign-tenant denial leaked custody or triggered receipt lookup.");
Pass("foreign-workspace denial journals the actor and masks all resource identifiers");

var stale = Guid.NewGuid();
var rejected = await service.ResolveAsync(stale, workspace, original, work.Id, dispatch, version + 1, () => true, default);
Need(rejected.Status == SchedulingStatus.Conflict && lookup == 0 &&
    restarted.Events.Where(row => row.Governance?.Request == stale).ToArray() is
        [{ Dispatch: null, Governance.Outcome: GovernanceOutcome.Conflict },
         { Dispatch: null, Governance.Outcome: GovernanceOutcome.Conflict }] &&
    (await restarted.ReadAsync()).Settlements.IsEmpty, "Stale receipt authority read evidence or applied settlement.");
Pass("stale receipt version is journaled and never reads or settles");

var exact = Guid.NewGuid();
var settled = await service.ResolveAsync(exact, workspace, original, work.Id, dispatch, version, () => true, default);
var settlement = restarted.Events.Single(row => row.Kind == "settlement");
var exactDecisions = restarted.Events.Where(row => row.Kind == "security-decision" && row.Governance?.Request == exact).ToArray();
var final = await restarted.ReadAsync();
Need(settled == new ReceiptResolution(SchedulingStatus.Applied, ScheduledState.Completed) && lookup == 1 &&
    ExactScope(settlement) && settlement.SourceId == dispatch && settlement.Dispatch == dispatch &&
    settlement.Governance == new GovernanceAttribution(GovernanceRule.FinancialAuthority, GovernanceOutcome.Resolved, exact,
        original, Before: (int)ScheduledState.ReconciliationRequired, After: (int)ScheduledState.Completed) &&
    exactDecisions.Select(row => row.Governance!.After).SequenceEqual(
        [(int)ReconciliationPhase.ReceiptAdmission, (int)ReconciliationPhase.Settlement, (int)ReconciliationPhase.ResultDisclosure]) &&
    exactDecisions.All(row => row.Workspace == workspace && row.Job == work.Id && row.Dispatch == dispatch &&
        row.Governance!.Actor == original && row.TraceId is null && row.SpanId is null) &&
    final.Reservations.Where(r => r.Reserved == 8).ToArray() is [{ Held: 0, Actual: 5 }, { Held: 0, Actual: 5 }],
    "Receipt admission, exact settlement and disclosure lost correlated attribution or accounting.");
Pass("terminal reconciliation after restart journals exact request and settles observed usage");

var replayRequest = Guid.NewGuid();
var replay = await service.ResolveAsync(replayRequest, workspace, original, work.Id, dispatch, version, () => true, default);
Need(replay == new ReceiptResolution(SchedulingStatus.AlreadyApplied, ScheduledState.Completed) && lookup == 1 &&
    restarted.Events.Count(row => row.Kind == "settlement") == 1 &&
    restarted.Events.Where(row => row.Governance?.Request == replayRequest).ToArray() is
        [{ Governance.Outcome: GovernanceOutcome.Replayed }, { Governance.Outcome: GovernanceOutcome.Replayed }] &&
    (await restarted.ReadAsync()).Reservations.SequenceEqual(final.Reservations),
    "Exact replay lost its own decision identity or repeated accounting.");
Pass("exact replay emits its own decision without another effect, read or settlement");

Console.WriteLine("V06 journal lifecycle: 6 passed, 0 failed, 0 skipped.");

bool ExactScope(OperationalEvent row) => row.Workspace == workspace && row.TaskId == task &&
    row.Run == work.Id && row.Job == work.Id && row.TraceId is null && row.SpanId is null;

static void Pass(string name) => Console.WriteLine("PASS " + name);

static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class FixtureClock(DateTimeOffset time) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => time;
}

// Simulates the storage transaction boundary, while the production scheduler,
// receipt authority and PostgreSQL event projection own all event decisions.
sealed class ProjectingStore(SchedulingSnapshot snapshot, TimeProvider clock) : IAtomicSchedulingStorage, IReconciliationDecisionStore
{
    private SchedulingSnapshot current = snapshot;
    public List<OperationalEvent> Events { get; } = [];

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(current);

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> operation, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var state = SchedulingTransaction.ReadAtCurrentTime(current, clock);
        var result = operation(state);
        var updated = state.Snapshot;
        Events.AddRange(SchedulingEventProjection.Changes(current, updated, clock.GetUtcNow()));
        current = updated;
        return Task.FromResult(result);
    }

    public Task<ReconciliationDecisionResult> DecideReconciliationAsync(ReconciliationDecision decision, ExecutionRecord? receipt,
        Func<bool> authorized, CancellationToken token) => TransactAsync(state =>
    {
        var result = decision.Evaluate(state, authorized(), receipt);
        Events.Add(decision.Evidence(result, clock.GetUtcNow()));
        return result;
    }, token);
}
