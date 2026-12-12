using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

var workspace = Guid.NewGuid();
var actor = Guid.NewGuid();
var task = Guid.NewGuid();
var run = Guid.NewGuid();
var project = Guid.NewGuid();
var repository = Guid.NewGuid();
var sourcePin = new string('a', 64);
var now = DateTimeOffset.UtcNow;
var policy = new EngineeringProfilePolicy(new(Guid.NewGuid(), sourcePin), repository, "local-directory",
    sourcePin, new string('b', 64), null);
var intent = new EngineeringRunIntent(workspace, actor, Guid.NewGuid(), project, Guid.NewGuid(), 2, task,
    "v1", false, run, WorkflowMode.Build, policy, new string('c', 64));
var source = new EngineeringSourceBaseline(workspace, run, repository, sourcePin, new string('d',64));
var definition = new StepInputDefinition(1, sourcePin, "local-author", WorkflowMode.Build, [], []);
var inputs = new ScheduledStepInputs(definition, intent.DirectAuthority(), "checkpoint", [])
{
    MembershipRevision = 1,
    EngineeringIntent = new(intent, source, new("offline-fixture","deterministic"), sourcePin, sourcePin, 0)
};
var job = new ScheduledJob(new(run, "offline-fixture",task.ToString("D"),project.ToString("D"),"local:fixture",
    "v1",ExecutionFunding.Local,[],now), ScheduledState.Completed,now,now,1,3,Governed:true);
var direct = new WorkspaceRunEvidence(job,inputs,null,false,false) { FreshUntil = DateTimeOffset.MaxValue };
Check(WorkspaceRunObservation.Bind(workspace,task,actor,run,direct,3) is { Stale:false, SourceRevision:"v1" },
    "direct requester can read a completed run and history without backlog");
Check(WorkspaceRunObservation.Bind(Guid.NewGuid(),task,actor,run,direct,null) is null,
    "foreign workspace cannot read the direct run");
Check(WorkspaceRunObservation.Bind(workspace,task,Guid.NewGuid(),run,direct,null) is null,
    "another requester cannot see the direct run");
Check(WorkspaceRunObservation.Bind(workspace,task,actor,run,direct with
    { Inputs = inputs with { MembershipRevision = null } },null) is null, "missing registered membership is refused");
Check(WorkspaceRunObservation.Bind(workspace,task,actor,run,direct with
    { Job = job with { Work = job.Work with { WorkReference = "v02-stage:fixture" } } },null) is null,
    "generated child checkpoints are not exposed as user runs");
var issue = new SourceIssue("1","fixture-1","https://fixture.invalid/issue/1",now,now,"v1","fixture",null,"open",[]);
var backlog = new BacklogItem(task,new(workspace,Guid.NewGuid(),"fixture"),IssueAvailability.Visible,
    TaskOwnerState.Assigned,actor,null,"v1",issue);
var imported = direct with { Inputs = inputs with { EngineeringIntent = null }, VisibleTask = backlog, FreshUntil = now.AddHours(1) };
Check(WorkspaceRunObservation.Bind(workspace,task,actor,run,imported,3) is { Stale:false },
    "authorized imported-ticket checkpoint uses the same run observation");
Check(WorkspaceRunObservation.Bind(workspace,task,actor,run,imported with
    { VisibleTask = backlog with { Issue = null } },null) is null, "unavailable imported issue remains undisclosed");
Check(WorkspaceRunObservation.Bind(workspace,task,actor,run,imported with
    { VisibleTask = backlog with { Revision = "v2" } },3) is null, "stale imported history remains undisclosed");

static void Check(bool pass,string name)
{
    if (!pass) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
}
