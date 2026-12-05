using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Observability;
using Orchestrix.Cli;

var checks = 0;
var store = new Store();
var workspace = Guid.NewGuid();
var otherWorkspace = Guid.NewGuid();
var admin = Guid.NewGuid();
var engineer = Guid.NewGuid();
var delegated = Guid.NewGuid();
var stranger = Guid.NewGuid();
var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
var task = await store.TransactAsync(tx =>
{
    tx.BootstrapWorkspace(workspace, admin);
    tx.BootstrapWorkspace(otherWorkspace, stranger);
    foreach (var member in new[] { engineer, delegated, stranger })
    {
        tx.ChangeMembership(workspace, admin, member, 0, MembershipChange.Invite);
        tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept);
    }
    tx.ConfigureWorkSources([new(source, "fixture", TimeSpan.FromHours(1), [engineer, delegated, stranger])]);
    tx.ApplyWorkSourcePage(source, admin, 0, new([
        new("1", "BUG-1", "https://fixture.invalid/1", store.Now, store.Now, "v1", "Synthetic question", null,
            "open", ["owner"])]), store.Now, null);
    tx.SetSourceMapping(source, admin, "owner", engineer, tx.ReadWorkSource(source, admin)!.Version);
    var current = tx.ReadBacklog(workspace, engineer, Guid.Empty, 10)!.Value.Single();
    tx.SetTaskAssignment(workspace, admin, current.Id, current.Revision, engineer, delegated);
    tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, concurrency, 10));
    tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", concurrency, 10));
    return tx.ReadBacklogItem(workspace, engineer, current.Id)!;
});
var authority = await store.TransactAsync(tx=>tx.ResolveBacklogAuthority(workspace,task.Id,engineer));
var run=Guid.NewGuid();
var inputs=new ScheduledStepInputs(new(1,"v1","analyze",WorkflowMode.Analyze,
 Enum.GetValues<WorkflowBoundary>().ToImmutableArray(),[new("ready","Ready?",TimeSpan.FromHours(1),[new(ContextOrigin.Repository,"fixture")],["yes"])]),authority!,"fixture",[new(authority!.Scope,"ready","yes",new(ContextOrigin.Repository,"fixture",store.Now,"v1"))])
 { UsageQuote=new("fixture-v1",store.Now,store.Now.AddHours(1),0,true) };
var scheduling=new DurableScheduling(store);
var admitted=await scheduling.EnqueueWorkspaceAsync(new(run,"fixture",task.Id.ToString("D"),workspace.ToString("D"),"fixture",task.Revision,
 ExecutionFunding.Local,[new(concurrency,1)],store.Now),inputs);
Check(admitted.Status==SchedulingStatus.Applied,"real governed admission");
var lease=await scheduling.AcquireAsync(run,"fixture",Guid.NewGuid(),TimeSpan.FromMinutes(2));
var dispatch=Guid.NewGuid();
Check((await scheduling.DispatchGovernedAsync(lease.Job!,dispatch,inputs)).Status==SchedulingStatus.Applied,"real governed dispatch");
Check((await store.TransactAsync(tx=>tx.Settle(lease.Job!.Lease!,new(Guid.NewGuid(),run,true,[],"fixture-terminal")))).Status==SchedulingStatus.Applied,"real terminal settlement");
var journal=new Journal(store);
var receipts=new EvidenceStorage();
var config=new ReportingConfiguration(1,[new(workspace,"notice-v1","team-v1",90,new(),
 [new(engineer,true),new(admin,true),new(delegated,true),new(stranger,true)],
 [new(engineer,Aggregate:true,Confirm:true,Correct:true,Annotate:true,Export:true,Redact:true),new(admin,Named:[engineer])],true)]);
var service=new OutcomeReportingService(store,journal,receipts,config,clock:new Clock(store.Now));
_ = await service.ReadAsync(workspace,engineer,"self",null,new DateOnly(2026,11,30),default);
var zeroExecution=Guid.NewGuid();
var meteredAttempt=Guid.NewGuid();
receipts.Records.Add(new ExecutionRecord(zeroExecution,task.Id.ToString("D"),workspace.ToString("D"),"fixture",ExecutionMode.PureInference,store.Now)
 .Start(1,Guid.NewGuid(),store.Now).Finish(2,store.Now,ExecutionCompletion.FromResult(new(CoordinatedExecutionOutcome.BudgetDenied,CoordinationReason.BudgetPolicy,[],TimeSpan.Zero,new(){Attempts=0}),false)));
