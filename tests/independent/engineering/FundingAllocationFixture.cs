using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Persistence.PostgreSql;

internal static class FundingAllocationFixture
{
    private const string Provider = "allocation-fixture";

    internal static async Task PrepareAsync(PostgreSqlOrchestrationPersistence store, Guid actor,
        Guid first, Guid second, Guid pool)
    {
        var money = new ResourceKey(ResourceKind.MonetarySpend, "USD");
        var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
        await store.TransactAsync(tx =>
        {
            Applied(tx.BootstrapWorkspace(first, actor));
            Applied(tx.BootstrapWorkspace(second, actor));
            Applied(tx.Configure(new(pool, CapacityScope.Global, null, money, 100)).Status);
            Applied(tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, Provider, money, 100)).Status);
            Applied(tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, Provider, concurrency, 4)).Status);
            return true;
        });

        var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).AddSeconds(-1);
        var task = "allocation-" + first.ToString("N");
        await store.RegisterTaskAsync(new(task, null, now), default);
        var scheduler = new DurableScheduling(store);
        var scope = new StepInputScope(first.ToString("D"), task, "v1");
        var definition = new StepInputDefinition(1, "v1", "fixture", WorkflowMode.Analyze, [WorkflowBoundary.Enqueue],
            [new("review", "Reviewed?", TimeSpan.FromMinutes(20), [new(ContextOrigin.Repository, Provider)], ["yes"])]);
        foreach (var cost in new[] { 20m, 35m })
        {
            var work = new ScheduledWork(Guid.NewGuid(), Provider, task, null, "allocation-reservation", "v1",
                ExecutionFunding.MeteredMonetary, [new(money, cost), new(new(ResourceKind.OutputTokens), 1)], now);
            var inputs = new ScheduledStepInputs(definition, new(scope, actor, actor, []), "allocation-fixture",
                [new(scope, "review", "yes", new(ContextOrigin.Repository, Provider, now, "v1"))]);
            Applied((await scheduler.EnqueueWorkspaceAsync(work, inputs)).Status);
            Console.WriteLine(work.Id.ToString("D"));
        }
    }

    internal static async Task ReserveAsync(PostgreSqlOrchestrationPersistence store, Guid job, bool contend)
    {
        var result = await store.TransactAsync(tx =>
        {
            var leased = tx.Acquire(job, Provider, Guid.NewGuid(), TimeSpan.FromMinutes(15));
            Applied(leased.Status);
            if (contend)
            {
                // The scheduler writer still holds the PostgreSQL transaction here.
                Console.WriteLine("reservation-ready");
                Console.Out.Flush();
                if (Console.ReadLine() != "commit") throw new InvalidDataException("Missing fixture release signal.");
            }
            return leased;
        });
        Applied(result.Status);
        Console.WriteLine("reservation-committed");
    }

    private static void Applied(SchedulingStatus status)
    {
        if (status != SchedulingStatus.Applied) throw new InvalidDataException($"Fixture scheduler status: {status}");
    }
}
