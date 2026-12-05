using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

// Direct repository fault test isolated from the published-worker dataset.
internal static class IncidentDeliveryChecks
{
    internal static async Task RunAsync(PostgreSqlOrchestrationPersistence store)
    {
        var workspace=Guid.NewGuid();
        var actor=Guid.NewGuid();
        var rule=new OperationalRule(Guid.NewGuid(),1,OperationalMetric.HeldUsd,true,3600,1,10,true,1,300);
        var now=DateTimeOffset.UtcNow;
        var ct=CancellationToken.None;
        Check(await store.TransactAsync(tx=>tx.BootstrapWorkspace(workspace,actor))==SchedulingStatus.Applied);
        Check(await store.AddIncidentPolicyAsync(workspace,actor,rule,ct));
        Check(!await store.AddIncidentPolicyAsync(workspace,Guid.NewGuid(),rule with {Version=2},ct));
        var destination=new FixtureSink(workspace);
        Check(await store.EvaluateIncidentAsync(workspace,rule,new(12,1,now),now,ct));
        for(var i=0;i<32 && destination.Attempts==0;i++) await store.DeliverIncidentAsync(destination,ct);
        var afterFailure=(await store.IncidentHistoryAsync(workspace,rule.Rule,ct)).Single();
        Check(afterFailure is {DeliveryAttempts:1,DeliveryStatus:"Retry",DeliveredAt:null});
        await Task.Delay(TimeSpan.FromSeconds(2.2));
        for(var i=0;i<32 && destination.Attempts<2;i++) await store.DeliverIncidentAsync(destination,ct);
        var afterRetry=(await store.IncidentHistoryAsync(workspace,rule.Rule,ct)).Single();
        Check(afterRetry is {DeliveryAttempts:2,DeliveryStatus:"Delivered",DeliveredAt:not null});
        Check(destination.Messages.Distinct().Count()==1);
        Check(await store.AddIncidentPolicyAsync(workspace,actor,rule with {Version=2,Enabled=false},ct));
        Console.WriteLine("2 delivery attempts, 1 stable notification identity, retry acknowledged");
    }

    private static void Check(bool ok)
    {
        if(!ok) throw new InvalidOperationException("Notification adapter retry contract failed.");
    }

    private sealed class FixtureSink(Guid workspace) : IIncidentNotificationSink
    {
        internal List<IncidentDelivery> Messages { get; }=[];
        internal int Attempts=>Messages.Count;
        public Task DeliverAsync(IncidentDelivery notification,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(notification.Workspace!=workspace) return Task.CompletedTask;
            Messages.Add(notification);
            if(Attempts==1) throw new IOException("Disposable destination unavailable.");
            return Task.CompletedTask;
        }
    }
}
