#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../../src/Confluxor.Core/Confluxor.Core.csproj

using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

const string provider = "fixture";
const string model = "pinned-model";
const string role = "review";
var workspace = Guid.NewGuid();
var reviewer = Guid.NewGuid();
var parentId = Guid.NewGuid();
var stageId = Guid.NewGuid();
var dispatch = Guid.NewGuid();
var checkpoint = Guid.NewGuid();
var now = DateTimeOffset.UnixEpoch;
var digest = new string('a', 64);
var authority = new StepInputAuthority(new(workspace.ToString("D"), "issue", "revision"), reviewer, reviewer, []);
var definition = new StepInputDefinition(1, digest, "build", WorkflowMode.Build, [WorkflowBoundary.Dispatch], []);
var graph = new EngineeringStageGraph(1, false, [.. EngineeringStageGraph.Roles(false)
    .Select(name => new EngineeringStageGrant(name, provider, model, ExecutionFunding.Local, 0, 1024))]);
var inputs = new ScheduledStepInputs(definition, authority, "fixture", []) { StageGraph = graph };
var parentWork = new ScheduledWork(parentId, provider, "issue", "project", "build", "revision", ExecutionFunding.Local, [], now);
var parent = new ScheduledJob(parentWork, ScheduledState.Queued, now, now, 0, 1, Governed: true);
var parentCheckpoint = new ClarificationEvent(checkpoint, parentId, 1, ClarificationEventKind.Registered, now, reviewer, inputs, []);
var stageWork = parentWork with { Id = stageId, WorkReference = $"v02-stage:{parentId:N}:{checkpoint:N}:{role}:{digest}" };
var stage = new ScheduledJob(stageWork, ScheduledState.Completed, now, null, 1, 4, DispatchId: dispatch,
    TerminalConfirmed: true, Governed: true);
var receipt = new ExecutionContextReceipt(1, digest, digest, model, provider, role, new(4096, 4096, 1024, 0), [], digest);
var binding = new ProviderDispatchBinding(workspace, reviewer, stageId, dispatch, 1, provider, model,
    ExecutionFunding.Local, digest, null, "revision", digest);
var observed = new ClarificationEvent(Guid.NewGuid(), stageId, 3, ClarificationEventKind.Dispatched, now, reviewer,
    inputs with { StageGraph = null, Definition = definition with { Step = role, Mode = WorkflowMode.Analyze },
        ContextReceipt = receipt }, []) { ProviderDispatch = binding };
var evidence = new EngineeringRunEvidence(stage, observed, true, false, $"execution:{dispatch:N}");

Check(Accepts(observed), "matching context and dispatch model confirm the reviewer");
Check(!Accepts(observed with { Inputs = observed.Inputs with { ContextReceipt = receipt with { Model = "substituted" } } }),
    "substituted context model invalidates an otherwise exact settlement");
Check(!Accepts(observed with { ProviderDispatch = binding with { Model = "substituted" } }),
    "substituted provider dispatch model invalidates an otherwise exact settlement");
Check(Accepts(observed with { ProviderDispatch = null }), "local reviewer can carry context evidence without a provider attestation");
Check(Accepts(observed with { Inputs = observed.Inputs with { ContextReceipt = null }, ProviderDispatch = null }),
    "existing graph records without model metadata retain their settlement semantics");
Check(!(evidence with { HasConflictingReceipt = true }).ConfirmsGeneratedStage(parent, parentCheckpoint, role, dispatch),
    "matching model evidence cannot clear a conflicting settlement");
Console.WriteLine("Generated stage model evidence: 6 passed, 0 failed, 0 skipped.");

bool Accepts(ClarificationEvent terminal) =>
    (evidence with { Current = terminal }).ConfirmsGeneratedStage(parent, parentCheckpoint, role, dispatch);

static void Check(bool result, string message)
{
    if (!result) throw new InvalidOperationException(message);
    Console.WriteLine("PASS " + message);
}
