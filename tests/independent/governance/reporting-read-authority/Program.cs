using System.Collections.Immutable;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;

if (args is ["native", var lineage, var port])
{
    await NativeChecks.Run(lineage, int.Parse(port, System.Globalization.CultureInfo.InvariantCulture));
    return;
}
var workspace = Guid.NewGuid();
var owner = Guid.NewGuid();
var members = Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).ToArray();
var week = new DateOnly(2026, 11, 30);
var now = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
var tx = new SchedulingTransaction(SchedulingSnapshot.Empty, now.AddDays(-20));
tx.BootstrapWorkspace(workspace, owner);
foreach (var member in members)
{
    tx.ChangeMembership(workspace, owner, member, 0, MembershipChange.Invite);
    tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept);
}
var config = new ReportingConfiguration(1, [new(workspace, "notice", "ordinary", 90, new(),
    [.. members.Append(owner).Select(id => new ReportingHuman(id, true))],
    [new(owner, Aggregate: true, Named: [members[0]])])]);
if (args is ["--handoff"])
{
    await HandoffChecks.Run(workspace, owner, members[0], config, tx.Snapshot, now, week);
    return;
}
var count = 0;
foreach (var scope in new[] { "member", "aggregate" })
{
    var kind = scope == "aggregate" ? ReportingEntryKind.Release : ReportingEntryKind.AccessAudit;
    foreach (var phase in new[] { "current", "before", "precommit", "conflict" })
    {
        var store = new Store(tx.Snapshot, now);
        var current = phase != "before";
        if (phase == "precommit") store.BeforeCommit = () => current = false;
        if (phase == "conflict") store.Conflict = true;
        var service = new OutcomeReportingService(store, store, null!, config, clock: new Clock(now));
        var response = await service.ReadAsync(workspace, owner, scope, scope == "member" ? members[0] : null,
            week, default, () => current);
        var expected = phase == "current";
        if ((response?.Report is not null) != expected ||
            store.Entries.Length != (expected ? 1 : 0) ||
            store.Entries.Any(e => e.Workspace != workspace || e.Kind != kind) ||
            store.CommitAttempts != (phase == "before" ? 0 : 1) ||
            (phase == "before" && store.Prunes != 0) ||
            (phase == "conflict" && scope == "member" && response != null))
            throw new InvalidOperationException($"Unexpected {scope}/{phase} result, attempts {store.CommitAttempts}, entries {store.Entries.Length}, state {response?.State}.");
        Console.WriteLine($"PASS {scope} {phase}");
        count++;
    }
}
Console.WriteLine($"Reporting read authority: {count} passed.");

sealed class Clock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

class Store(SchedulingSnapshot snapshot, DateTimeOffset now) : IAtomicSchedulingStorage, IReportingEvidenceStore
{
    protected SchedulingTransaction Transaction() => new(snapshot, now);
    public Action? BeforeCommit { get; set; }
    public bool Conflict { get; set; }
    public int CommitAttempts { get; private set; }
    public int Prunes { get; private set; }
    public ImmutableArray<ReportingEntry> Entries { get; private set; } = [];
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(snapshot);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> transition, CancellationToken token = default) =>
        throw new NotSupportedException();
    public Task<ImmutableArray<ReportingEntry>> ReadReportingAsync(Guid workspace, CancellationToken token) =>
        Task.FromResult(Entries);
    public Task<int> PruneReportingAsync(Guid workspace, DateTimeOffset before, CancellationToken token)
    {
        Prunes++;
        return Task.FromResult(0);
    }
    public Task<ReportingWriteStatus> AppendReportingAsync(ReportingEntry entry, long expectedRevision,
        Func<SchedulingTransaction,bool> authorized, CancellationToken token)
    {
        CommitAttempts++;
        var tx = new SchedulingTransaction(snapshot, now);
        if (!authorized(tx)) return Task.FromResult(ReportingWriteStatus.Denied);
        BeforeCommit?.Invoke();
        if (!authorized(tx)) return Task.FromResult(ReportingWriteStatus.Denied);
        if (Conflict) return Task.FromResult(ReportingWriteStatus.Conflict);
        Entries = Entries.Add(entry);
        return Task.FromResult(ReportingWriteStatus.Applied);
    }
}