Check((await service.ReadAsync(workspace,engineer,"self",null,new DateOnly(2026,11,30),default))!.Report!.Metering.ExpectedAttempts==0,"known noninvoked started execution excluded");
receipts.Records.Add(new ExecutionRecord(Guid.NewGuid(),task.Id.ToString("D"),workspace.ToString("D"),"fixture",ExecutionMode.PureInference,store.Now)
 .Start(1,meteredAttempt,store.Now).Finish(2,store.Now,ExecutionCompletion.Interrupted(new(){Attempts=1,Tokens=new(10,2,null,5,1)})));
var meteringService=new OutcomeReportingService(store,journal,receipts,config with {Workspaces=[config.Workspaces[0] with {Metering=[new(meteredAttempt,"fixture-v1")]}]},clock:new Clock(store.Now));
var metering=(await meteringService.ReadAsync(workspace,engineer,"self",null,new DateOnly(2026,11,30),default))!.Report!.Metering;
Check(metering.ExpectedAttempts==1 && metering.KnownAttempts==1 && metering.KnownTokens==15 && metering.Regimes.Contains("fixture-v1"),"trusted attempt identity enriches immutable usage without double counting cache");
receipts.Records.Clear();
receipts.Records.Add(new ExecutionRecord(Guid.NewGuid(),task.Id.ToString("D"),workspace.ToString("D"),"fixture",ExecutionMode.PureInference,store.Now)
 .Start(1,Guid.NewGuid(),store.Now).Finish(2,store.Now,ExecutionCompletion.Interrupted(new(){Attempts=0})));
var interrupted=(await service.ReadAsync(workspace,engineer,"self",null,new DateOnly(2026,11,30),default))!.Report!.Metering;
Check(interrupted.ExpectedAttempts==1 && interrupted.KnownAttempts==0 && interrupted.State=="incomplete" && interrupted.TokensPerAcceptedTask is null,
 "interrupted explicit-zero receipt retains uncertain attempt and incomplete ratio");
receipts.Records.Add(new ExecutionRecord(Guid.NewGuid(),task.Id.ToString("D"),workspace.ToString("D"),"fixture",ExecutionMode.PureInference,store.Now)
 .Start(1,Guid.NewGuid(),store.Now).Finish(2,store.Now,ExecutionCompletion.Interrupted()));
var selfSpend=await service.ReadSelfCostAsync(workspace,engineer,new DateOnly(2026,11,30),default);
Check(selfSpend is {State:"incomplete",CompleteCohortUsd:null,UsdPerAcceptedTask:null},
 "uncorrelated attempted effects keep explicit human acceptance cost unknown");
Check(await service.ReadSelfCostAsync(otherWorkspace,engineer,new DateOnly(2026,11,30),default) is null,
 "self financial outcome report enforces original reporting workspace grant");
var defaultInterrupted=(await service.ReadAsync(workspace,engineer,"self",null,new DateOnly(2026,11,30),default))!.Report!.Metering;
Check(defaultInterrupted.ExpectedAttempts==2 && defaultInterrupted.KnownAttempts==0 && defaultInterrupted.State=="incomplete" && defaultInterrupted.TokensPerAcceptedTask is null,
 "default interrupted receipt retains unknown attempt");
receipts.Records.Clear();
var syntheticService=new OutcomeReportingService(store,journal,receipts,config with {Workspaces=[config.Workspaces[0] with {SyntheticRuns=[run]}]},clock:new Clock(store.Now));
Check((await syntheticService.ReadAsync(workspace,engineer,"self",null,new DateOnly(2026,11,30),default))!.Report!.Outcomes.Admitted==0,"trusted synthetic classification excludes cohort");
var rehearsalStore = new Store { Snapshot = store.Snapshot with
{
    Jobs = store.Snapshot.Jobs.Select(j => j.Work.Id == run
        ? j with { Work = j.Work with { ProviderId = "offline-rehearsal", WorkReference = "v02:catalog:Analyze" } }
        : j).ToImmutableArray()
} };
var rehearsalReports = new OutcomeReportingService(rehearsalStore, journal, receipts, config, clock: new Clock(store.Now));
Check((await rehearsalReports.ReadAsync(workspace,engineer,"self",null,new DateOnly(2026,11,30),default))!.Report!.Outcomes.Admitted == 0,
    "stock deterministic rehearsal has no real human outcome even without configured run exclusion");
