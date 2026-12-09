using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

if (args is ["--run-views"]) { await PresentationChecks.RunClientViewsAsync(); return; }
if (args is ["--presentations"]) { await PresentationChecks.RunAsync(); return; }

var workspace=Guid.NewGuid();var task=Guid.NewGuid();var run=Guid.NewGuid();var actor=Guid.NewGuid();var dispatch=Guid.NewGuid();
var identityAdapter=new Principal(actor);
var identity=new ManagementIdentity(new ScopedApiIdentity(identityAdapter,
    new(TimeSpan.FromMinutes(5),CryptoRequirement.Classical,CryptoRequirement.Classical),TimeProvider.System),[identityAdapter],"fixture-api");
var authority=new Store(workspace,task,run,actor,dispatch);
var output=new Output(authority,dispatch);
var service=new EngineeringWorkflowService(authority,null!,null!,null!,null!,TimeProvider.System,outputs:output);
var builder=WebApplication.CreateEmptyBuilder(new(){Args=[]});builder.WebHost.UseKestrel();builder.Services.AddRouting();
await using var app=builder.Build();
EngineeringWorkflowApi.Map(app,service,identity,_=>CryptoEvidence.VerifiedClassical);
foreach(var mode in new[]{WorkflowMode.Analyze,WorkflowMode.Assist})
{
    authority.Mode=mode;
    authority.Current=true;identityAdapter.Current=true;
    authority.BeforeWrite=null;
    var (status,data)=await Get(workspace,task,run);
    using var parsed=JsonDocument.Parse(data);
    var typed=mode==WorkflowMode.Analyze?parsed.RootElement.GetProperty("findings")[0].GetString()=="synthetic finding":
        parsed.RootElement.GetProperty("nextAction").GetString()=="synthetic next action";
    Check(status==200 && typed && data.SequenceEqual(authority.Bytes!),mode+" response body exactly matches authorized dispatch payload");
    var originalWrites=authority.Writes;
    authority.BeforeWrite=()=>identityAdapter.Current=false;
    var lostIdentity=await Get(workspace,task,run);
    Check(lostIdentity.Status==404 && lostIdentity.Data.Length==0 && authority.Writes==originalWrites,mode+" token withdrawal at handoff suppresses private output");
    identityAdapter.Current=true;
    authority.BeforeWrite=()=>authority.Current=false;
    var lostScope=await Get(workspace,task,run);
    Check(lostScope.Status==404 && lostScope.Data.Length==0 && authority.Writes==originalWrites,mode+" task authority withdrawn after immutable output staging");
    authority.BeforeWrite=null;authority.Current=true;
    var reads=output.Reads;
    Check((await Get(Guid.NewGuid(),task,run)).Status==404 && (await Get(workspace,Guid.NewGuid(),run)).Status==404 &&
        (await Get(workspace,task,Guid.NewGuid())).Status==404 && output.Reads==reads,mode+" foreign workspace, task and run cannot read the output artifact");
}
Check(authority.Writes==2,"only authorized Analyze and Assist replies reached the body writer");
async Task<(int Status,byte[] Data)> Get(Guid w,Guid t,Guid r)
{
    var endpoint=((IEndpointRouteBuilder)app).DataSources.SelectMany(s=>s.Endpoints).OfType<RouteEndpoint>()
        .Single(e=>e.RoutePattern.RawText?.EndsWith("/output")==true);
    var context=new DefaultHttpContext{RequestServices=app.Services};
    context.Request.Method="GET";context.Request.RouteValues["workspace"]=w.ToString("D");
    context.Request.RouteValues["task"]=t.ToString("D");context.Request.RouteValues["run"]=r.ToString("D");
    context.Request.Headers.Authorization="Bearer synthetic";using var response=new MemoryStream();context.Response.Body=response;
    await endpoint.RequestDelegate!(context);return (context.Response.StatusCode,response.ToArray());
}
static void Check(bool value,string label){if(!value)throw new Exception(label);Console.WriteLine("PASS "+label);}
sealed class Output(Store store,Guid expected) : IEngineeringOutputStore
{
    public int Reads;
    public Task StageAsync(Guid dispatch,string value,CancellationToken ct)=>throw new Exception("Read cannot stage.");
    public Task<string?> ReadAsync(Guid dispatch,CancellationToken ct)
    {
        if(dispatch!=expected)throw new Exception("Different sealed dispatch.");Reads++;
        return Task.FromResult<string?>(store.Mode==WorkflowMode.Assist?"""{"nextAction":"synthetic next action","risks":[]}""":
            """{"findings":["synthetic finding"],"breakdown":["work"],"reproduction":["check"],"acceptance":["pass"],"risks":[],"automationVersusAssistance":"review"}""");
    }
}
sealed class Store(Guid workspace,Guid task,Guid run,Guid actor,Guid dispatch) : IAtomicSchedulingStorage,IEngineeringSchedulingReads,IWorkspaceResponseDelivery
{
    public WorkflowMode Mode;public bool Current=true;public Action? BeforeWrite;public byte[]? Bytes;public int Writes;
    public Task<(Guid Dispatch,WorkflowMode Mode)?> ReadAuthorizedOutputAsync(Guid w,Guid t,Guid who,Guid r,CancellationToken ct)=>
        Task.FromResult<(Guid,WorkflowMode)?>(Current && w==workspace && t==task && who==actor && r==run ? (dispatch,Mode) : null);
    public Task<PriorEngineeringStage?> ReadPriorStageAsync(string prefix,CancellationToken ct)=>throw new NotSupportedException();
    public Task<EngineeringRunEvidence> ReadEngineeringRunAsync(Guid id,CancellationToken ct)=>throw new NotSupportedException();
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken ct=default)=>throw new NotSupportedException();
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> update,CancellationToken ct=default)=>throw new NotSupportedException();
    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid who,WorkspaceProjection target,ReadOnlyMemory<byte> payload,
        Func<bool> current,Func<CancellationToken,Task> write,CancellationToken ct)
    {
        if(target is not WorkspaceProjection.EngineeringOutput e || e.Workspace!=workspace || e.TaskId!=task ||
            e.Run!=run || e.Dispatch!=dispatch || e.Mode!=Mode || e.Continuation || who!=actor)throw new Exception("Wrong output grant.");
        BeforeWrite?.Invoke();
        if(!Current || !current())return SchedulingStatus.Denied;
        Bytes=payload.ToArray();await write(ct);Writes++;return SchedulingStatus.Applied;
    }
}
sealed class Principal(Guid actor) : IApiIdentityLinks,IApiIssuerAdapter
{
    private readonly DateTimeOffset issued=DateTimeOffset.UtcNow.AddSeconds(-1);public bool Current=true;
    public string Issuer=>"synthetic";
    public ApiIdentityLink? FindVerified(string issuer,string subject)=>Current && issuer==Issuer && subject=="synthetic"?new(actor,ApiIdentityKind.User):null;
    public bool IsVerifiedUser(Guid id)=>Current && id==actor;
    public VerifiedApiToken? VerifyAccessToken(string bearer)=>Current && bearer=="synthetic"?
        new(Issuer,bearer,"fixture-api",["workflow:run"],issued,issued,issued.AddMinutes(2),CryptoEvidence.VerifiedClassical):null;
}
