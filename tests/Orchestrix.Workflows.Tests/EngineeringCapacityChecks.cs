using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

internal static class EngineeringCapacityChecks
{
    internal static async Task RunAsync()
    {
        foreach (var dimension in new[] { "route", "shared", "workspace", "member", "rate" })
        {
            var store = new FixtureStore();
            var scheduler = new DurableScheduling(store);
            var requester = Guid.NewGuid();
            var workspace = Guid.NewGuid();
            var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
            var outputs = new ResourceKey(ResourceKind.OutputTokens);
            await scheduler.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Global, null, outputs, 100));
            await scheduler.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Global, null, concurrency, 8));
            foreach (var provider in new[] { "one", "two" })
                await scheduler.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Provider, provider, concurrency, 4));
            var limit = new EngineeringConcurrency("model", dimension == "route" ? 1 : 4,
                dimension == "shared" ? "pool" : null, dimension == "shared" ? 1 : null,
                dimension == "workspace" ? 1 : null, dimension == "member" ? 1 : null, dimension == "rate" ? 1 : null);
            var first = await Submit("one", workspace, requester);
            var second = await Submit(dimension is "route" or "rate" ? "one" : "two",
                dimension == "workspace" || dimension == "member" ? workspace : Guid.NewGuid(),
                dimension == "member" ? requester : Guid.NewGuid());
            var acquired = await Task.WhenAll(Acquire(first.Id), Acquire(second.Id));
            var lease = acquired.Single(r => r.Status == SchedulingStatus.Applied).Job!;
            var denied = acquired.Single(r => r.Status == SchedulingStatus.Deferred &&
                r.Reason == SchedulingReason.CapacityExhausted).Job!;
            var inputs = store.Snapshot.Clarifications.Last(e => e.JobId == lease.Work.Id).Inputs;
            if ((await scheduler.DispatchGovernedAsync(lease, Guid.NewGuid(), inputs)).Status != SchedulingStatus.Applied)
                throw new Exception("Unexpected dispatch refusal for " + dimension);
            await scheduler.CancelAsync(lease.Work.Id);
            await scheduler.WakeAsync(denied.Work.Id, store.Now);
            if ((await Acquire(denied.Work.Id)).Reason != SchedulingReason.CapacityExhausted)
                throw new Exception("Cancellation released uncertain " + dimension + " occupancy.");
            await scheduler.ReconcileAsync(new(Guid.NewGuid(), lease.Work.Id, true, [new(outputs, 1)], "actual-use"));
            if (dimension == "rate")
            {
                if ((await Acquire(denied.Work.Id)).Reason != SchedulingReason.CapacityExhausted)
                    throw new Exception("Settling a dispatch erased its one-minute start window.");
                store.Now = store.Now.AddMinutes(1);
            }
            if ((await Acquire(denied.Work.Id)).Status != SchedulingStatus.Applied)
                throw new Exception("Confirmed terminal use failed to release " + dimension + " occupancy.");

            async Task<ScheduledWork> Submit(string provider, Guid tenant, Guid member)
            {
                var scope = new StepInputScope(tenant.ToString("D"), Guid.NewGuid().ToString("D"), "r1");
                var work = new ScheduledWork(Guid.NewGuid(), provider, scope.Task, null, "fixture", scope.Revision,
                    ExecutionFunding.Local, [new(outputs, 2)], store.Now);
                var rule = new StepInputRequirement("base", "Which revision?", TimeSpan.FromMinutes(5),
                    [new(ContextOrigin.Repository, "fixture")], ["r1"]);
                var inputs = new ScheduledStepInputs(new(1,"v1","analyze",WorkflowMode.Analyze,
                    [WorkflowBoundary.Enqueue,WorkflowBoundary.Dispatch], [rule]), new(scope, member, member, []),
                    work.Id.ToString("N"), [new(scope, "base", "r1", new(ContextOrigin.Repository, "fixture", store.Now, "r1"))])
                    { Capacity = limit };
                if ((await scheduler.EnqueueGovernedAsync(work, inputs)).Status != SchedulingStatus.Applied)
                    throw new Exception("Governed capacity fixture admission failed.");
                return work;
            }

            Task<SchedulingResult> Acquire(Guid id) =>
                scheduler.AcquireAsync(id, "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(15));
        }
        Console.WriteLine("Engineering concurrency: 5 independently scoped lease and reconciliation journeys passed.");
    }
}
