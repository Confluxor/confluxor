using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
var ws = Guid.NewGuid();
var principal = Guid.NewGuid();
var run = Guid.NewGuid();
var project = Guid.NewGuid();
var repository = Guid.NewGuid();
var task = Guid.NewGuid();
var checkpoint = Guid.NewGuid();
var seal = new string('a', 64);
var author = new EngineeringStageGrant("author", "author-provider", "author-model",
    ExecutionFunding.MeteredMonetary, .5m, 4096)
    { Qualification = new string('b', 64), Recipient = "author-recipient" };
var review = new EngineeringStageGrant("review", "review-provider", "review-model",
    ExecutionFunding.Subscription, 0, 1024)
    { Qualification = new string('c', 64), Recipient = "review-recipient" };
var graph = new EngineeringStageGraph(1, false,
    [author, review, author with { Role = "author-revision" }, review with { Role = "review-revision" }])
    { QualifiedIntentGrant = seal, QualifiedGrantExpiresAt = now.AddMinutes(2) };
Require(graph.Within(1m), "the four possible calls reserve two monetary maxima");
Require(!graph.Within(.5m), "one paid call cannot fund both rounds");
Require(!(graph with { Grants = graph.Grants.SetItem(3, graph.Grants[3] with { Model = "substitute" }) }).Within(1m),
    "the revision cannot switch reviewer models");
Require(!(graph with { Grants = graph.Grants.SetItem(1, review with { Qualification = null }) }).Within(1m),
    "an unqualified reviewer is rejected");
var storedGraph = JsonSerializer.Deserialize<EngineeringStageGraph>(JsonSerializer.Serialize(graph))!;
Require(storedGraph.Grants.SequenceEqual(graph.Grants), "durable JSON preserves per-role route authority");
var intent = new EngineeringRunIntent(ws, principal, Guid.NewGuid(), project, Guid.NewGuid(), 1, task, "source-v1",
    true, run, WorkflowMode.Build, new(new(Guid.NewGuid(), seal), repository, "remote-git", seal, seal, null), seal);
var source = new EngineeringSourceBaseline(ws, run, repository, seal, seal);
var execution = new EngineeringIntentExecution(intent, source, new(author.Provider, author.Model), author.Qualification!, seal, 1m);
var parentWork = new ScheduledWork(run, author.Provider, task.ToString("D"), project.ToString("D"), "mixed",
    intent.TaskRevision, ExecutionFunding.Local, [], now);
var parent = new ScheduledJob(parentWork, ScheduledState.Queued, now, now, 0, 1, Governed: true);
var parentInputs = new ScheduledStepInputs(null, intent.DirectAuthority(), run.ToString("N"), [])
    { StageGraph = storedGraph, EngineeringIntent = execution, EngineeringPolicyDigest = seal };
var registered = new ClarificationEvent(checkpoint, run, 1, ClarificationEventKind.Registered, now, principal, parentInputs, []);
foreach (var role in storedGraph.Grants)
{
    var job = Guid.NewGuid();
    var dispatch = Guid.NewGuid();
    var lease = new LeaseIdentity(job, "fixture", Guid.NewGuid(), 1);
    var childWork = parentWork with { Id = job, ProviderId = role.Provider, Funding = role.Funding,
        WorkReference = $"v02-stage:{run:N}:{checkpoint:N}:{role.Role}:{seal}" };
    var child = new ScheduledJob(childWork, ScheduledState.Completed, now, null, 1, 2, lease, now.AddMinutes(1),
        dispatch, true, Governed: true);
    var provider = new ProviderDispatchBinding(ws, principal, job, dispatch, 1, role.Provider, role.Model,
        role.Funding, role.Qualification!, role.Funding == ExecutionFunding.MeteredMonetary ? role.Qualification : null,
        intent.TaskRevision, seal);
    var definition = new StepInputDefinition(1, EngineeringStageGraph.QualifiedStageRevision(seal, job, role.Role),
        role.Role, WorkflowMode.Analyze, [WorkflowBoundary.Dispatch], []);
    var context = new ExecutionContextReceipt(1, source.Digest, seal, role.Model, role.Recipient!, role.Role,
        new(16384, 16384, role.MaximumOutputTokens, 256), [], seal) { ModelRevisionReference = role.Qualification };
    var childInputs = new ScheduledStepInputs(definition, intent.DirectAuthority(), job.ToString("N"), [])
        { EngineeringPolicyDigest = seal, ContextReceipt = context };
    var evidence = new EngineeringRunEvidence(child, new(Guid.NewGuid(), job, 2, ClarificationEventKind.Dispatched,
        now, principal, childInputs, []) { ProviderDispatch = provider }, true, false, "fixture");

    Require(evidence.ConfirmsGeneratedStage(parent, registered, role.Role, dispatch), role.Role + " accepts its exact settled receipt");
    Require(!(evidence with { Current = evidence.Current! with { ProviderDispatch = provider with
        { Qualification = new string('d', 64) } } }).ConfirmsGeneratedStage(parent, registered, role.Role, dispatch),
        role.Role + " rejects a changed qualification");
    Require(!(evidence with { Current = evidence.Current! with { Inputs = childInputs with { ContextReceipt = context with
        { Recipient = "other-recipient" } } } }).ConfirmsGeneratedStage(parent, registered, role.Role, dispatch),
        role.Role + " rejects the wrong recipient");
    Require(!(evidence with { Current = evidence.Current! with { ProviderDispatch = provider with
        { Model = "other-model" } } }).ConfirmsGeneratedStage(parent, registered, role.Role, dispatch),
        role.Role + " rejects a substituted model");
    Require(!evidence.ConfirmsGeneratedStage(parent, registered,
        role.Role.EndsWith("-revision", StringComparison.Ordinal) ? role.Role[..^9] : role.Role + "-revision", dispatch),
        role.Role + " cannot be replayed as its corresponding stage in the other round");
}
Console.WriteLine("25 mixed imported grant checks passed.");

static void Require(bool ok, string description)
{
    if (!ok) throw new InvalidOperationException(description);
    Console.WriteLine("PASS " + description);
}
