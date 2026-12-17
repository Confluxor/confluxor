using System.Collections.Immutable;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
var tx = new SchedulingTransaction(SchedulingSnapshot.Empty, now);
var workspace = Guid.NewGuid();
var owner = Guid.NewGuid();
var task = Guid.NewGuid();
var run = Guid.NewGuid();
var project = Guid.NewGuid();
var profile = Guid.NewGuid();
var account = Guid.NewGuid();
var digest = new string('a', 64);
var expiry = now.AddMinutes(10);
tx.BootstrapWorkspace(workspace, owner);
Require(tx.ChangeMemberCredit(workspace, owner, owner,
    new(account, MemberCreditChange.EnrolPilot, 5m, "fixture credit")) == SchedulingStatus.Applied,
    "open the fixture allowance");

var source = new EngineeringSourceBaseline(workspace, run, Guid.NewGuid(), digest, digest);
var policy = new EngineeringProfilePolicy(new(Guid.NewGuid(), digest), source.Repository, "remote-git", digest, digest, null);
var intent = new EngineeringRunIntent(workspace, owner, Guid.NewGuid(), project, profile, 1,
    task, "source-v1", true, run, WorkflowMode.Build, policy, digest);
var parentWork = new ScheduledWork(run, "fixture", task.ToString("D"), null, "fixture", "source-v1",
    ExecutionFunding.Local, [new(new(ResourceKind.OutputTokens), 64), new(new(ResourceKind.LocalComputeSlots), 1)], now);
var graph = new EngineeringStageGraph(1, false, EngineeringStageGraph.Roles(false)
    .Select(role => role.StartsWith("author")
        ? new EngineeringStageGrant(role, "fixture", "author-model", ExecutionFunding.MeteredMonetary, 1m, 64)
          { Qualification = digest, Recipient = "author" }
        : new EngineeringStageGrant(role, "reviewer", "review-model", ExecutionFunding.Subscription, 0m, 32)
          { Qualification = digest, Recipient = "reviewer" })
    .ToImmutableArray()) { QualifiedIntentGrant = digest, QualifiedGrantExpiresAt = expiry };
var admission = new ScheduledStepInputs(null, intent.DirectAuthority(), run.ToString("N"), [])
{
    EngineeringIntent = new(intent, source, new("fixture", "fixture-model"), "fixture-v1", digest, 2m),
    StageGraph = graph
};

