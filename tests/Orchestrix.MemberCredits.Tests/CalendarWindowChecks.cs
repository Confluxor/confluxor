using Orchestrix.Core;
using Orchestrix.Core.Scheduling;

internal static class CalendarWindowChecks
{
    private static readonly DateTimeOffset March = new(2028, 3, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly ResourceKey Usd = new(ResourceKind.MonetarySpend, "USD");

    public static async Task RunAsync()
    {
        await CheckNewPolicyBeforeFirstDispatch();
        var store = new Store(March.AddMicroseconds(-1));
        var scheduler = new DurableScheduling(store);
        var slots = new ResourceKey(ResourceKind.ConcurrentExecutions);
        await Configure(CapacityScope.Global, slots, 4);
        await Configure(CapacityScope.Provider, slots, 4);
        var global = await Configure(CapacityScope.Global, Usd, 60);
        var provider = await Configure(CapacityScope.Provider, Usd, 50);
        var oldDay = await Configure(CapacityScope.Daily, Usd, 45, March.AddDays(-1), March);
        var oldMonth = await Configure(CapacityScope.Monthly, Usd, 45, March.AddMonths(-1), March);

        var running = await Enqueue(20);
        var prior = (await Claim(running)).Job!.Lease!;
        var intent = Guid.NewGuid();
        Check((await scheduler.DispatchAsync(prior, intent)).Status == SchedulingStatus.Applied, "last UTC microsecond dispatch");
        var waiting = await Enqueue(10);
        var beforeMidnight = (await Claim(waiting)).Job!.Lease!;
        await Amounts(oldDay, 0, 30);
        await Amounts(oldMonth, 0, 30);

        store.Now = March;
        var denied = await scheduler.DispatchAsync(beforeMidnight, Guid.NewGuid());
        Check(denied.Status == SchedulingStatus.Deferred && denied.Job is { DispatchId: null, Lease: null },
            "midnight must fence an undispatched previous-window claim");
        Check((await scheduler.DispatchAsync(beforeMidnight, Guid.NewGuid())).Reason == SchedulingReason.StaleLease,
            "previous-window token remains fenced");
        await Amounts(oldDay, 0, 20);
        await Amounts(oldMonth, 0, 20);
        Check((await Claim(waiting)).Reason == SchedulingReason.MissingCapacity, "absent daily and monthly replacements");
        var newDay = await Configure(CapacityScope.Daily, Usd, 25, March, March.AddDays(1));
        Check((await Claim(waiting)).Reason == SchedulingReason.MissingCapacity, "a new day cannot substitute for a missing month");
        var newMonth = await Configure(CapacityScope.Monthly, Usd, 26, March, March.AddMonths(1));
        var retry = (await Claim(waiting)).Job!.Lease!;
        Check(retry.Epoch == beforeMidnight.Epoch + 1, "fresh epoch with new period reservations");
        await Amounts(newDay, 0, 10);
        await Amounts(newMonth, 0, 10);
        await Amounts(oldDay, 0, 20);

        // Reopen from durable state after lease expiry and keep unknown old-window exposure across restart.
        store = new Store(March.AddMinutes(5), await store.ReadAsync());
        scheduler = new DurableScheduling(store);
        Check(await scheduler.RecoverAsync() == 2, "recover executing and undispatched jobs");
        Check((await scheduler.DispatchAsync(prior, intent)).Status == SchedulingStatus.AlreadyApplied, "lost acknowledgement replay");
        Check((await scheduler.ReconcileAsync(Evidence(true, null))).Reason == SchedulingReason.UnknownConsumption,
            "terminal receipt with unknown spend retains its holds");
        await Amounts(global, 0, 20);
        await Amounts(provider, 0, 20);
        await Amounts(oldDay, 0, 20);
        await Amounts(oldMonth, 0, 20);
        await Amounts(newDay, 0, 0);
        await Amounts(newMonth, 0, 0);

        var actual = Evidence(true, 48);
        Check((await scheduler.ReconcileAsync(actual)).Reason == SchedulingReason.ResourceOverrun, "late attributable overrun");
        Check((await scheduler.ReconcileAsync(actual)).Status == SchedulingStatus.AlreadyApplied, "exact receipt replay");
        Check((await scheduler.ReconcileAsync(actual with { Observations = [new(Usd, 47)] })).Status == SchedulingStatus.Conflict,
            "same receipt identity with conflicting spend");
        Check((await scheduler.ReconcileAsync(Evidence(true, 47))).Status == SchedulingStatus.Conflict,
            "fresh receipt identity cannot overwrite a known charge");
        await Amounts(global, 48, 0);
        await Amounts(provider, 48, 0);
        await Amounts(oldDay, 48, 0);
        await Amounts(oldMonth, 48, 0);
        await Amounts(newDay, 0, 0);
        await Amounts(newMonth, 0, 0);
        Check((await Claim(waiting)).Reason == SchedulingReason.CapacityExhausted, "old overrun constrains new shared provider headroom");
        var remainder = await Enqueue(2);
        var futureProvider = await Configure(CapacityScope.Provider, Usd, 1, store.Now.AddSeconds(1), March.AddDays(1));
        var finalAdmission = await Claim(remainder);
        Check(finalAdmission.Status == SchedulingStatus.Applied, "remaining shared provider headroom");
        await Amounts(newDay, 0, 2);
        await Amounts(newMonth, 0, 2);
        store.Now = store.Now.AddSeconds(1);
        Check((await scheduler.DispatchAsync(finalAdmission.Job!.Lease!, Guid.NewGuid())).Status == SchedulingStatus.Deferred,
            "newly active provider window also requires a reservation before dispatch");
        Check((await Claim(remainder)).Reason == SchedulingReason.CapacityExhausted, "overlapping provider ceiling");
        await Amounts(futureProvider, 0, 0);
        Console.WriteLine("PASS UTC leap-day and month rollover, lease fencing, retained uncertainty, attributable overrun and replay");

        SettlementEvidence Evidence(bool terminal, decimal? amount) =>
            new(Guid.NewGuid(), running, terminal, [new(Usd, amount)], "synthetic-charge");
        Task<SchedulingResult> Claim(Guid job) => scheduler.AcquireAsync(job, "worker", Guid.NewGuid(), TimeSpan.FromMinutes(2));
        async Task<Guid> Configure(CapacityScope scope, ResourceKey key, decimal limit,
            DateTimeOffset? start = null, DateTimeOffset? end = null)
        {
            var id = Guid.NewGuid();
            var account = new CapacityDefinition(id, scope, scope == CapacityScope.Provider ? "provider" : null,
                key, limit, StartsAt: start, EndsAt: end);
            Check((await scheduler.ConfigureAsync(account)).Status == SchedulingStatus.Applied, "configure " + scope);
            return id;
        }
        async Task<Guid> Enqueue(decimal amount)
        {
            var id = Guid.NewGuid();
            var work = new ScheduledWork(id, "provider", "task", "project", "reference", "v1", ExecutionFunding.MeteredMonetary,
                [new(Usd, amount)], store.Now);
            Check((await scheduler.EnqueueAsync(work)).Status == SchedulingStatus.Applied, "enqueue");
            return id;
        }
        async Task Amounts(Guid id, decimal consumed, decimal held)
        {
            var account = (await store.ReadAsync()).Accounts.Single(row => row.Definition.Id == id);
            Check((account.Consumed, account.Reserved) == (consumed, held), "unexpected " + account.Definition.Scope + " balance");
        }
    }

    private static void Check(bool condition, string contract)
    {
        if (!condition) throw new InvalidOperationException(contract);
    }
    private static async Task CheckNewPolicyBeforeFirstDispatch()
    {
        foreach (var expired in new[] { false, true })
        {
            var f = await Fixture.CreateAsync();
            var work = await f.Enqueue(4);
            var lease = (await f.Acquire(work.Id)).Job!;
            var definition = new CapacityDefinition(Guid.NewGuid(),
                expired ? CapacityScope.Daily : CapacityScope.Task, expired ? null : work.TaskId,
                Fixture.Money, 1, StartsAt: expired ? f.Time.AddDays(-1) : null,
                EndsAt: expired ? f.Time : null, TaskProjectId: expired ? null : work.ProjectId);
            if ((await f.Scheduler.ConfigureAsync(definition)).Status != SchedulingStatus.Applied)
                throw new Exception("Could not install the new policy series.");
            var result = await f.Dispatch(lease);
            if (result.Status != SchedulingStatus.Deferred || result.Job?.DispatchId is not null ||
                (await f.Balance()).ReservedUsd != 0)
                throw new Exception("A newly configured capacity series did not fence the first dispatch.");
            var next = await f.Acquire(work.Id);
            if (next.Reason != (expired ? SchedulingReason.MissingCapacity : SchedulingReason.CapacityExhausted))
                throw new Exception("Reacquisition did not enforce the new capacity policy.");
        }
    }

}
