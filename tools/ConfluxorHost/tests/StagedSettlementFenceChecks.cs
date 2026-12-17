#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../../../src/Confluxor.Core/Confluxor.Core.csproj

using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

var now = DateTimeOffset.UnixEpoch.AddHours(1);
var workspace = Guid.NewGuid();
var actor = Guid.NewGuid();
var task = Guid.NewGuid().ToString("D");
var run = Guid.NewGuid();
var authorId = Guid.NewGuid();
var reviewId = Guid.NewGuid();
var authorDispatch = Guid.NewGuid();
var policy = new string('a', 64);
var source = new string('b', 64);
const decimal maximum = 0.025m;
const decimal debit = 0.014m;
const string provider = "synthetic-provider";
var money = new ResourceKey(ResourceKind.MonetarySpend, "USD");
var output = new ResourceKey(ResourceKind.OutputTokens);
var concurrent = new ResourceKey(ResourceKind.ConcurrentExecutions);
var allowance = new ResourceKey(ResourceKind.MemberAllowanceUsd);
int passed = 0;
var seed = new SchedulingTransaction(SchedulingSnapshot.Empty, now);
seed.BootstrapWorkspace(workspace, actor);
Check(seed.ChangeMemberCredit(workspace, actor, actor, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, maximum, "synthetic"))
    == SchedulingStatus.Applied, "the isolated fixture opens a bounded member allowance");
seed.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, concurrent, 2));
seed.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, output, 512));
seed.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, money, maximum));
seed.Configure(new(Guid.NewGuid(), CapacityScope.Provider, provider, concurrent, 2));
seed.Configure(new(Guid.NewGuid(), CapacityScope.Provider, provider, money, maximum));
var scope = new StepInputScope(workspace.ToString("D"), task, "synthetic-revision");
var definition = new StepInputDefinition(1, policy, "build", WorkflowMode.Build,
    [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch, WorkflowBoundary.Retry],
    [new("source", "Pinned source", TimeSpan.FromMinutes(5), [new(ContextOrigin.Repository, "repo")], [source])]);
var graph = new EngineeringStageGraph(1, false, [.. EngineeringStageGraph.Roles(false).Select(role =>
    role == "author" ? new EngineeringStageGrant(role, provider, "model", ExecutionFunding.MeteredMonetary, maximum, 128)
        : new EngineeringStageGrant(role, provider, "model", ExecutionFunding.Local, 0, 128))]);
var quote = new MemberUsageQuote("synthetic", now.AddMinutes(-1), now.AddMinutes(5), maximum, true);
var inputs = new ScheduledStepInputs(definition, new(scope, actor, actor, []), "synthetic",
    [new(scope, "source", source, new(ContextOrigin.Repository, "repo", now, source))])
{
    MembershipRevision = 1, EngineeringPolicyDigest = policy, StageGraph = graph, UsageQuote = quote with { MaximumUsd = 0 }
};
var authorInputs = StageInputs("author") with { UsageQuote = quote };
var reviewInputs = StageInputs("review");
var parentCheckpoint = new ClarificationEvent(Guid.NewGuid(), run, 1, ClarificationEventKind.Registered, now, actor, inputs, []);
var parentWork = new ScheduledWork(run, provider, task, null, "generated", scope.Revision, ExecutionFunding.Local, [], now);
var parent = new ScheduledJob(parentWork, ScheduledState.Queued, now, now, 0, 1, Governed: true);
var authorWork = StageWork(authorId, "author", ExecutionFunding.MeteredMonetary, [new(output, 128), new(money, maximum)]);
var author = new ScheduledJob(authorWork, ScheduledState.Dispatching, now, null, 1, 2,
    new(authorId, "worker", Guid.NewGuid(), 1), now.AddMinutes(2), authorDispatch, Governed: true);
var reviewer = new ScheduledJob(StageWork(reviewId, "review", ExecutionFunding.Local, [new(output, 128)]),
    ScheduledState.Queued, now, now, 0, 1, Governed: true);
var accounts = seed.Snapshot.Accounts.Select(account => account with { Reserved = Hold(account.Definition.Resource) }).ToArray();
var ledger = new SchedulingTransaction(seed.Snapshot with
{
    Accounts = [.. accounts],
    Reservations = [.. accounts.Select(account => new ResourceReservation(authorId, 1,
        account.Definition.Id, account.Reserved, account.Reserved, null))],
    Jobs = [parent, author, reviewer],
    Clarifications = [parentCheckpoint, new(Guid.NewGuid(), authorId, 1, ClarificationEventKind.Registered, now, actor, authorInputs, []),
        new(Guid.NewGuid(), authorId, 2, ClarificationEventKind.Dispatched, now, actor, authorInputs, []),
        new(Guid.NewGuid(), reviewId, 1, ClarificationEventKind.Registered, now, actor, reviewInputs, [])]
}, now);
var authorReference = $"execution:{authorDispatch:N}";
Check(ledger.Reconcile(new(Guid.NewGuid(), authorId, true, [new(output, 20)], authorReference))
    .Job is { State: ScheduledState.ReconciliationRequired, Reason: SchedulingReason.UnknownConsumption },
    "terminal author output without a confirmed debit keeps the hold");
