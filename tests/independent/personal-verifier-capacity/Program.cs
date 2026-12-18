using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
var tx = new SchedulingTransaction(SchedulingSnapshot.Empty, now);
var workspace = Guid.NewGuid();
var owner = Guid.NewGuid();
var run = Guid.NewGuid();
var task = Guid.NewGuid();
var digest = new string('a', 64);
const string provider = "fixture";
const string model = "subscription-model";
var source = new EngineeringSourceBaseline(workspace, run, Guid.NewGuid(), digest, digest);
var policy = new EngineeringProfilePolicy(new(Guid.NewGuid(), digest), source.Repository, "remote-git", digest, digest, null);
var intent = new EngineeringRunIntent(workspace, owner, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
    task, "source-v1", true, run, WorkflowMode.Build, policy, digest);
var output = new ResourceKey(ResourceKind.OutputTokens);
var local = new ResourceKey(ResourceKind.LocalComputeSlots);
var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
var work = new ScheduledWork(run, provider, task.ToString("D"), null, "fixture", "source-v1",
    ExecutionFunding.Local, [new(local, 1)], now);
var graph = new EngineeringStageGraph(1, false, EngineeringStageGraph.Roles(false)
    .Select(role => new EngineeringStageGrant(role, provider, model, ExecutionFunding.Subscription, 0m, 1024)).ToImmutableArray())
{
    QualifiedIntentGrant = digest, QualifiedGrantExpiresAt = now.AddMinutes(10),
    ProviderManagedSubscriptionCompute = true, LocalVerificationWithoutInference = true
};
var restored = JsonSerializer.Deserialize<EngineeringStageGraph>(JsonSerializer.Serialize(graph))!;
Require(restored.LocalVerificationWithoutInference && restored.Within(0), "new policy survives persisted input round trip");
Require(!(graph with { ProviderManagedSubscriptionCompute = false }).Within(0), "managed graph cannot select this policy");
Require(!(graph with { QualifiedIntentGrant = null, QualifiedGrantExpiresAt = null }).Within(0),
    "unqualified graph cannot select this policy");

var inputs = new ScheduledStepInputs(new(1, digest, "build", WorkflowMode.Build, [], []),
    intent.DirectAuthority(), run.ToString("N"), [])
{
    EngineeringIntent = new(intent, source, new(provider, model), "fixture-v1", digest, 0m),
    StageGraph = restored
};
foreach (var (scope, scopeId) in new[] { (CapacityScope.Global, (string?)null), (CapacityScope.Provider, provider) })
{
    tx.Configure(new(Guid.NewGuid(), scope, scopeId, output, 5120));
    tx.Configure(new(Guid.NewGuid(), scope, scopeId, concurrency, 1));
}
tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, provider, local, 1));
var prior = work with { Id = Guid.NewGuid(), Funding = ExecutionFunding.Subscription, Resources = [new(output, 1024)] };
Require(tx.Enqueue(prior).Status == SchedulingStatus.Applied &&
    tx.Acquire(prior.Id, "fixture", Guid.NewGuid(), TimeSpan.FromMinutes(1)).Job?.Lease is not null,
    "reserve the full qualification-sized allowance");
var previous = tx.Snapshot.Jobs.Single(job => job.Work.Id == prior.Id).Lease!;
Require(tx.Dispatch(previous, Guid.NewGuid()).Status == SchedulingStatus.Applied &&
    tx.Settle(previous, new(Guid.NewGuid(), prior.Id, true, [new(output, 1024)], "fixture")).Status == SchedulingStatus.Applied,
    "retain the actual output in durable accounting");
var persisted = new SchedulingTransaction(tx.Snapshot, now);
var check = typeof(SchedulingTransaction).GetMethod("CheckImportedRunFunding", BindingFlags.NonPublic | BindingFlags.Instance)!;
Require(check.Invoke(persisted, [work, inputs]) is null, "full qualification allowance and four calls fit in 5120");
var historical = inputs with { StageGraph = graph with { LocalVerificationWithoutInference = false } };
Require(check.Invoke(persisted, [work with { Resources = [new(local, 1), new(output, 1024)] }, historical])
    is SchedulingResult { Reason: SchedulingReason.CapacityExhausted, RefusedResource.Kind: ResourceKind.OutputTokens },
    "previously registered verifier estimates retain their output commitment");

var applicable = typeof(SchedulingTransaction).GetMethod("ApplicableAccounts", BindingFlags.NonPublic | BindingFlags.Instance,
    [typeof(ScheduledJob), typeof(ScheduledStepInputs)])!;
var job = new ScheduledJob(work, ScheduledState.Queued, now, now, 0, 1, Governed: true);
ResourceKey[] Resources(ScheduledJob candidate, ScheduledStepInputs binding) =>
    ((CapacityAccount[])applicable.Invoke(persisted, [candidate, binding])!).Select(account => account.Definition.Resource).ToArray();
var scoped = Resources(job, inputs);
Require(!scoped.Contains(output) && scoped.Count(resource => resource == concurrency) == 2 && scoped.Contains(local),
    "verifier only uses local compute and both concurrency scopes");
Require(Resources(job, historical).Contains(output) && Resources(job with { Governed = false }, inputs).Contains(output),
    "legacy and ungoverned work keep output limits");
Require(Resources(job with { Work = work with { Id = Guid.NewGuid() } }, inputs).Contains(output),
    "a different job cannot use the verifier exemption");
Require(Resources(job with { Work = work with { Funding = ExecutionFunding.Subscription } }, inputs).Contains(output),
    "inference cannot use the verifier exemption");

static void Require(bool passes, string message)
{
    if (!passes) throw new InvalidOperationException(message);
    Console.WriteLine("PASS " + message);
}
