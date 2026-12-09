using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

var now = DateTimeOffset.Parse("2026-12-09T00:00:00Z");
var workspace = Guid.NewGuid();
var actor = Guid.NewGuid();
var deployment = Guid.NewGuid();
var dispatch = Guid.NewGuid();
var store = new BillingStore(now);
var scheduler = new DurableScheduling(store);
var work = new ScheduledWork(Guid.NewGuid(),"fixture","receipt-job","project","fixture","v1",ExecutionFunding.Local,[],now);
await store.TransactAsync(tx =>
{
    tx.BootstrapWorkspace(workspace,actor);
    var slots = new ResourceKey(ResourceKind.ConcurrentExecutions);
    tx.Configure(new(Guid.NewGuid(),CapacityScope.Global,null,slots,2));
    tx.Configure(new(Guid.NewGuid(),CapacityScope.Provider,"fixture",slots,2));
    return true;
});
var scope = new StepInputScope(workspace.ToString("D"),work.TaskId,work.WorkVersion);
var inputs = new ScheduledStepInputs(new(1,"p","step",WorkflowMode.Analyze,[WorkflowBoundary.Enqueue,WorkflowBoundary.Dispatch],
    [new("approved","Approved?",TimeSpan.FromHours(1),[new(ContextOrigin.Repository,"fixture")],["yes"])]),
    new(scope,actor,actor,[]),"checkpoint",[new(scope,"approved","yes",new(ContextOrigin.Repository,"fixture",now,"v1"))]);
if ((await scheduler.EnqueueWorkspaceAsync(work,inputs)).Status != SchedulingStatus.Applied) throw new Exception("Fixture admission failed");
var lease = (await scheduler.AcquireAsync(work.Id,"worker",Guid.NewGuid(),TimeSpan.FromMinutes(1))).Job!;
if ((await scheduler.DispatchGovernedAsync(lease,dispatch,inputs)).Status != SchedulingStatus.Applied) throw new Exception("Fixture dispatch failed");
var version = (await scheduler.CancelAsync(work.Id)).Job!.Version;
var terminal = new ExecutionRecord(dispatch,work.TaskId,work.ProjectId,work.ProviderId,ExecutionMode.PureInference,now)
    .Finish(1,now,ExecutionCompletion.FromResult(new(CoordinatedExecutionOutcome.BudgetDenied,CoordinationReason.BudgetPolicy,
        [],TimeSpan.Zero,new(){ Attempts=0 }),false));
var available = false;
var lookups = 0;
var service = new WorkspaceReconciliation(store,(id,_) =>
{
    Interlocked.Increment(ref lookups);
    return Task.FromResult(id==dispatch && available ? terminal : null);
},TimeProvider.System);
var principal = new BillingPrincipal(actor);
var identity = new ManagementIdentity(new(principal,new(TimeSpan.FromMinutes(5),CryptoRequirement.Classical,CryptoRequirement.Classical),
    TimeProvider.System),[principal],"management");
