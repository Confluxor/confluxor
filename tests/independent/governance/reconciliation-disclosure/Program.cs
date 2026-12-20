using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Management;

var actor = Guid.NewGuid();
var workspace = Guid.NewGuid();
var job = Guid.NewGuid();
var dispatch = Guid.NewGuid();
var principal = new Principal(actor);
var identity = new ManagementIdentity(new ScopedApiIdentity(principal,
    new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), TimeProvider.System),[principal],"fixture-api");
var store = new Store(workspace,actor,job,dispatch);
var builder = WebApplication.CreateEmptyBuilder(new(){Args=[]});
builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
builder.Services.AddRouting();
await using var app = builder.Build();
ReconciliationApi.Map(app,new(store,(_,_)=>throw new Exception("Replay must not reacquire receipt evidence."),TimeProvider.System),
    identity,_=>CryptoEvidence.VerifiedClassical);

foreach (var receipt in new[]{false,true})
{
    var label = receipt ? "settlement replay" : "case page";
    principal.Current=true;
    store.Checkpoint=null;
    var (status,data) = await Request(receipt,workspace);
    using var parsed=JsonDocument.Parse(data);
    var shape = receipt ? parsed.RootElement.GetProperty("status").GetString()=="AlreadyApplied" &&
        parsed.RootElement.GetProperty("state").GetString()=="Completed" :
        parsed.RootElement[0].GetProperty("dispatch").GetGuid()==dispatch &&
        parsed.RootElement[0].GetProperty("job").GetGuid()==job && parsed.RootElement[0].GetProperty("version").GetInt64()==7 &&
        ExactHeldCapacity(parsed.RootElement[0]);
    Check(status==200 && shape && store.Sealed!.SequenceEqual(data),label+" exact source-generated UTF-8 projection");
    var original=store.Writes;
    store.Checkpoint = () => principal.Current=false;
    var withdrawn = await Request(receipt,workspace);
    Check(withdrawn.Status==404 && withdrawn.Data.Length==0 && store.Writes==original,label+" withdrawal after source read withholds every byte");
    store.Checkpoint=null;principal.Current=true;
    store.Stale=true;
    var stale = await Request(receipt,workspace);
    Check(stale.Status==409 && stale.Data.Length==0 && store.Writes==original,label+" stale exact-resource projection yields conflict without body");
    store.Stale=false;
    var other=await Request(receipt,Guid.NewGuid());
    Check(other.Status==404 && other.Data.Length==0 && store.Writes==original,label+" undisclosed foreign workspace");
}
Check(store.Mutations==0,"replay and repeated disclosure never repeat the settlement effect");
await app.StartAsync();
try
{
    var listener=app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features
        .Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses.Single();
    using var http=new HttpClient{BaseAddress=new(listener),Timeout=TimeSpan.FromSeconds(5)};
    http.DefaultRequestHeaders.Authorization=new("Bearer","synthetic");
    var root=$"/api/v1/workspaces/{workspace:D}/reconciliation";
    using var page=await http.GetAsync(root+"?limit=5");
    using var reply=await http.PostAsync(root+$"/{job:D}/receipts/{dispatch:D}?version=7",null);
    using var pageBody = JsonDocument.Parse(await page.Content.ReadAsStringAsync());
    Check(page.IsSuccessStatusCode && page.Headers.CacheControl?.NoStore==true &&
        pageBody.RootElement[0].GetProperty("dispatch").GetGuid() == dispatch &&
        ExactHeldCapacity(pageBody.RootElement[0]),"Kestrel case page survives identity recheck after headers start");
    Check(reply.IsSuccessStatusCode && reply.Headers.CacheControl?.NoStore==true &&
        (await reply.Content.ReadAsStringAsync()).Contains("AlreadyApplied"),"Kestrel terminal receipt survives identity recheck after headers start");
}
finally {await app.StopAsync();}

static bool ExactHeldCapacity(JsonElement row)
{
    var capacity = row.GetProperty("heldCapacity");
    return row.GetProperty("leaseExpiresAtUtc").GetDateTimeOffset() == Store.LeaseExpiresAt &&
        capacity.GetProperty("globalOutputTokens").GetDecimal() == 1200 &&
        capacity.GetProperty("providerOutputTokens").GetDecimal() == 1200 &&
        capacity.GetProperty("globalConcurrency").GetDecimal() == 1 &&
        capacity.GetProperty("providerConcurrency").GetDecimal() == 1;
}

