using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Worker.Management;

var root=Directory.CreateTempSubdirectory("orx-sampler-test-");
var deployment=Guid.NewGuid();
var actor=Guid.NewGuid();
var grantFile=Path.Combine(root.FullName,"grants.json");
var activation=InstallationGrantActivation.First;
const string read="installation.observability.read", history="installation.runtime.read";
void Grant(params string[] operations)
{
    var bytes=JsonSerializer.SerializeToUtf8Bytes(new {version=1,deployment,grants=operations.Select(operation=>new {principal=actor,operation})});
    File.WriteAllBytes(grantFile+".new",bytes);
    File.Move(grantFile+".new",grantFile,true);
    activation=InstallationGrantActivation.Activate(grantFile,deployment,activation,Convert.ToHexStringLower(SHA256.HashData(bytes))).ToString("D");
}
var count=0;
void Check(bool ok,string label)
{
    if(!ok)throw new InvalidDataException(label);
    Console.WriteLine("PASS "+label);
    count++;
}
try
{
    var issued=new Observer(actor);
    var identity=new ManagementIdentity(new(issued,new(TimeSpan.FromMinutes(2),CryptoRequirement.Classical,CryptoRequirement.Classical),
        TimeProvider.System),[issued],"management");
    var config=ManagementOperationalConfiguration.Read(name=>name.EndsWith("DEPLOYMENT_ID",StringComparison.Ordinal)?deployment.ToString("D"):null);
    var profile=new RuntimeTelemetryConfiguration(1,1,128,32,1,1,deployment,null);
    Check(InstallationManagementApi.ProjectRuntime(null) is {State:"unavailable",SampleIntervalSeconds:null,Samples.Length:0},"disabled sampler is explicit");
    RuntimeObservation observed;
    using(var sampler=new RuntimeTelemetry(profile,root.FullName,2,null,null,()=>[]))
    {
        Check(InstallationManagementApi.ProjectRuntime(sampler) is {State:"awaiting-sample",SampleIntervalSeconds:1,Samples.Length:0},"unsampled service has no measured zeros");
        await sampler.StartAsync(default);
        using var wait=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while(sampler.Read()==null)await Task.Delay(20,wait.Token);
        observed=sampler.Read()!;
        var point=InstallationManagementApi.ProjectRuntime(sampler).Samples[^1];
        Check(point.Queued==null && point.Reconciliation==null && point.Running==null && point.ResidentBytes==observed.ResidentBytes,
            "real sampler retains unknown scheduler and measured process value");
        await sampler.StopAsync(wait.Token);
    }
    var time=DateTimeOffset.UtcNow.AddMinutes(-2);
    var past=Enumerable.Range(0,65).Select(n=>observed with {ObservedAt=time.AddSeconds(n),
        ProcessCpuCores=n/10d,ResidentBytes=n,Providers=[new("private-provider","private-qualification",null,null)],
        Scheduler=new SchedulerHealth(n,n,2*n,n,n+1,n,n,null,n,n,null,true)
            {ProviderLeases=new Dictionary<string,long>{{"private-route",1}}}}).Reverse().ToArray();
    var span=new RuntimeSpan("private-operation","private-trace","private-span",null,Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),
        Guid.NewGuid(),time,0.5);
    var statePath=Path.Combine(root.FullName,"operations-v1.json");
    File.WriteAllBytes(statePath,JsonSerializer.SerializeToUtf8Bytes(new RuntimeHistory(1,deployment,past,
        [span,span with { Operation="1" },span with { Operation="Recovery",Milliseconds=0 },
         ..Enumerable.Range(1,20).Select(n=>span with { Operation="Verification", Milliseconds=n })]),RuntimeTelemetryConfiguration.Json));
    using var restored=new RuntimeTelemetry(profile,root.FullName,1,null,null,()=>[]);
    using var other=new RuntimeTelemetry(profile with {Deployment=Guid.NewGuid()},root.FullName,1,null,null,()=>[]);
    Check(InstallationManagementApi.ProjectRuntime(other).State=="awaiting-sample","foreign deployment history excluded");
    Grant(read,history);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE",grantFile);
    var journal=new Journal();
    var builder=WebApplication.CreateEmptyBuilder(new(){Args=[]});
    builder.Services.AddRouting();builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
    await using var app=builder.Build();
    InstallationManagementApi.Map(app,identity,journal,config,restored,_=>Task.FromResult(true),_=>CryptoEvidence.VerifiedClassical,null,_=>null);
    await app.StartAsync();
    using var http=new HttpClient{BaseAddress=new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())};
    async Task<(int Status,string Data)> Fetch(string token="human",string query="")
    {
        using var req=new HttpRequestMessage(HttpMethod.Get,"/api/v1/platform/runtime"+query);
        req.Headers.Authorization=new("Bearer",token);
        using var res=await http.SendAsync(req);
        if(res.IsSuccessStatusCode && res.Headers.CacheControl?.NoStore!=true)throw new Exception("Missing transport cache control");
        return ((int)res.StatusCode,await res.Content.ReadAsStringAsync());
    }
    var response=await Fetch();
    using var doc=JsonDocument.Parse(response.Data);
    var page=doc.RootElement;var samples=page.GetProperty("samples").EnumerateArray().ToArray();
    Check(response.Status==200 && page.GetProperty("state").GetString()=="retained" && page.GetProperty("sampleIntervalSeconds").GetInt32()==1 &&
        samples.Length==60,"resolved sampler returns latest sixty observations");
    Check(samples.Select(s=>s.GetProperty("observedAtUtc").GetDateTimeOffset()).SequenceEqual(Enumerable.Range(5,60).Select(n=>time.AddSeconds(n))),
        "retained history sorted chronologically after a clock change");
    Check(samples.Select((s,i)=>s.GetProperty("queued").GetInt64()==i+5 && s.GetProperty("running").GetInt64()==(i+5)*2 &&
        s.GetProperty("reconciliation").GetInt64()==i+6 && s.GetProperty("cpuCores").GetDouble()==(i+5)/10d).All(b=>b),"public values match exact aggregate source");
    Check(samples.All(s=>s.EnumerateObject().Count()==6) && !response.Data.Contains("private-") && !response.Data.Contains(deployment.ToString()),
        "no provider, trace, deployment, tenant or job identifiers in projection");
    var groups=page.GetProperty("timings").EnumerateArray().ToArray();
    Check(groups.Length==2 && groups[0].GetProperty("operation").GetString()=="Recovery" &&
        groups[0].GetProperty("smallSample").GetBoolean() && groups[0].GetProperty("p95Ms").GetDouble()==0,
        "zero-duration observation is reported with its actual small cohort");
    var verification=groups[1];
    Check(verification.GetProperty("operation").GetString()=="Verification" && verification.GetProperty("samples").GetInt32()==20 &&
        verification.GetProperty("p50Ms").GetDouble()==10 && verification.GetProperty("p95Ms").GetDouble()==19 &&
        verification.GetProperty("p99Ms").GetDouble()==20 && !verification.GetProperty("smallSample").GetBoolean() &&
        verification.GetProperty("coverage").GetString()=="Retained completed spans","nearest-rank latencies match the retained samples");
    try { OperationTiming.From("Recovery",[1,double.NaN]);throw new Exception("Invalid evidence accepted"); }
    catch(InvalidDataException){Check(true,"invalid durations cannot bias a reported percentile");}
    Check(journal.Entries[^1] is {Rule:GovernanceRule.OperationalMonitoring,Outcome:GovernanceOutcome.Resolved} last &&
        last.Actor==actor && last.Deployment==deployment,"journal binds recipient, deployment and completed handoff");
    Check(await Fetch("unscoped")== (401,""),"missing token scope denies read");
    Check(await Fetch(query:"?workspace="+Guid.NewGuid())== (400,""),"tenant query cannot select a global sample dimension");
    Grant(history);
    Check(await Fetch()==(403,""),"runtime history alone cannot acquire base observability authority");
    Grant(read);
    Check(await Fetch()==(403,""),"observability grant cannot implicitly acquire runtime history");
    Grant(read,history);
    journal.Withdraw=()=>Grant(read);
    Check(await Fetch()==(403,"") && journal.Entries[^1].Outcome==GovernanceOutcome.Denied,"grant withdrawal suppresses staged runtime samples");
    await app.StopAsync();
}
finally {Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE",null);root.Delete(true);}
Console.WriteLine($"Runtime history checks: {count} passed, 0 failed, 0 skipped.");

sealed class Observer(Guid actor) : IApiIdentityLinks,IApiIssuerAdapter
{
    public string Issuer=>"runtime-fixture";
    public ApiIdentityLink? FindVerified(string issuer,string subject)=>issuer==Issuer ? new(actor,ApiIdentityKind.User) : null;
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var now=DateTimeOffset.UtcNow.AddSeconds(-1);
        return new(Issuer,"user","management",bearer=="human"?["platform:observe"]:[],now,now,now.AddMinutes(1),CryptoEvidence.VerifiedClassical);
    }
}
sealed class Journal : IGovernanceDecisionJournal
{
    public List<GovernanceAttribution> Entries {get;}=[];
    public Action? Withdraw;
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision,SecurityDecision classification,CancellationToken token)
    {
        Entries.Add(decision);
        var change=Withdraw; Withdraw=null;change?.Invoke();
        return Task.CompletedTask;
    }
}