var tmp = Directory.CreateTempSubdirectory("orx-billing-grants-");
var grantFile = Path.Combine(tmp.FullName,"grants.json");
var activation = InstallationGrantActivation.First;
const string permission = "installation.finance.reconcile", read = "installation.finance.read";
void Grants(params string[] actions)
{
    var data = JsonSerializer.SerializeToUtf8Bytes(new {version=1,deployment,grants=actions.Select(operation=>new {principal=actor,operation})});
    File.WriteAllBytes(grantFile+".new",data);
    File.Move(grantFile+".new",grantFile,true);
    activation=InstallationGrantActivation.Activate(grantFile,deployment,activation,Convert.ToHexStringLower(SHA256.HashData(data))).ToString("D");
}
var checks=0;
void Check(bool ok,string label)
{
    if (!ok) throw new InvalidOperationException(label);
    checks++;
    Console.WriteLine("PASS "+label);
}
try
{
    Grants(read,permission);
    var builder=WebApplication.CreateEmptyBuilder(new(){Args=[]});
    builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
    builder.Services.AddRouting();
    await using var app=builder.Build();
    InstallationManagementApi.MapBilling(app,identity,_=>CryptoEvidence.VerifiedClassical,store,grantFile,deployment,service,store);
    await app.StartAsync();
    var address=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
    using var http=new HttpClient {BaseAddress=address,Timeout=TimeSpan.FromSeconds(5)};
    var command=new InstallationManagementApi.BillingRequest(1,dispatch,workspace,work.Id,dispatch,version,"terminal-receipt");
    async Task<(int Code,string Data)> Post(InstallationManagementApi.BillingRequest body,string token="full",string? raw=null)
    {
        using var request=new HttpRequestMessage(HttpMethod.Post,"/api/v1/platform/billing/reconciliation");
        request.Headers.Authorization=new("Bearer",token);
        request.Content=new StringContent(raw??JsonSerializer.Serialize(body,InstallationManagementApi.BillingWire.Default.BillingRequest),Encoding.UTF8,"application/json");
        using var response=await http.SendAsync(request);
        return ((int)response.StatusCode,await response.Content.ReadAsStringAsync());
    }
    Check((await Post(command,"workspace")).Code==401,"workspace administrator alone cannot enter installation reconciliation");
    Check((await Post(command,"installation")).Code==403,"finance authority requires a separate workspace scope");
    Check((await Post(command,"reconcile-only")).Code==403,"finance read authority is independently required");
    Grants(read);
    Check((await Post(command)).Code==403 && lookups==0,"withdrawn installation grant denies before receipt lookup");
    Grants(permission);
    Check((await Post(command)).Code==403 && lookups==0,"withdrawn read grant denies before receipt lookup");
    Grants(permission,read);
    foreach (var (bad, field) in new[]{(command with {Operation=Guid.NewGuid()}, "mismatched operation"),
        (command with {Workspace=Guid.Empty}, "empty workspace"), (command with {Receipt=Guid.Empty}, "empty receipt"),
        (command with {Version=2}, "unsupported schema"), (command with {ExpectedVersion=0}, "invalid case version"),
        (command with {Reason="invoice"}, "unsupported reason")})
        Check((await Post(bad)).Code==400 && lookups==0, field+" denied before accounting");
    var json=JsonSerializer.Serialize(command,InstallationManagementApi.BillingWire.Default.BillingRequest);
    Check((await Post(command,raw:json[..^1]+",\"amount\":0}")).Code==400,"caller cannot supply an amount");
    Check((await Post(command,raw:json[..^1]+",\"version\":1}")).Code==400,"duplicate JSON field denied");
    Check(await Post(command with {Workspace=Guid.NewGuid()})==(404,"") && lookups==0,"installation grant cannot discover another tenant");
    Check(await Post(command with {ExpectedVersion=version+1})==(409,"") && lookups==0,"stale scheduler version cannot read a receipt");
    store.JournalAvailable=false;
    Check(await Post(command)==(503,"") && lookups==0,"unavailable installation evidence prevents receipt lookup");
    store.JournalAvailable=true;
    Check(await Post(command)==(409,"") && (await store.ReadAsync()).Settlements.IsEmpty,"missing receipt preserves uncertainty");
    available=true;
    var pair=await Task.WhenAll(Post(command),Post(command));
    var statuses=pair.Select(response=>JsonDocument.Parse(response.Data).RootElement.GetProperty("status").GetString()).Order().ToArray();
    Check(pair.All(r=>r.Code==200) && statuses.SequenceEqual(["AlreadyApplied","Applied"]),"concurrent terminal receipts apply once and replay once");
    var state=await store.ReadAsync();
    Check(state.Settlements.Length==1 && state.Settlements[0].Evidence.Id==dispatch && state.Jobs.Single().State==ScheduledState.Completed,
        "authoritative scheduler retains exactly one settlement and completed job");
    Check(store.Decisions.Any(d=>d.Governance?.Outcome==GovernanceOutcome.Resolved &&
        store.Intents.Any(i=>i.Request==d.Governance.Request && i.Actor==actor && i.Deployment==deployment && i.ArtifactDigest!=null)),
        "installation intent and scheduler settlement share exact request, actor and authority");
    using var bridge=new HttpClient(new Forward(address));
    using var output=new StringWriter();
    var cli=new EngineerClient(bridge,new Uri("https://billing.invalid"),output);
    cli.SignIn("full");
    string[] argsCli=["platform","billing-reconcile",workspace.ToString(),work.Id.ToString(),dispatch.ToString(),version.ToString()];
    Check(await cli.ExecuteAsync(argsCli,true,true)==0 && output.ToString().Contains("AlreadyApplied"),"headless replay uses the same Worker operation");
    Check(await cli.ExecuteAsync([..argsCli,"--poll","2"],true,true)!=0,"headless receipt mutation cannot be polled");
    var writes=store.Writes;
    store.BeforeDelivery=()=>principal.Revoked=true;
    Check(await Post(command)==(404,"") && store.Writes==writes && (await store.ReadAsync()).Settlements.Length==1,
        "identity withdrawal at disclosure suppresses receipt without repeating settlement");
    await app.StopAsync();
}
finally { tmp.Delete(true); }
Console.WriteLine($"Billing receipt checks: {checks} passed, 0 failed, 0 skipped.");

