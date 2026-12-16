#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../../src/Confluxor.Core/Confluxor.Core.csproj
#:include ../../../src/Confluxor.Worker/Workflows/GeneratedRehearsalResponses.cs
#:include ../../../src/Confluxor.Worker/Workflows/SourceCandidateReview.cs

using System.Text.Json.Nodes;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
var workspace = Guid.NewGuid();
var actor = Guid.NewGuid();
var project = Guid.NewGuid();
var repository = Guid.NewGuid();
var run = Guid.NewGuid();
var key = new WorkSourceKey(workspace, Guid.NewGuid(), "42");
var seed = new SchedulingTransaction(SchedulingSnapshot.Empty, now);
int passed = 0;
seed.BootstrapWorkspace(workspace, actor);
seed.ConfigureWorkSources([new(key, "fixture", TimeSpan.FromMinutes(30), [actor])]);
const string description = """{"operation":"include-lower-bound","path":"src/range.py","function":"in_range"}""";
var issue = new SourceIssue("101", "7", "https://fixture.invalid/issues/7", now, now, "rev-7",
    "Include the lower bound", description, "open", ["42"]);
Check(seed.ApplyWorkSourcePage(key, actor, 0, new([issue]), now, null) == SchedulingStatus.Applied &&
      seed.SetSourceMapping(key, actor, "42", actor, 1) == SchedulingStatus.Applied, "imported issue maps to the verified fixture owner");
var task = seed.Snapshot.WorkSources.Single().Tasks.Single().Id;
var authority = seed.ResolveBacklogAuthority(workspace, task, actor)!;
var contextPin = new string('a', 64);
var executionPin = new string('b', 64);
var source = new EngineeringSourceBaseline(workspace, run, repository, contextPin, new string('c', 64));
var policy = new EngineeringProfilePolicy(new(Guid.NewGuid(), contextPin), repository, "remote-git", contextPin, executionPin, key);
var intent = new EngineeringRunIntent(workspace, actor, Guid.NewGuid(), project, Guid.NewGuid(), 1, task,
    authority.Scope.Revision, true, run, WorkflowMode.Build, policy, contextPin);
var binding = new EngineeringIntentExecution(intent, source, new("fixture", "model"), executionPin, executionPin, 0);
var graph = new EngineeringStageGraph(1, false, [.. EngineeringStageGraph.Roles(false)
    .Select(role => new EngineeringStageGrant(role, "fixture", "model", ExecutionFunding.Local, 0, 8192))]);
var definition = new StepInputDefinition(1, executionPin, "build", WorkflowMode.Build,
    [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch, WorkflowBoundary.Retry],
    [new("source", "Pinned remote source", TimeSpan.FromMinutes(30),
        [new(ContextOrigin.Repository, repository.ToString("D"))], [source.Digest])]);
var inputs = new ScheduledStepInputs(definition, authority, "fixture-checkpoint",
    [new(authority.Scope, "source", source.Digest, new(ContextOrigin.Repository, repository.ToString("D"), now, source.Digest))])
{
    MembershipRevision = 1, StageGraph = graph, EngineeringIntent = binding, EngineeringPolicyDigest = executionPin,
    UsageQuote = new("fixture", now.AddMinutes(-1), now.AddMinutes(30), 0, true)
};
Check(seed.ChangeMemberCredit(workspace, actor, actor,
    new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 0, "local fixture")) == SchedulingStatus.Applied,
    "fixture verification has local zero-dollar member authority");
var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
seed.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, concurrency, 1));
seed.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", concurrency, 1));
var work = new ScheduledWork(run, "fixture", task.ToString("D"), project.ToString("D"),
    "imported-build", authority.Scope.Revision, ExecutionFunding.Local, [], now);
var parent = new ScheduledJob(work, ScheduledState.Leased, now, now, 1, 2,
    new(run, "fixture", Guid.NewGuid(), 1), now.AddMinutes(2), Governed: true);
var checkpoint = new ClarificationEvent(Guid.NewGuid(), run, 1, ClarificationEventKind.Registered, now, actor, inputs, []);
var author = TerminalStage("author");
var reviewer = TerminalStage("review");
var snapshot = seed.Snapshot with
{
    Accounts = [.. seed.Snapshot.Accounts.Select(account => account with
        { Reserved = account.Definition.Resource == concurrency ? 1 : 0 })],
    Reservations = [.. seed.Snapshot.Accounts.Select(account =>
        new ResourceReservation(run, 1, account.Definition.Id, account.Definition.Resource == concurrency ? 1 : 0,
            account.Definition.Resource == concurrency ? 1 : 0, null))],
    Jobs = [parent, author.Job, reviewer.Job],
    Clarifications = [checkpoint, author.Checkpoint, reviewer.Checkpoint],
    Settlements = [author.Settlement, reviewer.Settlement]
};
var tx = new SchedulingTransaction(snapshot, now);
var complete = new SchedulingMutation.CompleteIntentBuild(parent, checkpoint.Id, "t04-candidate:" + contextPin,
    author.Job.DispatchId!.Value, reviewer.Job.DispatchId!.Value, null, true, binding, () => true);
