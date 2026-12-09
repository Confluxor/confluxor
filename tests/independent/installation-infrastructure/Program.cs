using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;
using Orchestrix.Worker.Workflows;

var root=Directory.CreateTempSubdirectory("private-infra-");
var deployment=Guid.NewGuid(); var actor=Guid.NewGuid();
var grantFile=Path.Combine(root.FullName,"grants.json");
var receipt=InstallationGrantActivation.First;
const string operation="installation.infrastructure.read";
void Grant(params string[] operations)
{
    var bytes=JsonSerializer.SerializeToUtf8Bytes(new {version=1,deployment,grants=operations.Select(operation=>new {principal=actor,operation})});
    File.WriteAllBytes(grantFile+".new",bytes); File.Move(grantFile+".new",grantFile,true);
    receipt=InstallationGrantActivation.Activate(grantFile,deployment,receipt,Convert.ToHexStringLower(SHA256.HashData(bytes))).ToString("D");
}
int count=0;
void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);count++;Console.WriteLine("PASS "+name);}
try
{
    var issued=new Observer(actor);
    var identity=new ManagementIdentity(new(issued,new(TimeSpan.FromMinutes(2),CryptoRequirement.Classical,CryptoRequirement.Classical),TimeProvider.System),[issued],"management");
    var config=ManagementOperationalConfiguration.Read(k=>k.EndsWith("DEPLOYMENT_ID",StringComparison.Ordinal)?deployment.ToString("D"):null);
    var empty=new InstallationInfrastructure(null,null,null,0).Read();
    Check(empty.Execution is { State:"unconfigured",Mechanism:null,WorkerSlots:0,Source:"none",Topology:"management-only",Containment:null } && empty.Readiness.MaintenanceEvidence==null,
        "headless control plane reports no engineering executor and unknown maintenance evidence");
    var target=Path.Combine(root.FullName,"private-deployment.json");
    var bare=root.CreateSubdirectory("private-repo");var output=root.CreateSubdirectory("private-build");
    var gitName=OperatingSystem.IsWindows()?"git.exe":"git";
    var git=(Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator).Select(p=>Path.Combine(p,gitName)).First(File.Exists);
    var declaration=JsonSerializer.SerializeToUtf8Bytes(new {version=1,profile="offline-rehearsal",workspace=Guid.NewGuid(),connection=Guid.NewGuid(),
        container="sensitive-unit",repository="private-repository",bareRepository=bare.FullName,gitExecutable=git,
        baseRevision=new string('1',40),readPaths=new[]{"settings.json"},writablePaths=new[]{"settings.json"},checks=new[]{"json-property"},
        jsonCheckPath="settings.json",jsonCheckProperty="value",jsonCheckExpected="private-value",outputDirectory=output.FullName});
    File.WriteAllBytes(target,declaration);
    var actualCatalog=StockEngineeringCatalog.Load(target,new DenyingStore(),TimeProvider.System);
    var infra=new InstallationInfrastructure(actualCatalog,target,null,2);
    Check(infra.Current() && infra.Read().Execution is {State:"configured",Mechanism:"declarative",Source:"deployment",WorkerSlots:2,Topology:"worker",Containment:"declarative-checks",HostLocation:null,MemoryLimitBytes:null},
        "inventory derives mechanism from the actual validated stock catalog and Worker slot count");
    Check(new InstallationInfrastructure(actualCatalog,target,null,3).Read().Revision!=infra.Read().Revision &&
        infra.Read().Revision!=empty.Revision,"component revision changes with public operating configuration");
    Grant(operation);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE",grantFile);
    var journal=new Journal();
    var builder=WebApplication.CreateEmptyBuilder(new(){Args=[]});
    builder.Services.AddRouting();builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
    await using var app=builder.Build();
    Action? atStart=null;
    app.Use(async (ctx,next)=>{ctx.Response.OnStarting(()=>{atStart?.Invoke();return Task.CompletedTask;});await next(ctx);});
    InstallationManagementApi.MapWithInfrastructure(app,identity,journal,config,null,_=>Task.FromResult(false),_=>CryptoEvidence.VerifiedClassical,
        null,_=>null,null,null,null,infra);
    await app.StartAsync();
    var address=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
    using var http=new HttpClient{BaseAddress=address};
    async Task<(int Status,string Data)> Fetch(string token="human",string query="",HttpContent? body=null)
    {
        using var req=new HttpRequestMessage(HttpMethod.Get,"/api/v1/platform/infrastructure"+query){ Content=body };
        req.Headers.Authorization=new("Bearer",token);
        using var res=await http.SendAsync(req);
        if(res.IsSuccessStatusCode && res.Headers.CacheControl?.NoStore!=true)throw new Exception("Missing no-store");
        return ((int)res.StatusCode,await res.Content.ReadAsStringAsync());
    }
    var response=await Fetch();
    using var doc=JsonDocument.Parse(response.Data);var page=doc.RootElement;var observed=page.GetProperty("observed");
    Check(response.Status==200 && page.GetProperty("revision").GetString()==infra.Read().Revision &&
        page.GetProperty("execution").GetProperty("workerSlots").GetInt32()==2,"authorized versioned read reflects the actual active composition");
    Check(observed.GetProperty("logicalProcessors").GetInt32()==Environment.ProcessorCount && observed.GetProperty("processArchitecture").GetString()==RuntimeInformation.ProcessArchitecture.ToString()
        && observed.GetProperty("osArchitecture").GetString()==RuntimeInformation.OSArchitecture.ToString() &&
        observed.GetProperty("process64Bit").GetBoolean()==Environment.Is64BitProcess,"runtime observations match the actual process and OS");
    Check(page.GetProperty("readiness").GetProperty("state").GetString()=="unverified" &&
        page.GetProperty("readiness").GetProperty("maintenanceEvidence").ValueKind==JsonValueKind.Null,
        "host architecture and configured slots do not claim measured execution or maintenance qualification");
    Check(page.EnumerateObject().Count()==6 && observed.EnumerateObject().Count()==6 && !response.Data.Contains(root.FullName) &&
        !response.Data.Contains("sensitive-unit") && !response.Data.Contains("private-") && !response.Data.Contains(actor.ToString()) &&
        !response.Data.Contains(deployment.ToString()),"bounded projection excludes paths, private labels, actors and deployment identifiers");
    Check(journal.Entries.Last() is {Outcome:GovernanceOutcome.Resolved} e && e.Actor==actor && e.Deployment==deployment &&
        e.ArtifactDigest==Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(response.Data))),
        "durable completion evidence binds the actual recipient and exact response bytes");
    Check((await Fetch("other-scope")).Status==401,"installation observability identity scope alone denied");
    Check((await Fetch(query:"?name=private")).Status==400 && (await Fetch(body:new StringContent("unexpected"))).Status==400,
        "free-form filters and request bodies rejected");
    using var relay=new HttpClient(new LocalTransport(address));var outputCli=new StringWriter();
    var cli=new EngineerClient(relay,new Uri("https://management.invalid/"),outputCli);cli.SignIn("human");
    Check(await cli.ExecuteAsync(["platform","infrastructure"],true,true)==0 && outputCli.ToString().Contains(infra.Read().Revision),
        "unscoped headless CLI retrieves the same configuration revision");
    File.AppendAllText(target," ");
    Check((await Fetch()).Status==409,"changed declarative source cannot be presented as current");
    File.WriteAllBytes(target,declaration);
    atStart=()=>File.AppendAllText(target," ");
    try
    {
        var late=await Fetch();
        Check(late.Status!=200 || !late.Data.Contains("logicalProcessors"),"response suppresses data on late source drift");
    }
    catch(HttpRequestException){Check(true,"late source drift aborts response");}
    atStart=null;File.WriteAllBytes(target,declaration);
    Grant("installation.observability.read");
    Check((await Fetch()).Status==403,"current runtime grant does not imply infrastructure access");
    Grant(operation);journal.Withdraw=()=>Grant();
    Check((await Fetch()).Status==403,"installation activation revoked before handoff prevents infrastructure disclosure");
    journal.Offline=true;
    Check((await Fetch()).Status==503,"journal interruption fails closed");
    await app.StopAsync();
}
finally {Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE",null);root.Delete(true);}
Console.WriteLine($"Infrastructure checks: {count} passed, 0 failed, 0 skipped.");

sealed class DenyingStore:IAtomicSchedulingStorage
{
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> operation,CancellationToken token=default)=>throw new InvalidOperationException();
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token=default)=>throw new InvalidOperationException();
}
sealed class Observer(Guid actor):IApiIdentityLinks,IApiIssuerAdapter
{
    public string Issuer=>"infrastructure-fixture";
    public ApiIdentityLink? FindVerified(string issuer,string subject)=>issuer==Issuer?new(actor,ApiIdentityKind.User):null;
    public VerifiedApiToken? VerifyAccessToken(string token)
    {
        var now=DateTimeOffset.UtcNow.AddSeconds(-1);
        return new(Issuer,"person","management",token=="human"?["identity:read","platform:infrastructure:read"]:["platform:observe"],
            now,now,now.AddMinutes(1),CryptoEvidence.VerifiedClassical);
    }
}
sealed class Journal:IGovernanceDecisionJournal
{
    internal List<GovernanceAttribution> Entries {get;}=[];
    internal Action? Withdraw;
    internal bool Offline;
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution row,SecurityDecision classification,CancellationToken token)
    {
        if(Offline) throw new IOException("Synthetic journal outage");
        Entries.Add(row);
        var change=Withdraw;Withdraw=null;change?.Invoke();
        return Task.CompletedTask;
    }
}
sealed class LocalTransport(Uri address):HttpMessageHandler
{
    private readonly HttpClient local=new(new SocketsHttpHandler{UseProxy=false});
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
    {
        using var forwarded=new HttpRequestMessage(req.Method,new Uri(address,req.RequestUri!.PathAndQuery));
        forwarded.Headers.Authorization=req.Headers.Authorization;
        if(req.Content!=null)
        {
            forwarded.Content=new ByteArrayContent(await req.Content.ReadAsByteArrayAsync(ct));
            forwarded.Content.Headers.ContentType=new MediaTypeHeaderValue("application/json");
        }
        return await local.SendAsync(forwarded,ct);
    }
    protected override void Dispose(bool disposing){if(disposing)local.Dispose();base.Dispose(disposing);}
}