Check(ledger.Snapshot.Reservations.Any(r => r.JobId == authorId && r.Held == maximum),
    "the unsettled author remains reserved against the campaign accounts");
var whileUncertain = new SchedulingTransaction(ledger.Snapshot, now);
var reviewLease = AcquireReviewer(whileUncertain);
var reviewDispatch = Guid.NewGuid();
Check(new SchedulingMutation.GovernedDispatch(reviewLease, reviewDispatch, reviewInputs).Apply(whileUncertain).Status == SchedulingStatus.Denied &&
    whileUncertain.Snapshot.Jobs.Single(j => j.Work.Id == reviewId).DispatchId is null,
    "the review cannot dispatch against a terminal author with unknown cost");

Check(ledger.Reconcile(new(Guid.NewGuid(), authorId, true, [new(money, debit)], authorReference))
    .Job is { State: ScheduledState.Completed, Reason: SchedulingReason.None },
    "the same author finishes once the original debit is reconciled");
var settled = ledger.Snapshot;
var authority = EngineeringRunEvidence.FromSnapshot(settled, authorId);
Check(authority.ConfirmsGeneratedStage(parent, parentCheckpoint, "author", authorDispatch),
    "the exact nonconflicting author settlement qualifies its stage");
Check(!authority.ConfirmsGeneratedStage(parent, parentCheckpoint, "review") &&
    !authority.ConfirmsGeneratedStage(parent, parentCheckpoint, "author", Guid.NewGuid()),
    "a receipt cannot substitute for another role or dispatch");
reviewLease = AcquireReviewer(ledger);
Check(new SchedulingMutation.GovernedDispatch(reviewLease, reviewDispatch, reviewInputs).Apply(ledger).Status == SchedulingStatus.Applied &&
    ledger.MayBeginProviderHandoff(reviewLease.Lease!, reviewDispatch),
    "a correctly settled author permits the reviewer to reach the launch boundary");

var conflict = new SettlementEvidence(Guid.NewGuid(), authorId, true, [new(money, debit)],
    $"Execution:{Guid.NewGuid():N}");
Check(ledger.Reconcile(conflict).Job is { State: ScheduledState.Completed, Reason: SchedulingReason.None },
    "a contradictory receipt can coexist with a terminal job row without consuming twice");
Check(!ledger.MayBeginProviderHandoff(reviewLease.Lease!, reviewDispatch) &&
    !EngineeringRunEvidence.FromSnapshot(ledger.Snapshot, authorId).ConfirmsGeneratedStage(parent, parentCheckpoint, "author"),
    "a conflicting terminal reference withdraws reviewer launch authority");
Check(ledger.Snapshot.Accounts.Where(a => a.Definition.Resource == money || a.Definition.Resource == allowance)
    .All(a => a.Consumed == debit && a.Reserved == 0), "conflicting evidence leaves the original settled debit intact");

var beforeDispatch = new SchedulingTransaction(settled, now);
reviewLease = AcquireReviewer(beforeDispatch);
beforeDispatch.Reconcile(conflict);
Check(new SchedulingMutation.GovernedDispatch(reviewLease, reviewDispatch, reviewInputs).Apply(beforeDispatch).Status == SchedulingStatus.Denied,
    "a conflict after reviewer acquisition prevents subsequent dispatch");
Check(EngineeringStageGraph.RequiredSettlements("review-revision", true)
    .SequenceEqual(new[] { "author", "coauthor", "review", "author-revision" }),
    "a later review also requires every original paid stage to remain settled");
Console.WriteLine($"PASS Staged settlement fence ({passed} checks)");
return 0;

ScheduledStepInputs StageInputs(string role) => inputs with
{
    Definition = definition with { Mode = WorkflowMode.Analyze, Step = role },
    StageGraph = null
};

ScheduledWork StageWork(Guid id, string role, ExecutionFunding funding,
    System.Collections.Immutable.ImmutableArray<ResourceQuantity> resources) =>
    parentWork with { Id = id, WorkReference = $"v02-stage:{run:N}:{parentCheckpoint.Id:N}:{role}:{policy}", Funding = funding, Resources = resources };

decimal Hold(ResourceKey resource) => resource == concurrent ? 1 : resource == output ? 128 : maximum;

ScheduledJob AcquireReviewer(SchedulingTransaction tx) =>
    tx.Acquire(reviewId, "worker", Guid.NewGuid(), TimeSpan.FromMinutes(2)) is { Status: SchedulingStatus.Applied, Job: { } job }
        ? job : throw new InvalidOperationException("Fixture reviewer lease was denied.");

void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
    passed++;
}
