using Confluxor.Core.Scheduling;

var now = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
var workspace = Guid.NewGuid();
var owner = Guid.NewGuid();
var unrelated = Guid.NewGuid();
var tenant = Guid.NewGuid();
var source = new WorkSourceKey(workspace, Guid.NewGuid(), "test-source");
var tx = new SchedulingTransaction(SchedulingSnapshot.Empty, now);
Require(tx.BootstrapWorkspace(workspace, owner) == SchedulingStatus.Applied &&
    tx.BootstrapWorkspace(tenant, unrelated) == SchedulingStatus.Applied, "Workspace setup");
tx.ConfigureWorkSources([new(source, "synthetic", TimeSpan.FromMinutes(2), [owner])]);
var issue = new SourceIssue("1", "RANGE-1", "https://fixture.invalid/1", now, now,
    "source-revision", "Synthetic source", null, "Open", ["fixture-owner"]);
Require(tx.ApplyWorkSourcePage(source, owner, 0, new([issue]), now, null) == SchedulingStatus.Applied, "Source setup");
var version = tx.ReadWorkSource(source, owner)!.Version;
Require(tx.SetSourceMapping(source, owner, "fixture-owner", owner, version) == SchedulingStatus.Applied, "Mapping setup");
var task = tx.ReadBacklog(workspace, owner, Guid.Empty, 1)!.Value.Single().Id;
var cutoff = tx.ReadWorkSource(source, owner)!.FreshUntil!.Value;
var snapshot = tx.Snapshot;

var before = SchedulingTransaction.ReadAtCurrentTime(snapshot, new FixedClock(cutoff.AddTicks(-1)));
Require(before.TransactionTime == cutoff.AddTicks(-10) &&
    before.ReadBacklogItem(workspace, owner, task) is { Ownership: TaskOwnerState.Verified, Owner: var expected } && expected == owner &&
    before.ResolveBacklogAuthority(workspace, task, owner) is not null,
    "Floor to the last microsecond and keep the current scoped source readable.");
Console.WriteLine("PASS submicrosecond read immediately before expiry retains exact workspace authority");

var boundary = SchedulingTransaction.ReadAtCurrentTime(snapshot, new FixedClock(cutoff.AddTicks(9)));
Require(boundary.TransactionTime == cutoff &&
    boundary.ReadBacklogItem(workspace, owner, task) is { Ownership: TaskOwnerState.Stale, Owner: null, Issue: null } &&
    boundary.ResolveBacklogAuthority(workspace, task, owner) is null,
    "Flooring after the cutoff cannot revive expired source authority.");
Console.WriteLine("PASS submicrosecond read at or after expiry cannot revive the old source");

Require(before.ReadBacklogItem(workspace, unrelated, task) is null &&
    before.ReadBacklogItem(tenant, unrelated, task) is null &&
    before.ResolveBacklogAuthority(workspace, task, unrelated) is null &&
    before.Snapshot.MembershipEvents.SequenceEqual(snapshot.MembershipEvents) &&
    before.Snapshot.WorkSources.SequenceEqual(snapshot.WorkSources),
    "The read normalization must keep tenant boundaries and leave the stored evidence unchanged.");
Console.WriteLine("PASS regularized snapshot remains scoped and preserves durable rows");

var rejected = false;
try { _ = new SchedulingTransaction(snapshot, cutoff.AddTicks(9)); }
catch (ArgumentException) { rejected = true; }
Require(rejected, "Write-capable transaction setup must still reject timestamps with unrepresentable precision.");
Console.WriteLine("PASS normal transaction rejects a noncanonical write timestamp");
Console.WriteLine("V06 snapshot read precision: 4 passed, 0 failed, 0 skipped.");

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