Check((complete with { Reviewer = complete.Author }).Apply(tx).Status == SchedulingStatus.Denied,
    "author receipt cannot stand in for an independent review");
Check((complete with { Author = complete.Reviewer, Reviewer = complete.Author }).Apply(tx).Status == SchedulingStatus.Denied,
    "terminal receipts cannot be swapped between roles");
Check((complete with { Binding = binding with { GrantRevision = contextPin } }).Apply(tx).Status == SchedulingStatus.Denied,
    "completion refuses another authorization binding");
var unsettled = new SchedulingTransaction(tx.Snapshot with { Settlements = [author.Settlement] }, now);
Check(complete.Apply(unsettled).Status == SchedulingStatus.Denied, "reviewer requires its own exact settlement");
var failed = new SchedulingTransaction(tx.Snapshot, now);
Check((complete with { Passed = false }).Apply(failed).Status == SchedulingStatus.Denied &&
      EngineeringRunEvidence.FromSnapshot(failed.Snapshot, run).AcceptedIntegratedCandidate is null,
    "failed protected verification cannot expose a candidate");
Check(complete.Apply(tx).Status == SchedulingStatus.Applied &&
      EngineeringRunEvidence.FromSnapshot(tx.Snapshot, run).AcceptedIntegratedCandidate == complete.Artifact,
    "settled serial author and reviewer make the verified artifact readable");
Check(complete.Apply(tx).Status != SchedulingStatus.Applied, "the terminal parent rejects a repeated completion");

var prompt = new JsonObject
{
    ["stage"] = "author-v3", ["policy"] = executionPin, ["baseRevision"] = source.Digest,
    ["writable"] = new JsonArray(new JsonObject { ["path"] = "src/range.py", ["beforeSha256"] = new string('A', 64) }),
    ["task"] = new JsonObject
    {
        ["description"] = description,
        ["files"] = new JsonArray(new JsonObject { ["path"] = "src/range.py",
            ["text"] = "def in_range(value, lower, upper):\n    return lower < value < upper\n" })
    }
};
Check(GeneratedRehearsalResponses.TryRespond(prompt.ToJsonString(), out var proposal) &&
      JsonNode.Parse(proposal)!["version"]!.GetValue<int>() == 3, "offline author handles the stock issue fixture directive");
prompt["stage"] = "review-v3";
prompt["diff"] = contextPin;
prompt["edits"] = new JsonArray(new JsonObject { ["path"] = "src/range.py",
    ["utf8"] = "def in_range(value, lower, upper):\n    return lower <= value < upper\n" });
Check(Accepts(), "offline reviewer accepts the required edit and exact candidate binding");
prompt["edits"]![0]!["utf8"] = "def in_range(value, lower, upper):\n    return True\n";
Check(!Accepts(), "offline reviewer independently refuses another edit");
Console.WriteLine($"PASS Imported reviewed Build ({passed} checks)");
return 0;

bool Accepts() => GeneratedRehearsalResponses.TryRespond(prompt.ToJsonString(), out var response) &&
    JsonNode.Parse(response)!["accepted"]!.GetValue<bool>();

(ScheduledJob Job, ClarificationEvent Checkpoint, RecordedSettlement Settlement) TerminalStage(string role)
{
    var id = Guid.NewGuid();
    var dispatch = Guid.NewGuid();
    var stageWork = work with { Id = id, WorkReference = $"v02-stage:{run:N}:{checkpoint.Id:N}:{role}:{executionPin}" };
    var stageJob = new ScheduledJob(stageWork, ScheduledState.Completed, now, null, 1, 3,
        new(id, "fixture", Guid.NewGuid(), 1), now.AddMinutes(1), dispatch, true, Governed: true);
    return (stageJob, new(Guid.NewGuid(), id, 3, ClarificationEventKind.Dispatched, now, actor,
        inputs with { EngineeringIntent = null, StageGraph = null, Definition = definition with { Mode = WorkflowMode.Analyze, Step = role } }, []),
        new(new(Guid.NewGuid(), id, true, [], $"execution:{dispatch:N}"), now));
}

void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
    passed++;
}
