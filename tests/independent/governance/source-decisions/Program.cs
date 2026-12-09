using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.WorkSources;

var database = new AuthorityStore();
var actor = Guid.NewGuid();
var workspace = Guid.NewGuid();
var key = new WorkSourceKey(workspace, Guid.NewGuid(), "private/synthetic");
var source = new GatedSource();
var reader = new WorkSourceBacklog(database, [new(new(key, "private-policy", TimeSpan.FromMinutes(5), [actor]), source)], TimeProvider.System);
await database.TransactAsync(tx => tx.BootstrapWorkspace(workspace, actor));
await reader.InitializeAsync(default);
var checks = 0;
var grant = true;
var pending = reader.SyncAsync(key, actor, () => true, default, mayStart: () => grant);
await source.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
Check(database.Events is [{ Governance.Outcome: GovernanceOutcome.Allowed }], "Durable intent precedes source dispatch");
grant = false;
source.Resume.SetResult();
Check((await pending).Status == SchedulingStatus.Denied && database.Checkpoint.Version == 0,
    "Withdrawal between adapter entry and return prevents page commit");
Check(database.Events[1].Governance?.Request == database.Events[0].Governance?.Request &&
    database.Events[1].Governance?.Outcome == GovernanceOutcome.Denied, "Denial correlates with intent");
grant = true;
source.Fail = true;
try { await reader.SyncAsync(key, actor, () => true, default); throw new Exception("Failed observation reported success"); }
catch (HttpRequestException) { }
Check(database.Events[^1].Governance?.Outcome == GovernanceOutcome.Unconfirmed && database.Checkpoint.Version == 0,
    "Transport exception retains uncertainty without advancing version");
source.Fail = false;
Check((await reader.SyncAsync(key, actor, () => true, default)).Status == SchedulingStatus.Applied && database.Checkpoint.Version == 1,
    "Import advances exactly one checkpoint");
Check(database.Events[^1].Governance is { Outcome: GovernanceOutcome.Resolved, ArtifactDigest.Length: 64, PolicyDigest.Length: 64 },
    "Committed receipt contains resource and policy seals");
database.Unavailable = true;
var before = source.Invocations;
try { await reader.SyncAsync(key, actor, () => true, default); throw new Exception("Unavailable journal reported success"); }
catch (IOException) { }
Check(source.Invocations == before && database.Checkpoint.Version == 1, "Missing intent acknowledgement prevents source use");
Console.WriteLine($"Passed {checks} delegated source checks.");
void Check(bool result, string message) { if (!result) throw new InvalidOperationException(message); checks++; }

sealed class GatedSource : IWorkIssueSource
{
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool Fail { get; set; }
    public int Invocations { get; private set; }
    public async Task<WorkSourcePage> ReadPageAsync(string? cursor, DateTimeOffset? since, CancellationToken token)
    {
        Invocations++;
        Entered.TrySetResult();
        await Resume.Task.WaitAsync(token);
        if (Fail) throw new HttpRequestException("synthetic failure after adapter entry");
        return new([]);
    }
}

sealed class AuthorityStore : IAtomicSchedulingStorage, IWorkSourceDecisionStore
{
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;
    public bool Unavailable { get; set; }
    public List<OperationalEvent> Events { get; } = [];
    public WorkSourceCheckpoint Checkpoint => snapshot.WorkSources.Single().Checkpoint;
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => throw new Exception("Expected a scoped read");
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> transition, CancellationToken token = default)
    {
        var tx = SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System);
        var result = transition(tx);
        snapshot = tx.Snapshot;
        return Task.FromResult(result);
    }
    public Task<WorkSourceCheckpoint?> ReadWorkSourceCheckpointAsync(WorkSourceKey key, Guid actor, string binding, CancellationToken token) =>
        TransactAsync(tx => tx.ReadWorkSource(key, actor), token);
    public Task AppendGovernanceAsync(OperationalEvent evidence, CancellationToken token)
    {
        Events.Add(evidence);
        return Task.CompletedTask;
    }
    public Task<SchedulingStatus> DecideWorkSourceAsync(WorkSourceDecision decision, WorkSourcePage? page, Func<bool> authorized, CancellationToken token) =>
        TransactAsync(tx =>
        {
            if (Unavailable) throw new IOException("synthetic journal unavailable");
            var status = page == null ? decision.Admit(tx, authorized()) : decision.Import(tx, authorized(), page);
            var outcome = status == SchedulingStatus.Applied ? (page == null ? GovernanceOutcome.Allowed : GovernanceOutcome.Resolved) : GovernanceOutcome.Denied;
            Events.Add(decision.Evidence(outcome, status, DateTimeOffset.UtcNow));
            return status;
        }, token);
}
