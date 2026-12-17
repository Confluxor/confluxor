#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../../src/Confluxor.Core/Confluxor.Core.csproj

using System.Collections.Immutable;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

var now = DateTimeOffset.UnixEpoch;
var workspace = Guid.NewGuid();
var principal = Guid.NewGuid();
var repository = Guid.NewGuid();
var run = Guid.NewGuid();
var revision = "fixture-revision";
var digest = new string('a', 64);
var policyPin = new string('b', 64);
var profile = new EngineeringProfilePolicy(new(Guid.NewGuid(), policyPin), repository, "remote-git",
    policyPin, policyPin, new(workspace, Guid.NewGuid(), "fixture"));
var intent = new EngineeringRunIntent(workspace, principal, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
    Guid.NewGuid(), revision, true, run, WorkflowMode.Build, profile, digest);
var binding = new EngineeringIntentExecution(intent, new(workspace, run, repository, policyPin, digest),
    new("fixture", "model"), policyPin, policyPin, 0);
var parentWork = new ScheduledWork(run, "fixture", intent.Task.ToString("D"), intent.Project.ToString("D"),
    "imported-review", revision, ExecutionFunding.Local, [], now);
var parent = new ScheduledJob(parentWork, ScheduledState.Completed, now, null, 1, 4,
    DispatchId: Guid.NewGuid(), TerminalConfirmed: true, Governed: true);
var graph = Graph(false);
var inputs = new ScheduledStepInputs(new(1, policyPin, "build", WorkflowMode.Build, [], []),
    intent.DirectAuthority(), "fixture", [])
    { StageGraph = graph, EngineeringIntent = binding, EngineeringPolicyDigest = policyPin };
var registered = new ClarificationEvent(Guid.NewGuid(), run, 1, ClarificationEventKind.Registered, now, principal, inputs, []);
var completed = registered with { Id = Guid.NewGuid(), Kind = ClarificationEventKind.Dispatched, Version = 3 };
var accepted = new EngineeringRunEvidence(parent, completed, false, false, "t04-candidate:" + digest);
var author = Stage("author", registered.Id);
var reviewer = Stage("review", registered.Id);
var candidate = EngineeringCandidate.Capture(run, revision, ImmutableDictionary<string, string>.Empty,
    ["README.md"], "+fixture"u8, [new("protected", 0)], []) with
    { AuthorDispatch = author.Job!.DispatchId, ReviewDispatch = reviewer.Job!.DispatchId };

int passed = 0;
Check(accepted.MatchesAcceptedImportedSettlements(candidate, registered, author, reviewer, null),
    "export accepts exact settlements bound to the checkpoint preceding local verification");
Check(!accepted.MatchesAcceptedImportedSettlements(candidate, completed, author, reviewer, null),
    "the later synthetic verification dispatch cannot replace the stage checkpoint");
Check(!accepted.MatchesAcceptedImportedSettlements(candidate, registered, null, reviewer, null) &&
      !accepted.MatchesAcceptedImportedSettlements(candidate, registered, author, null, null),
    "a missing or ambiguous predecessor cannot authorize export");
Check(!accepted.MatchesAcceptedImportedSettlements(candidate, registered, author with { HasConflictingReceipt = true }, reviewer, null),
    "a contradictory author receipt appearing after candidate acceptance denies export");
Check(!accepted.MatchesAcceptedImportedSettlements(candidate, registered, author, reviewer with { HasExactReceipt = false }, null),
    "a reviewer observation without its exact settlement cannot authorize export");
Check(!accepted.MatchesAcceptedImportedSettlements(candidate with { ReviewDispatch = Guid.NewGuid() }, registered, author, reviewer, null),
    "an otherwise settled reviewer cannot authorize a different dispatch");
Check(!accepted.MatchesAcceptedImportedSettlements(candidate, registered, reviewer, author, null),
    "author and reviewer receipts cannot be exchanged");
Check(!accepted.MatchesAcceptedImportedSettlements(candidate, registered with { Id = Guid.NewGuid() }, author, reviewer, null),
    "stages bound to another checkpoint cannot authorize export");
Check(!accepted.MatchesAcceptedImportedSettlements(candidate,
    registered with { Inputs = inputs with { StageGraph = graph with
        { Grants = graph.Grants.SetItem(0, graph.Grants[0] with { Model = "other-model" }) } } }, author, reviewer, null),
    "a changed stage grant cannot authorize export");
var coauthor = Stage("coauthor", registered.Id);
var parallelInput = inputs with { StageGraph = Graph(true) };
var parallel = accepted with { Current = completed with { Inputs = parallelInput } };
var combined = candidate with { CoauthorDispatch = coauthor.Job!.DispatchId };
Check(parallel.MatchesAcceptedImportedSettlements(combined, registered with { Inputs = parallelInput }, author, reviewer, coauthor) &&
      !parallel.MatchesAcceptedImportedSettlements(combined, registered with { Inputs = parallelInput }, author, reviewer, null),
    "parallel export independently verifies the coauthor's exact settlement");
Console.WriteLine($"PASS Imported export settlement ({passed} checks)");
return 0;

EngineeringStageGraph Graph(bool parallelAuthors) => new(1, parallelAuthors, [.. EngineeringStageGraph.Roles(parallelAuthors)
    .Select(role => new EngineeringStageGrant(role, "fixture", "model", ExecutionFunding.Local, 0, 1024))]);

EngineeringRunEvidence Stage(string role, Guid checkpoint)
{
    var id = Guid.NewGuid();
    var dispatch = Guid.NewGuid();
    var work = parentWork with { Id = id, WorkReference = $"v02-stage:{run:N}:{checkpoint:N}:{role}:{digest}" };
    var job = new ScheduledJob(work, ScheduledState.Completed, now, null, 1, 3,
        DispatchId: dispatch, TerminalConfirmed: true, Governed: true);
    var stageInput = inputs with { Definition = new(1, policyPin, role, WorkflowMode.Analyze, [], []),
        StageGraph = null, EngineeringIntent = null };
    var latest = new ClarificationEvent(Guid.NewGuid(), id, 2, ClarificationEventKind.Dispatched, now, null, stageInput, []);
    return new(job, latest, true, false, $"execution:{dispatch:N}");
}

void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
    passed++;
}
