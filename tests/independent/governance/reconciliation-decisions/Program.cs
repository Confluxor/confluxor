using Orchestrix.Core.Observability;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;

var workspace = Guid.NewGuid();
var actor = Guid.NewGuid();
var job = Guid.NewGuid();
var dispatch = Guid.NewGuid();
var current = true;
var reads = 0;
var checks = 0;
var store = new DecisionStore();
await store.TransactAsync(tx => tx.BootstrapWorkspace(workspace, actor));
var service = new WorkspaceReconciliation(store, (_, _) => { reads++; return Task.FromResult<ExecutionRecord?>(null); }, TimeProvider.System);
var cases = await service.ListAsync(workspace, actor, default, 20, () => current, default);
Check(cases is { IsEmpty: true }, "Administrator receives empty case page");
Check(store.Events.Single().Governance is { Actor: var administrator, Workspace: var owner, Outcome: GovernanceOutcome.Allowed }
    && administrator == actor && owner == workspace, "Case disclosure records actor and scope");
Check(await service.ListAsync(Guid.NewGuid(), actor, default, 20, () => current, default) is null, "Cross-workspace cases hidden");
Check(store.Events[^1] is { Workspace: null, Governance.Outcome: GovernanceOutcome.Denied }, "Tenant cannot observe denied foreign targets");
store.Pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
var queued = service.ListAsync(workspace, actor, default, 20, () => current, default);
await store.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
current = false;
store.Pause.SetResult();
Check(await queued is null && store.Events[^1].Governance?.Outcome == GovernanceOutcome.Denied, "Waiting request denies withdrawn authority");
store.Pause = null;
current = true;
store.AfterCommit = () => current = false;
Check(await service.ListAsync(workspace, actor, default, 20, () => current, default) is null, "Withdrawal after decision suppresses response");
store.AfterCommit = null;
current = true;
var result = await service.ResolveAsync(workspace, actor, job, dispatch, 1, () => true, default);
Check(result.Status == SchedulingStatus.NotFound && reads == 0, "Unknown job cannot initiate receipt lookup");
var plain = new WorkspaceReconciliation(new PlainStore(), (_, _) => throw new Exception("unexpected receipt access"), TimeProvider.System);
Check(await plain.ListAsync(workspace, actor, default, 20, () => true, default) is null, "Missing journal prevents case disclosure");
Check((await plain.ResolveAsync(workspace, actor, job, dispatch, 1, () => true, default)).Status == SchedulingStatus.Denied,
    "Missing journal prevents receipt execution");
store.Unavailable = true;
try { await service.ResolveAsync(workspace, actor, job, dispatch, 1, () => true, default); throw new Exception("journal failure was swallowed"); }
catch (IOException) { Check(reads == 0, "Unavailable journal prevents any receipt access"); }
Console.WriteLine($"Passed {checks} reconciliation decision checks.");
void Check(bool value, string label) { if (!value) throw new Exception(label); checks++; }

class PlainStore : IAtomicSchedulingStorage
{
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(snapshot);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> operation, CancellationToken token = default)
    {
        var tx = new SchedulingTransaction(snapshot, DateTimeOffset.UnixEpoch);
        var result = operation(tx);
        snapshot = tx.Snapshot;
        return Task.FromResult(result);
    }
}
sealed class DecisionStore : PlainStore, IReconciliationDecisionStore
{
    public List<OperationalEvent> Events { get; } = [];
    public TaskCompletionSource? Pause { get; set; }
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Action? AfterCommit { get; set; }
    public bool Unavailable { get; set; }
    public async Task<ReconciliationDecisionResult> DecideReconciliationAsync(ReconciliationDecision decision, ExecutionRecord? record,
        Func<bool> current, CancellationToken token)
    {
        if (Unavailable) throw new IOException("synthetic journal outage");
        if (Pause != null) { Entered.TrySetResult(); await Pause.Task.WaitAsync(token); }
        var result = await TransactAsync(tx => decision.Evaluate(tx, current(), record), token);
        Events.Add(decision.Evidence(result, DateTimeOffset.UnixEpoch));
        AfterCommit?.Invoke();
        return result;
    }
}
