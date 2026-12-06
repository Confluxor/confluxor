using System.Collections.Immutable;
using Orchestrix.Core.Scheduling;

var now = DateTimeOffset.UtcNow;
var workspace = Guid.NewGuid();
var foreign = Guid.NewGuid();
var admin = Guid.NewGuid();
var owner = Guid.NewGuid();
var delegated = Guid.NewGuid();
var stranger = Guid.NewGuid();
var source = new WorkSourceKey(workspace, Guid.NewGuid(), "scope");
var tx = new SchedulingTransaction(SchedulingSnapshot.Empty, now);
tx.BootstrapWorkspace(workspace, admin);
tx.BootstrapWorkspace(foreign, stranger);
foreach (var member in new[] { owner, delegated, stranger })
{
    tx.ChangeMembership(workspace, admin, member, 0, MembershipChange.Invite);
    tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept);
}
tx.ConfigureWorkSources([new(source, "scope", TimeSpan.FromHours(1), [owner, delegated])]);
tx.ApplyWorkSourcePage(source, admin, 0, new([
    new("1", "ONE", "https://fixture.invalid/1", now, now, "v1", "One", null, "open", ["owner"])]), now, null);
tx.SetSourceMapping(source, admin, "owner", owner, tx.ReadWorkSource(source, admin)!.Version);
var task = tx.ReadBacklog(workspace, owner, Guid.Empty, 1)!.Value.Single();
int passed = 0;

void CheckAt(DateTimeOffset clock)
{
    var snapshot = tx.Snapshot;
    var reference = new SchedulingTransaction(snapshot, clock);
    var members = snapshot.MembershipEvents.GroupBy(e => (e.Membership.Workspace, e.Membership.Principal))
        .Select(g => g.MaxBy(e => e.Membership.Revision)!.Membership).ToImmutableArray();
    foreach (var scope in new[] { workspace, foreign })
    foreach (var actor in new[] { admin, owner, delegated, stranger })
    foreach (var id in new[] { task.Id, Guid.Empty })
    {
        var selected = SchedulingTransaction.ReadScopedBacklogItem(scope, id, actor, snapshot.WorkSources.Single(), members, clock);
        if (selected != reference.ReadBacklogItem(scope, actor, id))
            throw new InvalidOperationException("Scoped backlog visibility differs from full snapshot.");
        passed++;
    }
}
CheckAt(now);
tx.SetTaskAssignment(workspace, admin, task.Id, task.Revision, owner, delegated);
CheckAt(now);
CheckAt(now.AddHours(2));
tx.ChangeMembership(workspace, admin, delegated, 2, MembershipChange.Disable);
CheckAt(now);
tx.ChangeMembership(workspace, admin, owner, 2, MembershipChange.Disable);
CheckAt(now);
Console.WriteLine($"Scoped backlog checks: {passed} passed, 0 failed, 0 skipped.");