var issuers=new Identities(store.Now,new(){["admin"]=admin,["engineer"]=engineer,["reporter"]=engineer,["delegate"]=delegated,["stranger"]=stranger});
var identity=new ManagementIdentity(new ScopedApiIdentity(issuers,new(TimeSpan.FromMinutes(5),CryptoRequirement.Classical,CryptoRequirement.Classical),new Clock(store.Now)),[issuers],"fixture-api");
var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(o=>{o.Limits.MaxRequestBodySize=0;o.Listen(IPAddress.Loopback,0);});
await using var app=builder.Build();OutcomeReportingApi.Map(app,service,identity,_=>CryptoEvidence.VerifiedClassical);
typeof(ManagementHost).Assembly.GetType("Orchestrix.Worker.Management.WorkspaceApi")!
 .GetMethod("Map",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!
 .Invoke(null,[app,store,identity,(Func<HttpContext,CryptoEvidence>)(_=>CryptoEvidence.VerifiedClassical)]);
await app.StartAsync();
using var http=new HttpClient{BaseAddress=new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())};
var root=$"/api/v1/workspaces/{workspace:D}/reports";
Check((await Get("/self?week=2026-11-30","engineer")).Status==200,"self default");
Check((await Get("/self?week=2026-11-30","reporter")).Status==200 && identity.Authorize("Bearer reporter","workflow:run",ApiIdentityKind.User,CryptoEvidence.VerifiedClassical) is null,"report-only token reads without execution scope");
Check((await Get("/aggregate?week=2026-11-30","admin")).Status==404,"administrator no implicit aggregate grant");
Check((await Get("/aggregate?week=2026-11-30","engineer")).Json.GetProperty("state").GetString()=="suppressed","small cohort suppressed");
Check((await Get("/self?week=2026-12-01","engineer")).Status==400,"nonMonday denied");
Check((await Get("/self?week=2026-11-30&asOf=2026-12-01","engineer")).Status==400,"custom filter denied");
Check((await Get($"/members/{engineer:D}?week=2026-11-30","stranger")).Status==404,"named explicit grant required");
Check((await Get($"/members/{engineer:D}?week=2026-11-30","admin")).Status==200 && journal.Rows.Count(e=>e.Kind==ReportingEntryKind.AccessAudit)==1,"named access audited");
Check((await Get("/export?week=2026-11-30","engineer")).Status==404,"no suppressed export");
var operation=Guid.NewGuid();
string Confirm(Guid op,long version,string disposition,Guid? supersedes=null)=>$$"""{"operation":"{{op}}","expectedRevision":{{version}},"run":"{{run}}","candidateDigest":null,"reportDigest":null,"disposition":"{{disposition}}","supersedes":{{(supersedes is null?"null":"\""+supersedes+"\"")}}}""";
var path=$"/tasks/{task.Id}/outcomes";
Check((await Send(path,"reporter",Confirm(operation,0,"Accepted"))).Status==401,"read-only reporting token cannot confirm");
Check((await Send(path,"admin",Confirm(operation,0,"Accepted"))).Status==404,"admin cannot confirm");
Check((await Send(path,"engineer",Confirm(operation,0,"Accepted"))).Status==200,"bounded body on zero default listener explicit owner acceptance");
Check((await Send(path,"engineer",Confirm(operation,0,"Accepted"))).Json.GetProperty("status").GetString()=="AlreadyApplied","lost ack idempotent replay");
Check((await Send(path,"engineer",Confirm(operation,0,"Rejected"))).Status==409,"reused operation conflicting disposition");
var correction=Guid.NewGuid();
Check((await Send(path,"engineer",Confirm(correction,1,"Rejected",operation))).Status==200,"separate correction grant and revision");
Check((await Send(path,"engineer",Confirm(Guid.NewGuid(),1,"Accepted",operation))).Status==409,"stale correction denied");
var report=(await Get("/self?week=2026-11-30","engineer")).Json.GetProperty("report");
Check(report.GetProperty("outcomes").GetProperty("rejected").GetInt32()==1,"rebuild corrected outcome");
Check(report.GetProperty("tasks")[0].GetProperty("requester").GetGuid()==engineer,"original requester retained");
Check((await Get($"/tasks/{task.Id}","engineer")).Json.GetProperty("revision").GetInt64()==2,"drilldown durable revisions");
Check((await Send(path,"engineer","{\"operation\":\""+Guid.NewGuid()+"\",\"inputTokens\":123}")).Status==400,"arbitrary usage rejected");
var unprivileged=new OutcomeReportingService(store,journal,receipts,config with { Workspaces=[config.Workspaces[0] with { Grants=[] }] },clock:new Clock(store.Now));
Check(await unprivileged.TaskAsync(workspace,admin,task.Id,default) is null,"administrator without named grant cannot drill down");
var audits=journal.Rows.Count(e=>e.Kind==ReportingEntryKind.AccessAudit);
Check((await Get($"/tasks/{task.Id}","admin")).Status==200 && journal.Rows.Count(e=>e.Kind==ReportingEntryKind.AccessAudit)==audits+1,"named task read audited");
using(var cliHttp=new HttpClient(new FixtureTransport(http.BaseAddress!)))
using(var terminal=new StringWriter())
{
 var client=new EngineerClient(cliHttp,new("https://client-fixture.invalid/"),terminal);
 client.SignIn("engineer");
 Check(await client.SelectWorkspaceAsync(workspace),"real CLI workspace selection");
 Check(await client.ExecuteAsync(["report","self","2026-11-30"],true,true)==0,"real CLI self report");
 var body=JsonDocument.Parse(terminal.ToString()).RootElement;
 Check(body.GetProperty("data").GetProperty("report").GetProperty("outcomes").GetRawText()==report.GetProperty("outcomes").GetRawText(),"CLI real API outcome parity");
}
var nextRun=Guid.NewGuid();
var admittedNext=await scheduling.EnqueueWorkspaceAsync(new(nextRun,"fixture",task.Id.ToString("D"),workspace.ToString("D"),"fixture",task.Revision,
 ExecutionFunding.Local,[new(concurrency,1)],store.Now),inputs);