var output = new ResourceKey(ResourceKind.OutputTokens);
var usd = new ResourceKey(ResourceKind.MonetarySpend, "USD");
foreach (var definition in new CapacityDefinition[]
{
    new(Guid.NewGuid(), CapacityScope.Global, null, usd, 10),
    new(Guid.NewGuid(), CapacityScope.Provider, "fixture", usd, 10),
    new(Guid.NewGuid(), CapacityScope.Project, CapacityDefinition.WorkspaceFundingScope(workspace), usd, 10),
    new(Guid.NewGuid(), CapacityScope.Global, null, output, 64),
    new(Guid.NewGuid(), CapacityScope.Provider, "fixture", output, 192),
    new(Guid.NewGuid(), CapacityScope.Provider, "reviewer", output, 70),
    new(Guid.NewGuid(), CapacityScope.Global, null, new(ResourceKind.ConcurrentExecutions), 1),
    new(Guid.NewGuid(), CapacityScope.Provider, "reviewer", new(ResourceKind.ConcurrentExecutions), 1)
}) Require(tx.Configure(definition).Status == SchedulingStatus.Applied, "configure exact fixture budget");
var check = typeof(SchedulingTransaction).GetMethod("CheckImportedRunFunding",
    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
var refusal = (SchedulingResult?)check.Invoke(tx, [parentWork, admission]);
Require(refusal is { Status: SchedulingStatus.Denied, Reason: SchedulingReason.CapacityExhausted,
    RefusedResource.Kind: ResourceKind.OutputTokens, RefusalScope: CapacityScope.Global },
    "admission rejects a whole-run token budget that fits only one request");

var provisioned = tx.Snapshot with
{
    Accounts = tx.Snapshot.Accounts.Select(row =>
        row.Definition.Resource == output && row.Definition.Scope == CapacityScope.Global
            ? row with { Definition = row.Definition with { Limit = 261 } } : row).ToImmutableArray()
};
tx = new SchedulingTransaction(provisioned, now);
Require(check.Invoke(tx, [parentWork, admission]) is null,
    "admission accepts four calls and verification with exact per-provider limits");
var shortReviewer = provisioned with
{
    Accounts = provisioned.Accounts.Select(row =>
        row.Definition.Resource == output && row.Definition.ScopeId == "reviewer"
            ? row with { Definition = row.Definition with { Limit = 63 } } : row).ToImmutableArray()
};
Require(check.Invoke(new SchedulingTransaction(shortReviewer, now), [parentWork, admission]) is SchedulingResult
    { RefusedResource.Kind: ResourceKind.OutputTokens, RefusalScope: CapacityScope.Provider },
    "the reviewer needs capacity for both original and conditional revision");
var checkpoint = Guid.NewGuid();
var committed = provisioned with
{
    Jobs = [new(parentWork, ScheduledState.Queued, now, now, 0, 1, Governed: true)],
    Clarifications = [new(checkpoint, run, 1, ClarificationEventKind.Registered, now, owner, admission, [])]
};
CheckCompetingLease(committed, now, 6, SchedulingStatus.Deferred);
CheckCompetingLease(committed, now, 5, SchedulingStatus.Applied);
CheckCompetingLease(committed, expiry, 6, SchedulingStatus.Applied);
Console.WriteLine("PASS commitment survives reconstruction and releases at expiry");

var child = parentWork with
{
    Id = Guid.NewGuid(),
    Funding = ExecutionFunding.MeteredMonetary,
    WorkReference = $"v02-stage:{run:N}:{checkpoint:N}:author:{digest}",
    Resources = [new(output, 64), new(usd, 1)]
};
var authorAccounts = provisioned.Accounts.Where(row => row.Definition.Resource == output &&
    (row.Definition.Scope == CapacityScope.Global || row.Definition.ScopeId == "fixture"))
    .Select(row => row.Definition.Id).ToHashSet();
var converted = committed with
{
    Jobs = committed.Jobs.Add(new(child, ScheduledState.Completed, now, now, 1, 1,
        new LeaseIdentity(child.Id, "fixture", Guid.NewGuid(), 1), now.AddMinutes(1),
        DispatchId: Guid.NewGuid(), TerminalConfirmed: true, Governed: true)),
    Accounts = provisioned.Accounts.Select(row => authorAccounts.Contains(row.Definition.Id)
        ? row with { Consumed = 16 } : row).ToImmutableArray(),
    Reservations = [.. authorAccounts.Select(id => new ResourceReservation(child.Id, 1, id, 64, 0, 16))]
};
CheckCompetingLease(converted, now, 5, SchedulingStatus.Applied);
CheckCompetingLease(converted, now, 6, SchedulingStatus.Deferred);
Console.WriteLine("PASS a settled child debit replaces part of the existing token commitment");

void CheckCompetingLease(SchedulingSnapshot state, DateTimeOffset at, int tokens, SchedulingStatus expected)
{
    var scheduler = new SchedulingTransaction(state, at);
    var competing = new ScheduledWork(Guid.NewGuid(), "reviewer", Guid.NewGuid().ToString("D"), null,
        "fixture", "v1", ExecutionFunding.Local, [new(output, tokens)], now);
    Require(scheduler.Enqueue(competing).Status == SchedulingStatus.Applied, "queue independent compute");
    var result = scheduler.Acquire(competing.Id, "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(30));
    Require(result.Status == expected && (expected != SchedulingStatus.Deferred || result.RefusedResource == output),
        "competing lease may use only free output tokens");
}
static void Require(bool pass, string message)
{
    if (!pass) throw new InvalidOperationException(message);
    Console.WriteLine("PASS " + message);
}
