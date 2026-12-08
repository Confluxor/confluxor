using System.Collections.Immutable;

using Orchestrix.Core.Scheduling;

var workspace = Guid.NewGuid();
var otherWorkspace = Guid.NewGuid();
var admin = Guid.NewGuid();
var engineer = Guid.NewGuid();
var origin = DateTimeOffset.UnixEpoch.AddDays(1);
var cutoff = origin.AddMinutes(1);
var observed = cutoff.AddMinutes(1);
var baseline = new SchedulingTransaction(SchedulingSnapshot.Empty, origin);
Check(baseline.BootstrapWorkspace(workspace, admin) == SchedulingStatus.Applied);
Check(baseline.BootstrapWorkspace(otherWorkspace, admin) == SchedulingStatus.Applied);
Check(baseline.ChangeMembership(workspace, admin, engineer, 0, MembershipChange.Invite) == SchedulingStatus.Applied);
Check(baseline.ChangeMembership(workspace, engineer, engineer, 1, MembershipChange.Accept) == SchedulingStatus.Applied);
Check(baseline.ChangeMembership(otherWorkspace, admin, engineer, 0, MembershipChange.Invite) == SchedulingStatus.Applied);
Check(baseline.ChangeMembership(otherWorkspace, engineer, engineer, 1, MembershipChange.Accept) == SchedulingStatus.Applied);

var snapshot = baseline.Snapshot;
var authority = new SchedulingTransaction(snapshot, cutoff.AddSeconds(1));
Check(authority.ChangeMembership(workspace, admin, engineer, 2, MembershipChange.Disable) == SchedulingStatus.Applied);
var current = authority.Snapshot.MembershipEvents;
var recovery = new SchedulingTransaction(snapshot, observed);
Check(recovery.ReconcileRecoveredMembership(current, cutoff, observed) == 1);
Check(!recovery.IsActiveMember(workspace, engineer) && recovery.IsActiveMember(otherWorkspace, engineer));
Check(recovery.Snapshot.MembershipEvents.SequenceEqual(current));
Check(recovery.ReconcileRecoveredMembership(current, cutoff, observed) == 0);
Console.WriteLine("Removal, workspace isolation and exact replay passed.");

Refuse(() => new SchedulingTransaction(snapshot, observed).ReconcileRecoveredMembership(
    current.Where(row => row.Membership.Workspace == workspace).ToImmutableArray(), cutoff, observed));
Refuse(() => new SchedulingTransaction(recovery.Snapshot, observed).ReconcileRecoveredMembership(
    snapshot.MembershipEvents, cutoff, observed));
Refuse(() => new SchedulingTransaction(snapshot, observed).ReconcileRecoveredMembership(
    current.SetItem(current.Length - 1, current[^1] with { Actor = engineer }), cutoff, observed));
Refuse(() => new SchedulingTransaction(snapshot, observed).ReconcileRecoveredMembership(
    current.SetItem(current.Length - 1, current[^1] with { RecordedAt = cutoff }), cutoff, observed));
Refuse(() => new SchedulingTransaction(snapshot, observed).ReconcileRecoveredMembership(
    current.Add(current[^1]), cutoff, observed));
var atomic = new SchedulingTransaction(snapshot, observed);
var invalidTail = new MembershipEvent(new(workspace, engineer, 4, WorkspaceRole.Engineer, MembershipStatus.Invited),
    engineer, cutoff.AddSeconds(2));
Refuse(() => atomic.ReconcileRecoveredMembership(current.Add(invalidTail), cutoff, observed));
Check(atomic.IsActiveMember(workspace, engineer) && atomic.Snapshot.MembershipEvents.SequenceEqual(snapshot.MembershipEvents));
Console.WriteLine("Missing workspace, stale history, invalid authority, cutoff and duplicate denied.");

static void Refuse(Action action)
{
    try { action(); }
    catch (InvalidOperationException) { return; }
    throw new Exception("Invalid recovered authority was accepted.");
}

static void Check(bool condition)
{
    if (!condition) throw new Exception("Recovered authority invariant failed.");
}
