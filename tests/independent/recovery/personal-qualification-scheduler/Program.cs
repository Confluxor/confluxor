using Confluxor.Core;
using Confluxor.Core.Scheduling;

var now = DateTimeOffset.UtcNow;
var store = new FixtureStore { Now = now };
var scheduler = new DurableScheduling(store);
var owner = Guid.NewGuid();
var workspace = Guid.NewGuid();
var probe = new PersonalProviderQualification(Guid.NewGuid(), workspace, owner, new("fixture", "synthetic-model"),
    new('a', 64), now, now.AddMinutes(2), 64);
var lease = TimeSpan.FromSeconds(45);
await store.TransactAsync(tx =>
{
    tx.BootstrapWorkspace(workspace, owner);
    tx.ChangeMemberCredit(workspace, owner, owner, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, null, "fixture"));
    foreach (var resource in new[] { new ResourceKey(ResourceKind.OutputTokens), new(ResourceKind.ConcurrentExecutions) })
    {
        tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, resource, 128));
        tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", resource, 128));
    }
    return true;
});
Check((await scheduler.EnqueuePersonalQualificationAsync(probe, () => false)).Status == SchedulingStatus.Denied,
    "missing qualification authority");
Check((await scheduler.EnqueuePersonalQualificationAsync(probe with { Owner = Guid.NewGuid() }, () => true)).Status ==
    SchedulingStatus.Denied, "foreign owner");
Check((await scheduler.EnqueuePersonalQualificationAsync(probe with { OutputTokens = 1025 }, () => true)).Status ==
    SchedulingStatus.Denied, "unbounded output");
var admitted = await scheduler.EnqueuePersonalQualificationAsync(probe, () => true);
Check(admitted.Status == SchedulingStatus.Applied && admitted.Job?.Work.MaximumClaims == 1, "one-claim admission");
Check((await scheduler.EnqueuePersonalQualificationAsync(probe, () => true)).Status == SchedulingStatus.AlreadyApplied,
    "same operation reconciles without new work");
Check((await scheduler.EnqueuePersonalQualificationAsync(probe with { OutputTokens = 32 }, () => true)).Status ==
    SchedulingStatus.Denied, "operation cannot be rebound");
Check((await scheduler.EligibleAsync()).IsEmpty, "qualification excluded from generic polling");
Check((await scheduler.EnqueueAsync(admitted.Job!.Work with { Id = Guid.NewGuid() })).Status == SchedulingStatus.Denied,
    "generic enqueue cannot use qualification work reference");
Check((await scheduler.AcquireAsync(probe.Operation, "worker", Guid.NewGuid(), lease)).Status ==
    SchedulingStatus.Denied, "ordinary claim cannot acquire qualification");
Check((await scheduler.AcquirePersonalQualificationAsync(probe, "worker", Guid.NewGuid(), lease, () => false)).Status ==
    SchedulingStatus.Denied, "revoked claim denied");
Check((await scheduler.AcquirePersonalQualificationAsync(probe with { Route = new("fixture", "wrong-model") }, "worker",
    Guid.NewGuid(), lease, () => true)).Status == SchedulingStatus.Denied, "route substitution denied");
Check((await scheduler.AcquirePersonalQualificationAsync(probe, "worker", Guid.NewGuid(), TimeSpan.FromMinutes(3),
    () => true)).Status == SchedulingStatus.Denied, "lease cannot outlive qualification");
var token = Guid.NewGuid();
var first = await scheduler.AcquirePersonalQualificationAsync(probe, "worker", token, lease, () => true);
Check(first.Status == SchedulingStatus.Applied && first.Job?.Claims == 1,
    $"exact claim ({first.Status}, {first.Reason}, {first.RefusedResource?.Kind})");
Check(store.Snapshot.Reservations.Any(r => r.JobId == probe.Operation && r.Reserved == 64), "tokens reserved");
Check((await scheduler.AcquirePersonalQualificationAsync(probe, "worker", token, lease, () => true)).Status ==
    SchedulingStatus.AlreadyApplied, "claim replay cannot acquire again");
Check((await scheduler.AcquirePersonalQualificationAsync(probe, "worker", Guid.NewGuid(), lease, () => true)).Status ==
    SchedulingStatus.Denied, "competing claim cannot acquire");
store.Now = now.AddMinutes(2);
Check((await new DurableScheduling(store).AcquirePersonalQualificationAsync(probe, "worker", Guid.NewGuid(), lease,
    () => true)).Status == SchedulingStatus.Denied, "expired operation refused after service restart");
Console.WriteLine("17 qualification scheduler checks passed.");

static void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
}

sealed class FixtureStore : IAtomicSchedulingStorage
{
    public DateTimeOffset Now { get; set; }
    public SchedulingSnapshot Snapshot { get; private set; } = SchedulingSnapshot.Empty;
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(Snapshot);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> action, CancellationToken token = default)
    {
        var tx = new SchedulingTransaction(Snapshot, Now);
        var result = action(tx);
        Snapshot = tx.Snapshot;
        return Task.FromResult(result);
    }
}
