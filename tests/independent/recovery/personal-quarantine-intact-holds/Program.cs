using System.Collections.Immutable;
using Confluxor.Core;
using Confluxor.Core.Scheduling;

var now = DateTimeOffset.FromUnixTimeSeconds(1790000000);
var store = new Store { Now = now };
var scheduler = new DurableScheduling(store);
var owner = Guid.NewGuid();
var workspace = Guid.NewGuid();
var old = new PersonalProviderQualification(Guid.NewGuid(), workspace, owner, new("fixture", "model"),
    new('a', 64), now, now.AddMinutes(2), 64);
var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
var output = new ResourceKey(ResourceKind.OutputTokens);
await store.TransactAsync(tx =>
{
    tx.BootstrapWorkspace(workspace, owner);
    tx.ChangeMemberCredit(workspace, owner, owner, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, null, "fixture"));
    foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
    {
        var id = scope == CapacityScope.Provider ? old.Route.ProviderId : null;
        tx.Configure(new(Guid.NewGuid(), scope, id, concurrency, 1));
        tx.Configure(new(Guid.NewGuid(), scope, id, output, 128));
    }
    return true;
});
Require((await scheduler.EnqueuePersonalQualificationAsync(old, () => true)).Status == SchedulingStatus.Applied);
var duration = TimeSpan.FromSeconds(45);
var leased = (await scheduler.AcquirePersonalQualificationAsync(old, "worker", Guid.NewGuid(), duration, () => true)).Job!;
var dispatch = Guid.NewGuid();
var bound = new ProviderDispatchBinding(workspace, owner, old.Operation, dispatch, leased.Lease!.Epoch,
    old.Route.ProviderId, old.Route.Model, ExecutionFunding.Subscription, old.Qualification, null, leased.Work.WorkVersion, "")
    { PersonalProviderManagedSubscription = true };
var inputs = store.Snapshot.Clarifications.Single(e => e.JobId == old.Operation).Inputs;
var dispatchGoverned = typeof(SchedulingTransaction).GetMethod("DispatchGoverned",
    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
Require((await store.TransactAsync(tx => (SchedulingResult)dispatchGoverned.Invoke(tx,
    [leased, dispatch, inputs, bound, false, false])!)).Status == SchedulingStatus.Applied);
Require((await store.TransactAsync(tx => tx.Cancel(old.Operation))).Job?.State == ScheduledState.ReconciliationRequired);
var historic = store.Snapshot.Reservations.Where(row => row.JobId == old.Operation).ToArray();
var plan = new PersonalQualificationQuarantine(1, owner, workspace, old.Route.ProviderId, old.Operation,
    dispatch, old.Qualification, new('c', 64));
var next = old with { Operation = Guid.NewGuid() };
Require((await scheduler.EnqueuePersonalQualificationAsync(next, () => true)).Status == SchedulingStatus.Applied);
var baseline = store.Snapshot;
store.Now = now.AddSeconds(46);
store.Plan = plan;
// Keep the original signed reservation amounts and match the account totals, but
// simulate a lost token hold in recovered durable state. Occupancy is still held.
var tokenAccount = baseline.Accounts.Single(a =>
    a.Definition.Scope == CapacityScope.Provider && a.Definition.Resource == output);
var tokenRow = baseline.Reservations.Single(r => r.JobId == old.Operation && r.AccountId == tokenAccount.Definition.Id);
store.Snapshot = baseline with
{
    Accounts = baseline.Accounts.Select(a => a == tokenAccount ? a with { Reserved = a.Reserved - 1 } : a).ToImmutableArray(),
    Reservations = baseline.Reservations.Select(r => r == tokenRow ? r with { Held = r.Held - 1 } : r).ToImmutableArray()
};
var impaired = store.Snapshot.Reservations;
if ((await scheduler.AcquirePersonalQualificationAsync(next, "worker", Guid.NewGuid(), duration, () => true)).Status
        != SchedulingStatus.Deferred)
    throw new InvalidOperationException("A missing token hold allowed isolation of the quarantined occupancy.");
Require(store.Snapshot.Reservations.SequenceEqual(impaired));
Console.WriteLine("PASS refuses expired occupancy isolation when a token hold is impaired");

store.Snapshot = baseline;
var bigger = next with { Operation = Guid.NewGuid(), OutputTokens = 65 };
Require((await scheduler.EnqueuePersonalQualificationAsync(bigger, () => true)).Status == SchedulingStatus.Applied);
Require((await scheduler.AcquirePersonalQualificationAsync(bigger, "worker", Guid.NewGuid(), duration, () => true)).RefusedResource == output);
Require((await scheduler.AcquirePersonalQualificationAsync(next, "worker", Guid.NewGuid(), duration, () => true)).Status == SchedulingStatus.Applied);
Require(store.Snapshot.Reservations.Where(row => row.JobId == old.Operation).SequenceEqual(historic));
Require(store.Snapshot.Jobs.Single(j => j.Work.Id == old.Operation).State == ScheduledState.ReconciliationRequired);
Require((await scheduler.AcquirePersonalQualificationAsync(old, "worker", Guid.NewGuid(), duration, () => true)).Status == SchedulingStatus.Denied);
Console.WriteLine("PASS expired local occupancy isolation preserves original holds, token ceilings and replay refusal");

static void Require(bool test)
{
    if (!test) throw new InvalidOperationException("Qualification quarantine regression failed.");
}

sealed class Store : IAtomicSchedulingStorage
{
    public DateTimeOffset Now { get; set; }
    public PersonalQualificationQuarantine? Plan { get; set; }
    public SchedulingSnapshot Snapshot { get; set; } = SchedulingSnapshot.Empty;
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(Snapshot);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> action, CancellationToken token = default)
    {
        var tx = new SchedulingTransaction(Snapshot, Now)
            { QualificationQuarantine = Plan, QualificationQuarantineCurrent = () => true };
        var result = action(tx);
        Snapshot = tx.Snapshot;
        return Task.FromResult(result);
    }
}
