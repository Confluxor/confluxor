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

var root=Directory.CreateTempSubdirectory("orx-rule-projection-");
var deployment=Guid.NewGuid();
var actor=Guid.NewGuid();
var grantFile=Path.Combine(root.FullName,"grants.json");
var activation=InstallationGrantActivation.First;
const string read="installation.governance.read";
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
    Grant(read);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE",grantFile);
    var journal=new Journal();
    var builder=WebApplication.CreateEmptyBuilder(new(){Args=[]});
    builder.Services.AddRouting();builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
    await using var app=builder.Build();
    InstallationManagementApi.Map(app,identity,journal,config,null,_=>Task.FromResult(true),_=>CryptoEvidence.VerifiedClassical,null,_=>null);
    await app.StartAsync();
    using var http=new HttpClient{BaseAddress=new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())};
    async Task<(int Status,string Data)> Fetch(string token="human",string query="")
    {
        using var req=new HttpRequestMessage(HttpMethod.Get,"/api/v1/platform/governance/rules"+query);
        req.Headers.Authorization=new("Bearer",token);
        using var res=await http.SendAsync(req);
        if(res.IsSuccessStatusCode && res.Headers.CacheControl?.NoStore!=true)throw new Exception("Missing transport cache control");
        return ((int)res.StatusCode,await res.Content.ReadAsStringAsync());
    }
    var response=await Fetch();
    using var doc=JsonDocument.Parse(response.Data);
    var page=doc.RootElement;
    var expected=new[]{"audit-integrity","containment","credential-isolation","financial-integrity","privileged-exception-integrity",
        "publication-authorization","tenant-isolation","test-integrity"};
    var rules=page.GetProperty("rules").EnumerateArray().ToArray();
    Check(response.Status==200 && page.GetProperty("policyVersion").GetInt32()==GuardrailExceptionApi.PolicyVersion &&
        rules.Select(r=>r.GetProperty("rule").GetString()).SequenceEqual(expected),"all eight foundational rules returned once in stable order");
    foreach(var rule in rules)
    {
        var id=rule.GetProperty("rule").GetString()!;
        Check(rule.EnumerateObject().Count()==4 && !rule.GetProperty("exceptionEligible").GetBoolean() &&
              rule.GetProperty("version").GetInt32()==1 && rule.GetProperty("consequence").GetString()==GuardrailExceptionApi.Consequence(id),
              "projection matches protected owner refusal for "+id);
    }
    Check(page.EnumerateObject().Count()==2 && !response.Data.Contains(actor.ToString()) && !response.Data.Contains(deployment.ToString()),
        "no private decisions, principals or deployments disclosed");
    Check(journal.Entries[^1] is {Outcome:GovernanceOutcome.Resolved} entry && entry.Actor==actor && entry.Deployment==deployment,
        "actual disclosure records actor and deployment");
    Check(await Fetch("unscoped")== (401,""),"unauthorized token scope returns no rules");
    Check(await Fetch(query:"?workspace="+Guid.NewGuid())== (400,""),"workspace selector refused");
    Grant();
    Check(await Fetch()==(403,""),"withdrawn installation authorization denies catalog");
    Grant(read);
    journal.Withdraw=()=>Grant();
    Check(await Fetch()==(403,"") && journal.Entries[^1].Outcome==GovernanceOutcome.Denied,"concurrent withdrawal suppresses staged rules");
    Grant(read);
    var output=new StringWriter();
    using var bridge=new HttpClient(new Forward(http));
    var cli=new Orchestrix.Cli.EngineerClient(bridge,new Uri("https://management.fixture/"),output);
    cli.SignIn("human");
    var result=await cli.ExecuteAsync(["platform","governance-rules"],false,true);
    Check(result==0 && output.ToString().Contains("financial-integrity") && !output.ToString().Contains("private-"),
        "headless client uses the same installed governance endpoint without workspace selection");
    await app.StopAsync();
}
finally {Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE",null);root.Delete(true);}
Console.WriteLine($"Foundational projection checks: {count} passed, 0 failed, 0 skipped.");

sealed class Forward(HttpClient origin):HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        var forward=new HttpRequestMessage(request.Method,new Uri(origin.BaseAddress!,request.RequestUri!.PathAndQuery));
        forward.Headers.Authorization=request.Headers.Authorization;
        return origin.SendAsync(forward,token);
    }
}

sealed class Observer(Guid actor) : IApiIdentityLinks,IApiIssuerAdapter
{
    public string Issuer=>"governance-fixture";
    public ApiIdentityLink? FindVerified(string issuer,string subject)=>issuer==Issuer ? new(actor,ApiIdentityKind.User) : null;
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var now=DateTimeOffset.UtcNow.AddSeconds(-1);
        return new(Issuer,"user","management",bearer=="human"?["platform:governance:read"]:[],now,now,now.AddMinutes(1),CryptoEvidence.VerifiedClassical);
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
