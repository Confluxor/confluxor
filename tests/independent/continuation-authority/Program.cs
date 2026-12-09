using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
var workspace = Guid.NewGuid();
var administrator = Guid.NewGuid();
var actor = Guid.NewGuid();
var run = Guid.NewGuid();
var checkpoint = Guid.NewGuid();
var policy = new string('a', 64);
var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
var tx = new SchedulingTransaction(SchedulingSnapshot.Empty, now);
Require(tx.BootstrapWorkspace(workspace, administrator) == SchedulingStatus.Applied &&
    tx.ChangeMembership(workspace, administrator, actor, 0, MembershipChange.Invite) == SchedulingStatus.Applied &&
    tx.ChangeMembership(workspace, actor, actor, 1, MembershipChange.Accept) == SchedulingStatus.Applied,
    "actor and administrator are independently bound");
tx.ConfigureWorkSources([new(source, "fixture", TimeSpan.FromMinutes(5), [actor])]);
Require(tx.ApplyWorkSourcePage(source, administrator, 0, new([
    new("1", "FIXTURE-1", "https://fixture.invalid/issues/1", now, now, "v1", "Synthetic issue", null, "open", ["owner"])
]), now, null) == SchedulingStatus.Applied &&
    tx.SetSourceMapping(source, administrator, "owner", actor, tx.ReadWorkSource(source, administrator)!.Version) == SchedulingStatus.Applied,
    "task has a current verified owner");
var task = tx.ReadBacklog(workspace, actor, Guid.Empty, 10)!.Value.Single();
var authority = tx.ResolveBacklogAuthority(workspace, task.Id, actor)!;
var work = new ScheduledWork(run, "fixture", task.Id.ToString("D"), null, "fixture", task.Revision, ExecutionFunding.Local,
    [new(new(ResourceKind.OutputTokens), 32)], now);
var job = new ScheduledJob(work, ScheduledState.Queued, now, now, 0, 1, Governed: true);
var inputs = new ScheduledStepInputs(new(1, "v1", "build", WorkflowMode.Build, [WorkflowBoundary.Dispatch], []),
    authority, run.ToString("N"), []) { EngineeringPolicyDigest = policy, MembershipRevision = 2 };
var registration = new ClarificationEvent(checkpoint, run, 1, ClarificationEventKind.Registered, now, actor, inputs, []);
var snapshot = tx.Snapshot with { Jobs = [job], Clarifications = [registration] };
tx = new SchedulingTransaction(snapshot, now);
Require(tx.MayContinueEngineering(workspace, task.Id, actor, run, checkpoint, policy), "exact active continuation");
Require(!tx.MayContinueEngineering(Guid.NewGuid(), task.Id, actor, run, checkpoint, policy), "cross-workspace request refused");
Require(!tx.MayContinueEngineering(workspace, task.Id, administrator, run, checkpoint, policy), "admin role does not confer continuation");
Require(!tx.MayContinueEngineering(workspace, task.Id, actor, run, Guid.NewGuid(), policy), "stale checkpoint refused");
Require(!tx.MayContinueEngineering(workspace, task.Id, actor, run, checkpoint, new string('b', 64)), "changed policy refused");
Require(tx.ChangeMembership(workspace, administrator, actor, 2, MembershipChange.Disable) == SchedulingStatus.Applied &&
    !tx.MayContinueEngineering(workspace, task.Id, actor, run, checkpoint, policy), "authority withdrawn before admission");
Require(IEngineeringContinuationAuthority.ResourceDigest(task.Id, run, checkpoint) !=
    IEngineeringContinuationAuthority.ResourceDigest(task.Id, run, Guid.NewGuid()), "receipt seal identifies exact checkpoint");
Console.WriteLine("Continuation authority: 9 passed, 0 failed, 0 skipped.");

static void Require(bool value, string label)
{
    if (!value) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
}
