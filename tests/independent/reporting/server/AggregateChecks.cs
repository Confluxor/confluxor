using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

internal static class AggregateChecks
{
    public static async Task<int> RunAsync()
    {
        var count=0;
        void Check(bool value,string label) { if(!value)throw new Exception("Aggregate: "+label);count++; }
        var repository=new DirectoryInfo(AppContext.BaseDirectory);
        while(repository is not null && !File.Exists(Path.Combine(repository.FullName,"Orchestrix.slnx"))) repository=repository.Parent;
        Check(repository is not null && ReportingConfiguration.Load(Path.Combine(repository.FullName,"deploy/reporting/public-settings.example.json")).Workspaces.Length==1,"shipped public example validates");
        var store=new AggregateScheduler();
        var workspace=Guid.NewGuid();var admin=Guid.NewGuid();
        var people=Enumerable.Range(0,10).Select(_=>Guid.NewGuid()).ToArray();
        await store.TransactAsync(tx=> {
            tx.BootstrapWorkspace(workspace,admin);
            foreach(var person in people) { tx.ChangeMembership(workspace,admin,person,0,MembershipChange.Invite);tx.ChangeMembership(workspace,person,person,1,MembershipChange.Accept); }
            return true;
        });
        store.Now=store.Now.AddDays(2);
        var source=new WorkSourceKey(workspace,Guid.NewGuid(),"aggregate-fixture");
        var tasks=await store.TransactAsync(tx=> {
            tx.ConfigureWorkSources([new(source,"fixture",TimeSpan.FromHours(1),people.ToImmutableArray())]);
            tx.ApplyWorkSourcePage(source,admin,0,new(people.Select((p,i)=>new SourceIssue((i+1).ToString(),"BUG-"+(i+1),"https://example.invalid/"+(i+1),store.Now,store.Now,"v1","Synthetic",null,"open",[(i+1).ToString()])).ToImmutableArray()),store.Now,null);
            foreach(var (person,i) in people.Select((p,i)=>(p,i))) tx.SetSourceMapping(source,admin,(i+1).ToString(),person,tx.ReadWorkSource(source,admin)!.Version);
            var capacity=new ResourceKey(ResourceKind.ConcurrentExecutions);
            tx.Configure(new(Guid.NewGuid(),CapacityScope.Global,null,capacity,20));
            tx.Configure(new(Guid.NewGuid(),CapacityScope.Provider,"fixture",capacity,20));
            return tx.ReadBacklog(workspace,admin,Guid.Empty,100)!.Value;
        });
        var runs=new Dictionary<Guid,Guid>();
        foreach(var task in tasks) {
            var authority=await store.TransactAsync(tx=>tx.ResolveBacklogAuthority(workspace,task.Id,task.Owner!.Value));
            var run=Guid.NewGuid();runs[task.Id]=run;
            var input=new ScheduledStepInputs(new(1,"v1","analyze",WorkflowMode.Analyze,Enum.GetValues<WorkflowBoundary>().ToImmutableArray(),
                [new("ready","Ready?",TimeSpan.FromHours(1),[new(ContextOrigin.Repository,"fixture")],["yes"])]),authority!,"fixture",
                [new(authority!.Scope,"ready","yes",new(ContextOrigin.Repository,"fixture",store.Now,"v1"))])
                {UsageQuote=new("fixture-v1",store.Now,store.Now.AddHours(1),0,true)};
            var result=await new DurableScheduling(store).EnqueueWorkspaceAsync(new(run,"fixture",task.Id.ToString("D"),workspace.ToString("D"),"fixture",task.Revision,
                ExecutionFunding.Local,[new(new(ResourceKind.ConcurrentExecutions),1)],store.Now),input);
            if(result.Status!=SchedulingStatus.Applied)throw new Exception("Aggregate governed admission failed");
        }
        Check(tasks.Length==10,"ten real governed admissions");
        var journal=new AggregateJournal(store);
        var policy=new ReportingWorkspace(workspace,"notice-v1","engineering",90,new(),
            people.Select(p=>new ReportingHuman(p,true)).Append(new(admin,true)).ToImmutableArray(),
            [new(admin,Aggregate:true,Export:true)],true);
        var service=new OutcomeReportingService(store,journal,new AggregateReceipts(),new(1,[policy]),clock:new AggregateClock(store));
        var week=new DateOnly(2026,11,30);
        var first=await service.ReadAsync(workspace,admin,"aggregate",null,week,default);
        Check(first is {State:"frozen",Report:not null,ReleaseId:not null},"positive aggregate released");
        Check(first!.Report!.Adoption.ActiveHumans==10 && first.Report.Adoption.EligibleHumans==11 && first.Report.Outcomes.Admitted==10,"distinct real admission counts");
        Check(first.Report.Tasks.IsEmpty && first.Report.Templates.IsEmpty && first.Report.Metering.Regimes.IsEmpty && first.Report.Suggestions.All(s=>s.Tasks.IsEmpty && s.Evidence.IsEmpty && s.Regime is null),"aggregate identifiers absent");
        var second=await service.ReadAsync(workspace,admin,"aggregate",null,week,default);
        Check(second?.ReleaseId==first.ReleaseId && journal.Rows.Count(e=>e.Kind==ReportingEntryKind.Release)==1,"stable release replay");
        var export=await service.ExportAsync(workspace,admin,week,default);
        Check(export is not null && export.DeliveryId==first.ReleaseId && export.AdmittedTasks==first.Report.Outcomes.Admitted && export.ActiveHumans==first.Report.Adoption.ActiveHumans,"export same release and counts");
        Check(await service.ExportAsync(workspace,people[0],week,default) is null,"export capability required");
        var disabled=new OutcomeReportingService(store,journal,new AggregateReceipts(),new(1,[policy with{ExportEnabled=false}]),clock:new AggregateClock(store));
        Check(await disabled.ExportAsync(workspace,admin,week,default) is null,"disabled export sends nothing");
        var sink=new AggregateSink();
        Check(await service.DeliverAsync(workspace,admin,week,sink,default) && await service.DeliverAsync(workspace,admin,week,sink,default) && sink.Calls==2 && sink.Deliveries==1,"authorized delivery has stable receiver deduplication key");
        Check(!await disabled.DeliverAsync(workspace,admin,week,sink,default) && sink.Calls==2,"disabled sink path never sends");
        Check(!await service.DeliverAsync(workspace,people[0],week,sink,default) && sink.Calls==2,"unauthorized sink path never sends");
        var unsupported=new AggregateSink(2);
        Check(!await service.DeliverAsync(workspace,admin,week,unsupported,default) && unsupported.Calls==0,"unknown sink version denied");

        // A new authorized correction for one person must never produce a precise before/after release.
        var item=tasks[0];var id=Guid.NewGuid();
        var signal=new OutcomeSignal(workspace,"human-review",id,1,store.Now,store.Now,item.Id,OutcomeSignalKind.Review,
            item.Owner,id,Review:new(OutcomeDisposition.Accepted,true,ReviewedMode:WorkflowMode.Analyze));
        journal.Rows.Add(new(workspace,id,ReportingEntryKind.Signal,Guid.NewGuid(),1,store.Now,
            JsonSerializer.Serialize(new ReportingEvidence(signal,runs[item.Id],item.Revision,null,null),AggregateJson.Default.ReportingEvidence)));
        Check((await service.ReadAsync(workspace,admin,"aggregate",null,week,default))?.State=="suppressed","single person change suppresses repeat release");
        Check(await service.ExportAsync(workspace,admin,week,default) is null,"suppression applies to export");
        // Even a fresh disclosure cannot reveal a singleton outcome through sufficient membership alone.
        var fresh=new OutcomeReportingService(store,new AggregateJournal(store){Rows=journal.Rows.Where(e=>e.Kind==ReportingEntryKind.Signal).ToList()},new AggregateReceipts(),new(1,[policy]),clock:new AggregateClock(store));
        Check((await fresh.ReadAsync(workspace,admin,"aggregate",null,week,default))?.State=="suppressed","singleton contributor outcome hidden");
        Check(await service.ReadAsync(Guid.NewGuid(),admin,"aggregate",null,week,default) is null,"cross workspace denied");
        Check((await service.ReadAsync(workspace,admin,"aggregate",null,week.AddDays(-98),default))?.State=="suppressed","outside retention suppressed");
        Check((await service.ReadAsync(workspace,people[0],"self",null,week,default))?.Report?.Tasks.All(t=>t.Requester==people[0])==true,"personal slice remains independent of aggregate suppression");
        Console.WriteLine($"T08 aggregate checks: {count} passed, 0 failed, 0 skipped.");
        return count;
    }
}
internal sealed class AggregateScheduler:IAtomicSchedulingStorage
{
    public DateTimeOffset Now=new(2026,11,30,0,0,0,TimeSpan.Zero);
    public SchedulingSnapshot Snapshot=SchedulingSnapshot.Empty;
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> change,CancellationToken cancellationToken=default) {lock(this){var tx=new SchedulingTransaction(Snapshot,Now);var value=change(tx);Snapshot=tx.Snapshot;return Task.FromResult(value);}}
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken=default)=>Task.FromResult(Snapshot);
}
internal sealed class AggregateClock(AggregateScheduler store):TimeProvider {public override DateTimeOffset GetUtcNow()=>store.Now;}
internal sealed class AggregateJournal(AggregateScheduler store):IReportingEvidenceStore
{
    public List<ReportingEntry> Rows=[];
    public Task<ImmutableArray<ReportingEntry>> ReadReportingAsync(Guid workspace,CancellationToken token)=>Task.FromResult(Rows.Where(e=>e.Workspace==workspace).ToImmutableArray());
    public Task<int> PruneReportingAsync(Guid workspace,DateTimeOffset cutoff,CancellationToken token)=>Task.FromResult(0);
    public Task<ReportingWriteStatus> AppendReportingAsync(ReportingEntry entry,long expected,Func<SchedulingTransaction,bool> authorize,CancellationToken token)=>store.TransactAsync(tx=>{
        if(!authorize(tx))return ReportingWriteStatus.Denied;
        var prior=Rows.FirstOrDefault(e=>e.Workspace==entry.Workspace && e.EventId==entry.EventId);
        if(prior is not null)return prior==entry?ReportingWriteStatus.AlreadyApplied:ReportingWriteStatus.Conflict;
        if(Rows.Where(e=>e.Workspace==entry.Workspace && e.Kind==entry.Kind && e.LogicalId==entry.LogicalId).Select(e=>e.Revision).DefaultIfEmpty().Max()!=expected)return ReportingWriteStatus.Conflict;
        Rows.Add(entry);return ReportingWriteStatus.Applied;
    },token);
}
internal sealed class AggregateReceipts:IOrchestrationPersistence
{
    public Task<HistoryPage<ExecutionRecord,HistoryCursor>> ReadExecutionHistoryAsync(string task,string? project,HistoryQuery query,CancellationToken token)=>Task.FromResult(new HistoryPage<ExecutionRecord,HistoryCursor>([],null));
    public Task<PersistenceWriteResult> RegisterProjectAsync(ProjectMetadata v,CancellationToken t)=>throw new NotSupportedException();
    public Task<PersistenceWriteResult> RegisterTaskAsync(TaskMetadata v,CancellationToken t)=>throw new NotSupportedException();
    public Task<PersistenceWriteResult> CreateExecutionAsync(ExecutionRecord v,CancellationToken t)=>throw new NotSupportedException();
    public Task<PersistenceWriteResult> StartExecutionAsync(Guid id,long v,Guid attempt,DateTimeOffset at,ImmutableArray<ExecutionStageEvidence> s,CancellationToken t)=>throw new NotSupportedException();
    public Task<PersistenceWriteResult> FinishExecutionAsync(Guid id,long v,DateTimeOffset at,ExecutionCompletion c,ImmutableArray<ExecutionStageEvidence> s,CancellationToken t)=>throw new NotSupportedException();
    public Task<PersistenceWriteResult> AppendQuotaObservationAsync(ProviderQuotaObservation v,CancellationToken t)=>throw new NotSupportedException();
    public Task<ExecutionRecord?> GetExecutionAsync(Guid id,CancellationToken t)=>throw new NotSupportedException();
    public Task<HistoryPage<PersistedStageEvidence,StageHistoryQuery>> ReadStageHistoryAsync(Guid id,StageHistoryQuery q,CancellationToken t)=>throw new NotSupportedException();
    public Task<HistoryPage<ProviderQuotaObservation,HistoryCursor>> ReadQuotaHistoryAsync(string p,HistoryQuery q,CancellationToken t)=>throw new NotSupportedException();
}
[JsonSourceGenerationOptions(PropertyNamingPolicy=JsonKnownNamingPolicy.CamelCase,UseStringEnumConverter=true)]
[JsonSerializable(typeof(ReportingEvidence))]
internal partial class AggregateJson:JsonSerializerContext;

internal sealed class AggregateSink(int version=1):IOutcomeAggregateSink
{
    private readonly HashSet<(Guid,Guid)> delivered=[];
    public int Version=>version;
    public int Calls; public int Deliveries;
    public Task DeliverAsync(OutcomeAggregateExport aggregate,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();Calls++;
        if(delivered.Add((aggregate.Workspace,aggregate.DeliveryId)))Deliveries++;
        return Task.CompletedTask;
    }
}