var nextLease=await scheduling.AcquireAsync(nextRun,"fixture",Guid.NewGuid(),TimeSpan.FromMinutes(2));
await scheduling.DispatchGovernedAsync(nextLease.Job!,Guid.NewGuid(),inputs);
await store.TransactAsync(tx=>tx.Settle(nextLease.Job!.Lease!,new(Guid.NewGuid(),nextRun,true,[],"fixture-second")));
var secondReview=Confirm(Guid.NewGuid(),2,"Accepted").Replace(run.ToString(),nextRun.ToString());
Check((await Send(path,"engineer",secondReview)).Status==200,"new real run accepted as second submission");
var afterSecond=(await Get("/self?week=2026-11-30","engineer")).Json.GetProperty("report").GetProperty("outcomes");
Check(afterSecond.GetProperty("accepted").GetInt32()==1 && afterSecond.GetProperty("firstPassAccepted").GetInt32()==0,"second acceptance preserves rejected first-review evidence");
Check((await Get($"/tasks/{task.Id}","engineer")).Json.GetProperty("outcomes")[2].GetProperty("submission").GetInt32()==2,"submission server derived");
var oldService=new OutcomeReportingService(store,journal,receipts,config,clock:new Clock(store.Now.AddDays(100)));
Check(await oldService.TaskAsync(workspace,engineer,task.Id,default) is null,"retention prevents old direct history");
Check((await oldService.ConfirmAsync(workspace,engineer,task.Id,new(Guid.NewGuid(),3,nextRun,null,null,OutcomeDisposition.Accepted),default)).Status=="Denied","retention prevents evidence resurrection");
var originalSnapshot=store.Snapshot;
store.Snapshot=store.Snapshot with {Clarifications=store.Snapshot.Clarifications.Select(e=>e.JobId==run && e.Kind==ClarificationEventKind.Registered?e with {RecordedAt=store.Now.AddDays(-100)}:e).ToImmutableArray()};
Check((await service.ReadAsync(workspace,engineer,"self",null,new DateOnly(2026,11,30),default))!.Report!.Outcomes.Admitted==0,"recent retry cannot resurrect expired first admission");
store.Snapshot=originalSnapshot;
var redactionOperation=Guid.NewGuid();
receipts.BeforeRead=async()=>{ await service.RedactAsync(workspace,engineer,task.Id,redactionOperation,default); };
Check((await service.ReadAsync(workspace,engineer,"self",null,new DateOnly(2026,11,30),default))!.State=="suppressed","concurrent redaction fences awaited execution read");
var redaction=await http.SendAsync(Request(HttpMethod.Post,$"/tasks/{task.Id}/redactions/{redactionOperation}","engineer"));
Check((int)redaction.StatusCode==200,"explicit redaction");
Check((await Get($"/tasks/{task.Id}","engineer")).Status==404,"redacted task hidden");
Check((await Get("/self?week=2026-11-30","engineer")).Json.GetProperty("report").GetProperty("outcomes").GetProperty("admitted").GetInt32()==0,"redaction suppresses rebuild");
await store.TransactAsync(tx=>tx.ChangeMembership(workspace,admin,engineer,2,MembershipChange.Disable));
Check((await Get("/self?week=2026-11-30","engineer")).Status==404,"current membership revocation");
Check((await Send(path,"engineer",Confirm(operation,0,"Accepted"))).Status==404,"revoked replay denied");
await app.StopAsync();
checks+=await AggregateChecks.RunAsync();
Console.WriteLine($"T08 reporting server: {checks} passed, 0 failed, 0 skipped.");
void Check(bool result,string name){if(!result)throw new Exception(name);checks++;}
HttpRequestMessage Request(HttpMethod method,string path,string who){var r=new HttpRequestMessage(method,root+path);r.Headers.Authorization=new("Bearer",who);return r;}
async Task<(int Status,JsonElement Json)> Get(string path,string who){using var r=await http.SendAsync(Request(HttpMethod.Get,path,who));return await Parse(r);}
async Task<(int Status,JsonElement Json)> Send(string path,string who,string body){using var req=Request(HttpMethod.Post,path,who);req.Content=new StringContent(body,Encoding.UTF8,"application/json");using var r=await http.SendAsync(req);return await Parse(r);}
async Task<(int Status,JsonElement Json)> Parse(HttpResponseMessage r){var text=await r.Content.ReadAsStringAsync();return ((int)r.StatusCode,text.Length==0?default:JsonDocument.Parse(text).RootElement.Clone());}
sealed class Store : IAtomicSchedulingStorage
{
    public DateTimeOffset Now { get; } = new(2026,12,2,12,0,0,TimeSpan.Zero);
    public SchedulingSnapshot Snapshot { get; set; } = SchedulingSnapshot.Empty;
    public bool ReverseMembershipReads { get; set; }
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> change, CancellationToken cancellationToken = default)
    {
        lock (this)
        {
            var tx = new SchedulingTransaction(Snapshot, Now);
            var result = change(tx);
            Snapshot = tx.Snapshot;
            return Task.FromResult(result);
        }
    }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(
        ReverseMembershipReads ? Snapshot with { MembershipEvents = Snapshot.MembershipEvents.Reverse().ToImmutableArray() } : Snapshot);
}
sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
sealed class Identities(DateTimeOffset now, Dictionary<string, Guid> principals) : IApiIdentityLinks, IApiIssuerAdapter
{
    public HashSet<string> Revoked { get; } = [];
    public string Issuer => "fixture-issuer";
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == Issuer && !Revoked.Contains(subject) &&
        principals.TryGetValue(subject, out var id) ? new(id, ApiIdentityKind.User) : null;
    public bool IsVerifiedUser(Guid principal) => principals.Values.Contains(principal);
    public VerifiedApiToken? VerifyAccessToken(string bearer) => principals.ContainsKey(bearer)
        ? new(Issuer, bearer, "fixture-api", bearer=="reporter"?["report:read","workspace:read"]:["workspace:read", "workspace:admin", "workflow:run", "question:read", "question:answer", "report:read", "report:write"],
            now, now, now.AddMinutes(2), CryptoEvidence.VerifiedClassical) : null;
}

