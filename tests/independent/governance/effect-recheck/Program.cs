using System.Collections.Immutable;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

var now = DateTimeOffset.UtcNow;
var store = new FixtureStore(now);
var workspace = Guid.NewGuid();
var admin = Guid.NewGuid();
var requester = Guid.NewGuid();
var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
var task = await store.TransactAsync(tx =>
{
    Require(tx.BootstrapWorkspace(workspace, admin) == SchedulingStatus.Applied, "workspace");
    Require(tx.ChangeMembership(workspace, admin, requester, 0, MembershipChange.Invite) == SchedulingStatus.Applied, "invite");
    Require(tx.ChangeMembership(workspace, requester, requester, 1, MembershipChange.Accept) == SchedulingStatus.Applied, "accept");
    tx.ConfigureWorkSources([new(source, "fixture", TimeSpan.FromHours(1), [requester])]);
    Require(tx.ApplyWorkSourcePage(source, admin, 0, new([
        new("1", "BUG-1", "https://fixture.invalid/1", now, now, "v1", "Synthetic task", null, "open", ["owner"])
    ]), now, null) == SchedulingStatus.Applied, "source import");
    Require(tx.SetSourceMapping(source, admin, "owner", requester, tx.ReadWorkSource(source, admin)!.Version)
        == SchedulingStatus.Applied, "verified ownership");
    return tx.ReadBacklog(workspace, requester, Guid.Empty, 10)!.Value.Single();
});
var authority = await store.TransactAsync(tx => tx.ResolveBacklogAuthority(workspace, task.Id, requester))
    ?? throw new InvalidOperationException("Unbound task.");
var run = Guid.NewGuid();
var inputs = new ScheduledStepInputs(new(1, "v1", "analyze", WorkflowMode.Analyze,
    Enum.GetValues<WorkflowBoundary>().ToImmutableArray(), [
        new("ready", "Ready?", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "fixture")], ["yes"])
    ]), authority, "fixture", [
        new(authority.Scope, "ready", "yes", new(ContextOrigin.Repository, "fixture", now, "v1"))
    ])
{
    UsageQuote = new("fixture-v1", now, now.AddHours(1), 0, true),
    EngineeringPolicyDigest = new string('a', 64)
};
var scheduler = new DurableScheduling(store);
var registered = await scheduler.EnqueueWorkspaceAsync(new(run, "fixture", task.Id.ToString("D"),
    workspace.ToString("D"), "fixture", task.Revision, ExecutionFunding.Local, [], now), inputs);
Require(registered.Status == SchedulingStatus.Applied, $"admission: {registered.Status}/{registered.Reason}");

await using var registry = new ProviderRegistry();
var workflow = new EngineeringWorkflowService(store, null!, registry, null!, null!, TimeProvider.System);
var before = store.Snapshot;
bool current = true;
store.BeforeTransaction = () => current = false;
Require((await workflow.CancelAsync(workspace, task.Id, requester, run, () => current, default)).Status
    == SchedulingStatus.NotFound && store.Snapshot.Jobs.SequenceEqual(before.Jobs),
    "identity withdrawn before the cancellation transaction");
store.BeforeTransaction = null;
current = true;
Require((await workflow.CancelAsync(workspace, task.Id, requester, run, () => current, default)).Status
    == SchedulingStatus.Applied && store.Snapshot.Jobs.Single().State == ScheduledState.Cancelled,
    "the exact current requester can cancel");

var reporting = new OutcomeReportingService(store, store, null!, new(1, [
    new(workspace, "notice-v1", "team-v1", 90, new(), [new(requester, true)], [new(requester, Redact: true)])
]));
var operation = Guid.NewGuid();
store.BeforeReportingWrite = () => current = false;
Require((await reporting.RedactAsync(workspace, requester, task.Id, operation, default, () => current)).Status
    == "Denied" && store.Reports.IsEmpty, "identity withdrawn before the reporting append");
current = true;
store.BeforeReportingWrite = null;
Require((await reporting.RedactAsync(workspace, requester, task.Id, operation, default, () => current)).Status
    == "Applied" && store.Reports is [{ EventId: var recorded }] && recorded == operation,
    "the current reporting grantee appends the exact operation");
Console.WriteLine("V06 effect-time identity: 4 passed, 0 failed, 0 skipped.");

static void Require(bool invariant, string description)
{
    if (!invariant) throw new InvalidOperationException(description);
}

sealed class FixtureStore(DateTimeOffset now) : IAtomicSchedulingStorage, IReportingEvidenceStore
{
    internal SchedulingSnapshot Snapshot { get; private set; } = SchedulingSnapshot.Empty;
    internal ImmutableArray<ReportingEntry> Reports { get; private set; } = [];
    internal Action? BeforeTransaction { get; set; }
    internal Action? BeforeReportingWrite { get; set; }

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default)
    {
        BeforeTransaction?.Invoke();
        var transaction = new SchedulingTransaction(Snapshot, now);
        var result = transition(transaction);
        Snapshot = transaction.Snapshot;
        return Task.FromResult(result);
    }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Snapshot);

    public Task<ImmutableArray<ReportingEntry>> ReadReportingAsync(Guid workspace, CancellationToken token) =>
        Task.FromResult(Reports.Where(e => e.Workspace == workspace).ToImmutableArray());

    public Task<ReportingWriteStatus> AppendReportingAsync(ReportingEntry entry, long expectedRevision,
        Func<SchedulingTransaction, bool> authorize, CancellationToken token)
    {
        BeforeReportingWrite?.Invoke();
        if (!authorize(new SchedulingTransaction(Snapshot, now)))
            return Task.FromResult(ReportingWriteStatus.Denied);
        Reports = Reports.Add(entry);
        return Task.FromResult(ReportingWriteStatus.Applied);
    }

    public Task<int> PruneReportingAsync(Guid workspace, DateTimeOffset beforeUtc, CancellationToken token) => Task.FromResult(0);
}
