using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Observability;
using System.Text.Json;

internal static class SchedulerFunding
{
    internal static void Run(Action<bool, string> check)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (kind, funding) in new[]{(ResourceKind.MonetarySpend,ExecutionFunding.MeteredMonetary),
            (ResourceKind.PrepaidDebit,ExecutionFunding.PrepaidMonetaryCredit)})
        {
            var key = new ResourceKey(kind, "USD");
            var global = new CapacityDefinition(Guid.NewGuid(), CapacityScope.Global, null, key, 100);
            var provider = new CapacityDefinition(Guid.NewGuid(), CapacityScope.Provider, "fixture", key, 100);
            var job = new ScheduledWork(Guid.NewGuid(), "fixture", "funding-task", null, "funding-work", "v1", funding, [new(key, 11m)], now);
            var slots = new ResourceKey(ResourceKind.ConcurrentExecutions);
            var rows = new[]{new CapacityAccount(global,0,0){ManagedCeiling=10},new CapacityAccount(provider,0,0),
                new CapacityAccount(global with {Id=Guid.NewGuid(),Resource=slots},0,0),
                new CapacityAccount(provider with {Id=Guid.NewGuid(),Resource=slots},0,0)};
            var initial = SchedulingSnapshot.Empty with { Accounts = [.. rows] };
            var tx = new SchedulingTransaction(initial, now);
            tx.Enqueue(job);
            var held = tx.Acquire(job.Id, "worker", Guid.NewGuid(), TimeSpan.FromSeconds(30));
            check(held is { Status: SchedulingStatus.Deferred, Reason: SchedulingReason.CapacityExhausted } && tx.Snapshot.Reservations.IsEmpty,
                kind + " refuses over-ceiling reservation before any lease");
            var selected = tx.Snapshot with { Accounts = [rows[0] with { ManagedCeiling = 11 }, rows[1], rows[2], rows[3]] };
            tx = new SchedulingTransaction(selected, now);
            tx.WakeAfterCapacityIncrease(new HashSet<Guid> { Guid.NewGuid() }, funding);
            check(tx.Snapshot.Jobs.Single().EligibleAt == null, kind + " unrelated waiter remains unchanged");
            tx.WakeAfterCapacityIncrease(new HashSet<Guid> { job.Id }, funding);
            check(tx.Snapshot.Jobs.Single().EligibleAt == now, kind + " increased budget wakes matching waiter");
            var lease = tx.Acquire(job.Id, "worker", Guid.NewGuid(), TimeSpan.FromSeconds(30));
            check(lease.Status == SchedulingStatus.Applied && tx.Snapshot.Accounts.All(a => a.Reserved == (a.Definition.Resource == key ? 11 : 1) && a.Consumed == 0 && a.Definition.Limit == 100),
                kind + " actual scheduler reserves against both immutable accounts");
            _ = new SchedulingTransaction(tx.Snapshot, now);
            var signals = EvidenceProjection.Capacity(new(new(Guid.NewGuid(),Guid.NewGuid())),rows[0] with { ManagedCeiling=30 },
                1, now, new(kind, Currency:1)).ToArray();
            check(signals.Single(s=>s.Signal==Signal.CapacityLimit).Value==30 && rows[0].Definition.Limit==100 &&
                signals.Single(s=>s.Signal==Signal.CapacityReserved).Value==0, kind+" telemetry reflects the effective limit, retaining observed liabilities");
            var old = JsonSerializer.Serialize(new CapacityAccount(global, 0, 0));
            check(!old.Contains("ManagedCeiling") && !old.Contains("EffectiveLimit"), kind + " original snapshot shape retained without override");
        }
    }
}