sealed class EvidenceStorage : IOrchestrationPersistence
{
    public Action? BeforeStart { get; set; }
    public Func<Task>? BeforeRead { get; set; }
    public List<ExecutionRecord> Records=[];
    public int Started { get; private set; }
    public int Finished { get; private set; }
    private static Task<PersistenceWriteResult> Applied() => Task.FromResult(PersistenceWriteResult.Applied);
    public Task<PersistenceWriteResult> RegisterProjectAsync(ProjectMetadata value, CancellationToken token) => Applied();
    public Task<PersistenceWriteResult> RegisterTaskAsync(TaskMetadata value, CancellationToken token) => Applied();
    public Task<PersistenceWriteResult> CreateExecutionAsync(ExecutionRecord value, CancellationToken token) => Applied();
    public Task<PersistenceWriteResult> StartExecutionAsync(Guid id, long version, Guid attempt, DateTimeOffset at, ImmutableArray<ExecutionStageEvidence> stages, CancellationToken token)
    { BeforeStart?.Invoke(); Started++; return Applied(); }
    public Task<PersistenceWriteResult> FinishExecutionAsync(Guid id, long version, DateTimeOffset at, ExecutionCompletion completion, ImmutableArray<ExecutionStageEvidence> stages, CancellationToken token)
    { Finished++; return Applied(); }
    public Task<PersistenceWriteResult> AppendQuotaObservationAsync(ProviderQuotaObservation value, CancellationToken token) => Applied();
    public Task<ExecutionRecord?> GetExecutionAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    public async Task<HistoryPage<ExecutionRecord, HistoryCursor>> ReadExecutionHistoryAsync(string task, string? project, HistoryQuery query, CancellationToken token) { var action=BeforeRead; BeforeRead=null; if(action is not null) await action(); return new(Records.Where(e=>e.TaskId==task && e.ProjectId==project).ToImmutableArray(),null); }
    public Task<HistoryPage<PersistedStageEvidence, StageHistoryQuery>> ReadStageHistoryAsync(Guid id, StageHistoryQuery query, CancellationToken token) => throw new NotSupportedException();
    public Task<HistoryPage<ProviderQuotaObservation, HistoryCursor>> ReadQuotaHistoryAsync(string provider, HistoryQuery query, CancellationToken token) => throw new NotSupportedException();
}
sealed class Journal(Store scheduler):IReportingEvidenceStore
{
    public List<ReportingEntry> Rows=[];
    public Task<ImmutableArray<ReportingEntry>> ReadReportingAsync(Guid workspace,CancellationToken token)=>Task.FromResult(Rows.Where(e=>e.Workspace==workspace).ToImmutableArray());
    public Task<int> PruneReportingAsync(Guid workspace,DateTimeOffset before,CancellationToken token)=>Task.FromResult(Rows.RemoveAll(e=>e.Workspace==workspace && e.RecordedAt<before));
    public Task<ReportingWriteStatus> AppendReportingAsync(ReportingEntry entry,long expected,Func<SchedulingTransaction,bool> authorize,CancellationToken token)=>scheduler.TransactAsync(tx=>
    {
        if(!authorize(tx))return ReportingWriteStatus.Denied;
        var prior=Rows.FirstOrDefault(e=>e.Workspace==entry.Workspace && e.EventId==entry.EventId);
        if(prior is not null)return prior==entry?ReportingWriteStatus.AlreadyApplied:ReportingWriteStatus.Conflict;
        if(Rows.Where(e=>e.Workspace==entry.Workspace && e.Kind==entry.Kind && e.LogicalId==entry.LogicalId).Select(e=>e.Revision).DefaultIfEmpty().Max()!=expected)return ReportingWriteStatus.Conflict;
        Rows.Add(entry);return ReportingWriteStatus.Applied;
    },token);
}

sealed class FixtureTransport(Uri origin) : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false })
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri?.Host != "client-fixture.invalid") throw new InvalidOperationException("Unexpected fixture destination");
        request.RequestUri = new Uri(origin, request.RequestUri.PathAndQuery);
        return base.SendAsync(request, cancellationToken);
    }
}
