using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.WorkSources;

var workspace = Guid.NewGuid();
var actor = Guid.NewGuid();
var key = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
var clock = TimeProvider.System;
var storage = new MemoryLedger(clock);
Require(await storage.TransactAsync(tx => tx.BootstrapWorkspace(workspace, actor), default) == SchedulingStatus.Applied,
    "operator bootstraps one exact workspace");
bool current = true;
var source = new CountingSource();
var backlog = new WorkSourceBacklog(storage, [new(new(key, "fixed-fixture-policy", TimeSpan.FromMinutes(5), [actor]), source)], clock);
await backlog.InitializeAsync(default);
var registered = storage.Snapshot.WorkSources.Single().Checkpoint;

storage.OnAllowed = () => current = false;
Require((await backlog.SyncAsync(key, actor, () => current, default)).Status == SchedulingStatus.Denied,
    "withdrawn identity after durable source intent");
Require(source.Reads == 0 && storage.Snapshot.WorkSources.Single().Checkpoint == registered, "no source effect or checkpoint change");
CheckJournalPair(0, GovernanceOutcome.Denied);

current = true;
storage.OnAllowed = null;
source.OnRead = () => current = false;
Require((await backlog.SyncAsync(key, actor, () => current, default)).Status == SchedulingStatus.Denied,
    "withdrawal while reading prevents importing");
Require(source.Reads == 1 && storage.Snapshot.WorkSources.Single().Checkpoint == registered, "read did not advance checkpoint");
CheckJournalPair(2, GovernanceOutcome.Denied);

current = true;
source.OnRead = null;
Require((await backlog.SyncAsync(key, actor, () => current, default)).Status == SchedulingStatus.Applied,
    "source sync with current identity");
Require(source.Reads == 2 && storage.Snapshot.WorkSources.Single().Checkpoint.Version == registered.Version + 1,
    "one acknowledged progression");
CheckJournalPair(4, GovernanceOutcome.Resolved);

var scheduler = new DurableScheduling(storage);
var bound = CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), workspace, new(ResourceKind.MonetarySpend, "USD"), 10);
Require((await scheduler.ConfigureWorkspaceFundingAsync(workspace, actor, bound, () => false, default)).Status == SchedulingStatus.NotFound &&
    storage.Snapshot.Accounts.IsEmpty, "withdrawn administrator cannot provision funding");
Require((await scheduler.ConfigureWorkspaceFundingAsync(workspace, actor, bound, () => true, default)).Status == SchedulingStatus.Applied &&
    storage.Snapshot.Accounts.Single().Definition == bound, "current administrator provisions one exact allowance");
Console.WriteLine("Effect authority: 4 passed, 0 failed, 0 skipped.");

void CheckJournalPair(int offset, GovernanceOutcome outcome)
{
    Require(storage.Events.Count == offset + 2, "exactly one source intent and outcome");
    var intent = storage.Events[offset];
    var result = storage.Events[offset + 1];
    Require(intent is { Rule: GovernanceRule.SourceAuthority, Outcome: GovernanceOutcome.Allowed } &&
        result is { Rule: GovernanceRule.SourceAuthority } && result.Outcome == outcome &&
        intent.Request == result.Request && intent.Actor == actor && result.Actor == actor &&
        intent.PolicyDigest is { Length: 64 } && intent.PolicyDigest == result.PolicyDigest,
        "one correlated, policy-bound decision and outcome");
}

static void Require(bool condition, string invariant)
{
    if (!condition) throw new InvalidOperationException(invariant);
}

sealed class CountingSource : IWorkIssueSource
{
    public int Reads { get; private set; }
    public Action? OnRead { get; set; }

    public Task<WorkSourcePage> ReadPageAsync(string? cursor, DateTimeOffset? since, CancellationToken token)
    {
        ++Reads;
        OnRead?.Invoke();
        return Task.FromResult(new WorkSourcePage([]));
    }
}

sealed class MemoryLedger(TimeProvider clock) : IAtomicSchedulingStorage, IScopedGovernanceJournal
{
    public SchedulingSnapshot Snapshot { get; private set; } = SchedulingSnapshot.Empty;
    public List<GovernanceAttribution> Events { get; } = [];
    public Action? OnAllowed { get; set; }

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken)
    {
        var tx = SchedulingTransaction.ReadAtCurrentTime(Snapshot, clock);
        var result = transition(tx);
        Snapshot = tx.Snapshot;
        return Task.FromResult(result);
    }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Snapshot);

    public Task AppendGovernanceAsync(OperationalEvent entry, CancellationToken token)
    {
        Events.Add(entry.Governance ?? throw new InvalidOperationException("missing source attribution"));
        if (entry.Governance.Outcome == GovernanceOutcome.Allowed) OnAllowed?.Invoke();
        return Task.CompletedTask;
    }
}