sealed class Forward(Uri destination) : DelegatingHandler(new HttpClientHandler())
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        request.RequestUri=new Uri(destination,request.RequestUri!.PathAndQuery);
        return base.SendAsync(request,token);
    }
}

sealed class BillingPrincipal(Guid actor) : IApiIssuerAdapter, IApiIdentityLinks
{
    public bool Revoked;
    public string Issuer=>"billing-fixture";
    public ApiIdentityLink? FindVerified(string issuer,string subject)=>!Revoked && issuer==Issuer?new(actor,ApiIdentityKind.User):null;
    public VerifiedApiToken? VerifyAccessToken(string token)
    {
        if (Revoked) return null;
        var now=DateTimeOffset.UtcNow.AddSeconds(-1);
        string[] scopes=token switch {
            "workspace"=>["workspace:admin"],"installation"=>["platform:finance:reconcile","platform:finance:read"],
            "reconcile-only"=>["platform:finance:reconcile","workspace:admin"],
            "full"=>["workspace:admin","platform:finance:read","platform:finance:reconcile"],_=>[]};
        return new(Issuer,"human","management",[..scopes],now,now,now.AddMinutes(2),CryptoEvidence.VerifiedClassical);
    }
}

sealed class BillingStore(DateTimeOffset now) : IAtomicSchedulingStorage,IReconciliationDecisionStore,IWorkspaceResponseDelivery,IGovernanceDecisionJournal
{
    private readonly SemaphoreSlim gate=new(1);
    private SchedulingSnapshot snapshot=SchedulingSnapshot.Empty;
    public readonly List<OperationalEvent> Decisions=[];
    public readonly List<GovernanceAttribution> Intents=[];
    public bool JournalAvailable=true;
    public Action? BeforeDelivery;
    public int Writes;
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token=default)=>Task.FromResult(snapshot);
    public async Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> change,CancellationToken token=default)
    {
        await gate.WaitAsync(token);
        try {var tx=new SchedulingTransaction(snapshot,now);var result=change(tx);snapshot=tx.Snapshot;return result;}
        finally {gate.Release();}
    }
    public Task<ReconciliationDecisionResult> DecideReconciliationAsync(ReconciliationDecision decision,ExecutionRecord? receipt,Func<bool> current,CancellationToken token)=>
        TransactAsync(tx=>{var result=decision.Evaluate(tx,current(),receipt);Decisions.Add(decision.Evidence(result,now));return result;},token);
    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor,WorkspaceProjection projection,ReadOnlyMemory<byte> bytes,
        Func<bool> current,Func<CancellationToken,Task> write,CancellationToken token)
    {
        if(projection is not WorkspaceProjection.ReconciliationReceipt p) throw new InvalidOperationException();
        await gate.WaitAsync(token);
        try
        {
            BeforeDelivery?.Invoke();
            var decision=new ReconciliationDecision(Guid.NewGuid(),p.Workspace,actor,p.Job,p.Dispatch,p.Version,ReconciliationPhase.ResultDisclosure);
            var effect=decision.Evaluate(new SchedulingTransaction(snapshot,now),current(),null).Resolution;
            if(effect.Status!=SchedulingStatus.AlreadyApplied || effect.State!=p.State)return SchedulingStatus.NotFound;
            await write(token);Writes++;return SchedulingStatus.Applied;
        }
        finally {gate.Release();}
    }
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision,SecurityDecision classification,CancellationToken token)
    {
        if(!JournalAvailable) throw new IOException("Synthetic unavailable journal");
        lock(Intents) Intents.Add(decision);
        return Task.CompletedTask;
    }
}