async Task<(int Status,byte[] Data)> Request(bool receipt,Guid scope)
{
    const string root="/api/v1/workspaces/{workspace:guid}/reconciliation";
    var path=receipt?root+"/{job:guid}/receipts/{dispatch:guid}":root;
    var endpoint=((IEndpointRouteBuilder)app).DataSources.SelectMany(s=>s.Endpoints).OfType<RouteEndpoint>().Single(e=>e.RoutePattern.RawText==path);
    var context=new DefaultHttpContext{RequestServices=app.Services};
    context.Request.Method=receipt?"POST":"GET";
    context.Request.RouteValues["workspace"]=scope.ToString("D");
    context.Request.RouteValues["job"]=job.ToString("D");context.Request.RouteValues["dispatch"]=dispatch.ToString("D");
    context.Request.QueryString=receipt?new("?version=7"):new("?limit=5");
    context.Request.Headers.Authorization="Bearer synthetic";
    using var response=new MemoryStream(); context.Response.Body=response;
    await endpoint.RequestDelegate!(context);
    return(context.Response.StatusCode,response.ToArray());
}
static void Check(bool value,string label){if(!value)throw new Exception(label);Console.WriteLine("PASS "+label);}

sealed class Principal(Guid actor) : IApiIdentityLinks,IApiIssuerAdapter
{
    private readonly DateTimeOffset issued=DateTimeOffset.UtcNow.AddSeconds(-1);
    public bool Current=true;
    public string Issuer=>"synthetic-issuer";
    public ApiIdentityLink? FindVerified(string issuer,string subject)=>Current && issuer==Issuer && subject=="synthetic"?new(actor,ApiIdentityKind.User):null;
    public bool IsVerifiedUser(Guid id)=>Current && id==actor;
    public VerifiedApiToken? VerifyAccessToken(string bearer)=>Current && bearer=="synthetic"?
        new(Issuer,bearer,"fixture-api",["workspace:admin"],issued,issued,issued.AddMinutes(2),CryptoEvidence.VerifiedClassical):null;
}
sealed class Store(Guid workspace,Guid actor,Guid job,Guid dispatch) : IAtomicSchedulingStorage,IReconciliationDecisionStore,IWorkspaceResponseDelivery
{
    internal static readonly DateTimeOffset LeaseExpiresAt = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    public int Writes,Mutations;
    public Action? Checkpoint;
    public bool Stale;
    public byte[]? Sealed;
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken ct=default)=>throw new NotSupportedException();
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> update,CancellationToken ct=default)=>throw new NotSupportedException();
    public Task<ReconciliationDecisionResult> DecideReconciliationAsync(ReconciliationDecision d,ExecutionRecord? receipt,Func<bool> current,CancellationToken ct)
    {
        ReconciliationDecisionResult result;
        if(d.Actor!=actor || d.Workspace!=workspace || !current()) result=new(new(SchedulingStatus.NotFound));
        else if(d.Phase==ReconciliationPhase.CaseDisclosure) result=new(new(SchedulingStatus.Applied),1,
            [new(job,dispatch,7,"Interrupted") { LeaseExpiresAtUtc = LeaseExpiresAt, HeldCapacity = new(1200, 1200, 1, 1) }]);
        else if(d.Job!=job || d.Dispatch!=dispatch || d.Version!=7) result=new(new(SchedulingStatus.Conflict));
        else if(d.Phase==ReconciliationPhase.Settlement){Mutations++;throw new Exception("Unexpected settlement");}
        else result=new(new(SchedulingStatus.AlreadyApplied,ScheduledState.Completed),1);
        return Task.FromResult(result);
    }
    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid who,WorkspaceProjection target,ReadOnlyMemory<byte> bytes,
        Func<bool> current,Func<CancellationToken,Task> write,CancellationToken ct)
    {
        var exact=target switch
        {
            WorkspaceProjection.ReconciliationPage p=>p.Workspace==workspace && p.Limit==5 && p.After==Guid.Empty &&
                p.Rows is [{Job:var j, Dispatch:var d, Version:7}] && j==job && d==dispatch,
            WorkspaceProjection.ReconciliationReceipt r=>r.Workspace==workspace && r.Job==job && r.Dispatch==dispatch &&
                r.Version==7 && r.State==ScheduledState.Completed,
            _=>false
        };
        if(!exact || who!=actor)throw new Exception("Wrong resource handed to authority.");
        Sealed=bytes.ToArray();
        Checkpoint?.Invoke();
        if(!current())return SchedulingStatus.Denied;
        if(Stale)return SchedulingStatus.Conflict;
        await write(ct); Writes++;
        return SchedulingStatus.Applied;
    }
}
