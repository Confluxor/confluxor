#:project ../../../src/Orchestrix.Core/Orchestrix.Core.csproj

using System.Collections.Immutable;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
var owner = Guid.NewGuid();
var requester = Guid.NewGuid();
var delegateId = Guid.NewGuid();
var newOwner = Guid.NewGuid();
var scope = new StepInputScope("workspace", "csv", "revision");
var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
var archived = new StepInputRequirement("archived", "Include archives?", TimeSpan.FromHours(1),
    [new(ContextOrigin.Repository, "csv-policy"), new(ContextOrigin.OwnerDecision, "question-answer")], ["yes", "no"]);
var headings = archived with { Key = "headings", Question = "Include headings?" };

foreach (var mode in Enum.GetValues<WorkflowMode>())
{
    var store = new SnapshotStore(now);
    var scheduling = new DurableScheduling(store);
    await scheduling.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Global, null, concurrency, 1));
    await scheduling.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", concurrency, 1));
    var definition = new StepInputDefinition(1, "workflow", "export", mode,
        Enum.GetValues<WorkflowBoundary>().ToImmutableArray(), [archived, headings]);
    var inputs = new ScheduledStepInputs(definition, new(scope, requester, owner, [delegateId]), "savepoint", []);
    var work = new ScheduledWork(Guid.NewGuid(), "fixture", scope.Task, null, "ref", scope.Revision,
        ExecutionFunding.Subscription, [], now);
    var paused = await scheduling.EnqueueGovernedAsync(work, inputs);
    Check(paused.Status == SchedulingStatus.Deferred && paused.Job?.State == ScheduledState.AwaitingClarification);

    store = new SnapshotStore(now, await scheduling.ReadAsync());
    scheduling = new DurableScheduling(store);
    Check((await scheduling.EnqueueGovernedAsync(work, inputs)).Status == SchedulingStatus.AlreadyApplied);
    Check((await scheduling.EnqueueGovernedAsync(work, inputs)).Status == SchedulingStatus.AlreadyApplied);
    Check((await scheduling.ReadAsync()).Clarifications.Count(e => e.Kind == ClarificationEventKind.Opened) == 1);
    Check(await scheduling.RecoverAsync() == 0 && (await scheduling.EligibleAsync()).IsEmpty);

    var version = paused.Job!.Version;
    var values = new Dictionary<string, string> { ["archived"] = "no" };
    foreach (var unrelated in new[] { requester, Guid.NewGuid(), Guid.NewGuid() })
        Check((await store.TransactAsync(tx => tx.AnswerQuestion(work.Id, version, scope, unrelated, values))).Status ==
            SchedulingStatus.Denied);
    Check((await store.TransactAsync(tx => tx.AnswerQuestion(work.Id, version, scope with { Revision = "stale" }, owner, values))).Status ==
        SchedulingStatus.Denied);

    var partial = await store.TransactAsync(tx => tx.AnswerQuestion(work.Id, version, scope, owner, values));
    Check(partial.Status == SchedulingStatus.Deferred);
    var followUp = await store.TransactAsync(tx => tx.ReadQuestion(work.Id, scope, owner));
    Check(followUp?.Gaps.Single().Key == "headings");
    var assigned = await store.TransactAsync(tx => tx.AssignQuestion(work.Id, partial.Job!.Version, scope, owner, newOwner, []));
    version = assigned.Job!.Version;
    var remaining = new Dictionary<string, string> { ["headings"] = "yes" };
    Check((await store.TransactAsync(tx => tx.AnswerQuestion(work.Id, version, scope, delegateId, remaining))).Status ==
        SchedulingStatus.Denied);
    var answer = await store.TransactAsync(tx => tx.AnswerQuestion(work.Id, version, scope, newOwner, remaining));
    Check(answer.Status == SchedulingStatus.Applied);
    Check((await store.TransactAsync(tx => tx.AnswerQuestion(work.Id, version, scope, newOwner, remaining))).Status !=
        SchedulingStatus.Applied);
    var history = (await scheduling.ReadAsync()).Clarifications;
    Check(history.Last().Inputs.Checkpoint == "savepoint" && history.Count(e => e.Kind == ClarificationEventKind.Answered) == 1);
    Check(history.Single(e => e.Kind == ClarificationEventKind.Opened).Inputs.Authority.Owner == owner);
    var lease = await scheduling.AcquireAsync(work.Id, "worker", Guid.NewGuid(), TimeSpan.FromMinutes(1));
    Check(lease.Status == SchedulingStatus.Applied);
    Check((await scheduling.DispatchAsync(lease.Job!.Lease!, Guid.NewGuid())).Status == SchedulingStatus.Denied);
    Check((await scheduling.CancelAsync(work.Id)).Job?.State == ScheduledState.Cancelled);
    Check((await scheduling.DispatchGovernedAsync(lease.Job!, Guid.NewGuid(), history.Last().Inputs)).Status != SchedulingStatus.Applied);
    Check((await scheduling.ReadAsync()).Reservations.All(r => r.Held == 0 && r.Actual == 0));

    var documented = inputs with { Evidence = [
        new(scope, "archived", "no", new(ContextOrigin.Repository, "csv-policy", now, "policy")),
        new(scope, "headings", "yes", new(ContextOrigin.Repository, "csv-policy", now, "policy"))
    ] };
    var tool = new ManagedToolRequest(ManagedToolOperation.SyntheticRun, ExecutionAccess.None);
    Check(new ManagedToolSession([], [new(ManagedToolOperation.SyntheticRun)], inputs, new FixtureClock(now)).Invoke(tool).Status ==
        ManagedToolStatus.Denied);
    Check(new ManagedToolSession([], [new(ManagedToolOperation.SyntheticRun)], documented, new FixtureClock(now)).Invoke(tool).Status ==
        ManagedToolStatus.Succeeded);
    var next = work with { Id = Guid.NewGuid() };
    Check((await scheduling.EnqueueGovernedAsync(next, documented)).Job?.State == ScheduledState.Queued);
    var second = await scheduling.AcquireAsync(next.Id, "worker", Guid.NewGuid(), TimeSpan.FromMinutes(1));
    Check(documented.Evaluate(WorkflowBoundary.Dispatch, now).Citations.Length == 2);
    var dispatchId = Guid.NewGuid();
    Check((await scheduling.DispatchGovernedAsync(second.Job!, dispatchId, documented)).Job?.State == ScheduledState.Dispatching);
    Check((await scheduling.DispatchGovernedAsync(second.Job!, dispatchId, documented)).Status == SchedulingStatus.AlreadyApplied);
    Check((await scheduling.CancelAsync(next.Id)).Job?.State == ScheduledState.ReconciliationRequired);
    Check((await scheduling.ReadAsync()).Reservations.Any(r => r.JobId == next.Id && r.Held > 0));

    var waiting = await scheduling.EnqueueGovernedAsync(work with { Id = Guid.NewGuid() }, inputs);
    await scheduling.CancelAsync(waiting.Job!.Work.Id);
    Check((await store.TransactAsync(tx => tx.AnswerQuestion(waiting.Job!.Work.Id, waiting.Job.Version, scope, owner, values)))
        .Status != SchedulingStatus.Applied);
}
Console.WriteLine("PASS CoreClarificationChecks scenario");
return 0;

static void Check(bool condition)
{
    if (!condition) throw new InvalidOperationException("Clarification contract failed.");
}

sealed class SnapshotStore(DateTimeOffset now, SchedulingSnapshot? initial = null) : IAtomicSchedulingStorage
{
    private SchedulingSnapshot snapshot = initial ?? SchedulingSnapshot.Empty;

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default)
    {
        lock (this)
        {
            var transaction = new SchedulingTransaction(snapshot, now);
            var result = transition(transaction);
            snapshot = transaction.Snapshot;
            return Task.FromResult(result);
        }
    }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(snapshot);
}

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
