using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;

var workspace = Guid.NewGuid();
var requester = Guid.NewGuid();
var task = Guid.NewGuid();
var run = Guid.NewGuid();
var project = Guid.NewGuid();
var repository = Guid.NewGuid();
var sourcePin = new string('a', 64);
var now = DateTimeOffset.UtcNow;
var mapping = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
var revision = "fixture-v1";
var policy = new EngineeringProfilePolicy(new(Guid.NewGuid(), sourcePin), repository, "remote-git",
    sourcePin, new string('b', 64), mapping);
var intent = new EngineeringRunIntent(workspace, requester, Guid.NewGuid(), project, Guid.NewGuid(), 2, task,
    revision, true, run, WorkflowMode.Build, policy, new string('c', 64));
var source = new EngineeringSourceBaseline(workspace, run, repository, sourcePin, new string('d', 64));
var definition = new StepInputDefinition(1, sourcePin, "managed-author", WorkflowMode.Build, [], []);
var inputs = new ScheduledStepInputs(definition, intent.DirectAuthority(), "checkpoint", [])
{
    MembershipRevision = 1,
    EngineeringIntent = new(intent, source, new("offline-fixture", "deterministic"), sourcePin, sourcePin, 0)
};
var job = new ScheduledJob(new(run, "offline-fixture", task.ToString("D"), project.ToString("D"), "local:fixture",
    revision, ExecutionFunding.Local, [], now), ScheduledState.Completed, now, now, 1, 3, TerminalConfirmed: true, Governed: true);
var issue = new SourceIssue("1", "fixture-1", "https://fixture.invalid/issue/1", now, now, revision, "fixture", null, "open", []);
var backlog = new BacklogItem(task, mapping, IssueAvailability.Visible, TaskOwnerState.Assigned, requester, null, revision, issue);
var evidence = new WorkspaceRunEvidence(job, inputs, backlog, false, false)
    { FreshUntil = now.AddMinutes(5), ImportedCandidateAuthorized = true };

ClientDirectRun? Candidate(WorkspaceRunEvidence observed, Guid? principal = null) =>
    WorkspaceClientApi.ImportedCandidateBinding(observed, principal ?? requester);

Check(Candidate(evidence) == new ClientDirectRun(intent.Operation, repository, source.Digest),
    "current imported requester receives the exact frozen operation and source reference");
Check(Candidate(evidence, Guid.NewGuid()) is null &&
      Candidate(evidence with { Inputs = inputs with { MembershipRevision = null } }) is null,
    "foreign or unbound requester receives no candidate reference");
Check(Candidate(evidence with { VisibleTask = backlog with { Source = mapping with { Workspace = Guid.NewGuid() } } }) is null &&
      Candidate(evidence with { VisibleTask = backlog with { Revision = "fixture-v2" } }) is null &&
      Candidate(evidence with { VisibleTask = backlog with { Issue = null } }) is null,
    "foreign, stale and unavailable imported task identities remain undisclosed");
Check(Candidate(evidence with { Inputs = inputs with
    { EngineeringIntent = inputs.EngineeringIntent! with { Source = source with { Repository = Guid.NewGuid() } } } }) is null,
    "substituted repository cannot produce a candidate reference");
Check(Candidate(evidence with { InvalidOutput = true }) is null &&
      Candidate(evidence with { FailedVerification = true }) is null &&
      Candidate(evidence with { Job = job with { State = ScheduledState.Queued } }) is null &&
      Candidate(evidence with { Job = job with { TerminalConfirmed = false } }) is null,
    "failed output, failed verification and incomplete executions receive no candidate reference");
Check(Candidate(evidence with { Inputs = inputs with { EngineeringIntent = null } }) is null,
    "older imported runs keep their existing review flow");
var withdrawn = evidence with { ImportedCandidateAuthorized = false };
Check(Candidate(withdrawn) is null &&
      WorkspaceRunObservation.Bind(workspace, task, requester, run, evidence, null) is { ImportedCandidateAuthorized: true } granted &&
      WorkspaceRunObservation.Bind(workspace, task, requester, run, withdrawn, null) is { ImportedCandidateAuthorized: false } denied &&
      granted != denied,
    "withdrawn project, profile or source authority invalidates the protected response without hiding run status");

static void Check(bool pass, string name)
{
    if (!pass) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
}
