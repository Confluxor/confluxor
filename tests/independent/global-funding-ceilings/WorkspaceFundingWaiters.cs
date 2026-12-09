using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

internal static class WorkspaceFundingWaiters
{
    internal static async Task Run(Action<bool,string> check)
    {
        var now = new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        var tx = new SchedulingTransaction(SchedulingSnapshot.Empty, now);
        var scheduler = new DurableScheduling(new Store(tx));
        var money = new ResourceKey(ResourceKind.MonetarySpend,"USD");
        var prepaid = new ResourceKey(ResourceKind.PrepaidDebit,"USD");
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var actor = Guid.NewGuid();
        foreach (var workspace in new[] { first, second })
        {
            tx.BootstrapWorkspace(workspace,actor);
            tx.ChangeMemberCredit(workspace,actor,actor,new(Guid.NewGuid(),MemberCreditChange.EnrolPilot,null,"test enrollment"));
        }
        foreach (var resource in new[] {money,prepaid,new ResourceKey(ResourceKind.ConcurrentExecutions)})
        {
            var limit = resource.Kind == ResourceKind.ConcurrentExecutions ? 100 : 1;
            tx.Configure(new(Guid.NewGuid(),CapacityScope.Global,null,resource,limit));
            tx.Configure(new(Guid.NewGuid(),CapacityScope.Provider,"fixture",resource,limit));
        }
        async Task<Guid> Defer(Guid workspace,ResourceKey resource,ExecutionFunding funding)
        {
            var id = Guid.NewGuid();
            var task = id.ToString("N");
            var scope = new StepInputScope(workspace.ToString("D"),task,"v1");
            var work = new ScheduledWork(id,"fixture",task,"project","fixture","v1",funding,[new(resource,5)],now);
            var definition = new StepInputDefinition(1,"policy","fixture",WorkflowMode.Analyze,
                [WorkflowBoundary.Enqueue,WorkflowBoundary.Dispatch,WorkflowBoundary.Retry],
                [new("review","Reviewed?",TimeSpan.FromHours(1),[new(ContextOrigin.Repository,"fixture")],["yes"])]);
            var inputs = new ScheduledStepInputs(definition,new(scope,actor,actor,[]),"fixture",
                [new(scope,"review","yes",new(ContextOrigin.Repository,"fixture",now,"v1"))])
                {UsageQuote=new("fixture-v1",now.AddMinutes(-1),now.AddHours(1),5,true)};
            if ((await scheduler.EnqueueWorkspaceAsync(work,inputs)).Status != SchedulingStatus.Applied) throw new InvalidDataException("enqueue");
            var result = tx.Acquire(id,"fixture",Guid.NewGuid(),TimeSpan.FromSeconds(30));
            if (result.Status != SchedulingStatus.Deferred || result.Reason != SchedulingReason.CapacityExhausted)
                throw new InvalidDataException($"expected capacity refusal, received {result.Status} {result.Reason}");
            return id;
        }
        var selected = await Defer(first,money,ExecutionFunding.MeteredMonetary);
        var foreign = await Defer(second,money,ExecutionFunding.MeteredMonetary);
        var otherFunding = await Defer(first,prepaid,ExecutionFunding.PrepaidMonetaryCredit);
        var before = tx.Snapshot.Jobs.ToDictionary(job=>job.Work.Id);
        var result = await scheduler.ConfigureWorkspaceFundingAsync(first,actor,
            CapacityDefinition.WorkspaceFunding(Guid.NewGuid(),first,money,20),default);
        var after = tx.Snapshot.Jobs.ToDictionary(job=>job.Work.Id);
        check(result.Status == SchedulingStatus.Applied && after[selected].EligibleAt == now &&
            after[selected].Version == before[selected].Version + 1,"new workspace allocation wakes its matching deferred work");
        check(after[foreign] == before[foreign],"another workspace's deferred eligibility and version remain identical");
        check(after[otherFunding] == before[otherFunding],"another funding source in the same workspace remains identical");
    }

    private sealed class Store(SchedulingTransaction tx) : IAtomicSchedulingStorage
    {
        public Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> change,CancellationToken token = default) => Task.FromResult(change(tx));
        public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(tx.Snapshot);
    }
}
