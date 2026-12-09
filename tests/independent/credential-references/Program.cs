using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Inference;
using Orchestrix.Worker.Management;

if(OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Enrolled provider custody requires its POSIX coordinator.");
const string providerId="fixture", model="fixture-model", endpoint="https://127.0.0.1:28443/v1/dispatch";
var certificate=new string('B',64);
var folder=Directory.CreateTempSubdirectory("ox-provider-references-");
var grants=Path.Combine(folder.FullName,"grants.json");
var marker=Path.Combine(folder.FullName,"credential-epoch.json");
var manifest=Path.Combine(folder.FullName,"versions.json");
var gate=Path.Combine(folder.FullName,"rotation.lock");
var deployment=Guid.NewGuid();var actor=Guid.NewGuid();var version=Guid.NewGuid();
var actorToken="synthetic-reference-actor";
var token="private-envelope-value";
var secretPath=Path.Combine(folder.FullName,version.ToString("N")+".cred");
int count=0;
void Check(bool condition,string label)
{
    if(!condition) throw new InvalidOperationException(label);
    Console.WriteLine("PASS "+label);
    ++count;
}
string Hash(byte[] source)=>Convert.ToHexStringLower(SHA256.HashData(source));
try
{
    using(var handle=PosixPrivateStorage.OpenLockFile(folder.FullName,"rotation.lock")){}
    var gateway=CreateGateway();
    string commitment;
    using(var stream=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new {endpoint,certificateSha256=certificate,provider=providerId,token})))
        commitment=ProviderCredentialVersion.Stage(folder.FullName,version,stream);
    var envelope=File.ReadAllBytes(secretPath);
    var route=JsonSerializer.SerializeToUtf8Bytes(new {version=1,routes=new[]{new {provider=providerId,model,binding=gateway.CredentialVariable,credentialVersion=version,commitment}}});
    File.WriteAllBytes(manifest,route);
    ProviderEpochCredentials Select(int generation)
    {
        var epoch=JsonSerializer.SerializeToUtf8Bytes(new {version=1,generation,phase="active",artifacts=new {provider=Hash(route)}});
        File.WriteAllBytes(marker,epoch);
        return new(new(marker,Hash(epoch)),manifest,folder.FullName);
    }
    var selected=Select(1);
    selected.RequireCoverage([gateway]);
    var entries=new InstalledCredentialReferences(deployment,selected,id=>id==providerId?gateway:null);
    var reference=entries.List().References.Single().Reference;
    var item=entries.Find(reference)!;
    Check(item.Provider==providerId && item.Version==version && item.Mechanism=="gateway-bearer" &&
        item.Purposes.SequenceEqual(["gateway-inference"]) && item.Recipient!=gateway.Recipient,"opaque selected reference and scoped recipient");
    Check(item.ExpiresAtUtc==null && item.QualifiedAtUtc==null && item.UpstreamValidity=="unknown" &&
        item.RouteQualifiedAtUtc==gateway.VerifiedAt && item.RouteExpiresAtUtc==gateway.ExpiresAt,"precise route qualification and independent unknown credential validity");
    Check(new InstalledCredentialReferences(Guid.NewGuid(),selected,_=>gateway).List().References.Single().Reference!=reference,"opaque reference bound to installation");
    try { _=new InstalledCredentialReferences(deployment,selected,_=>null); throw new Exception("Unbound public route accepted"); }
    catch(InvalidDataException){Check(true,"unbound recipient publication refused");}
    var verifyArgs=new[]{"verify-active",folder.FullName,marker,Hash(File.ReadAllBytes(marker)),manifest,providerId,version.ToString("D")};
    Check(ProviderCredentialVersion.Run(verifyArgs)==0,"local custody confirms the exact selected envelope");
    File.Move(secretPath,secretPath+".withheld");
    Check(ProviderCredentialVersion.Run(verifyArgs)==2,"unavailable local custody cannot claim private validation");
    var badProvider=verifyArgs.ToArray();badProvider[^2]="unregistered";
    Check(ProviderCredentialVersion.Run(badProvider)==2,"operator verification cannot use another provider binding");

    var grantReceipt=InstallationGrantActivation.First;
    void Grant(params string[] purposes)
    {
        var encoded=JsonSerializer.SerializeToUtf8Bytes(new {version=1,deployment,grants=purposes.Select(operation=>new {principal=actor,operation})});
        File.WriteAllBytes(grants,encoded);grantReceipt=InstallationGrantActivation.Activate(grants,deployment,grantReceipt,Hash(encoded)).ToString("D");
    }
    var all=new[]{InstallationManagementApi.ReadCredentials,InstallationManagementApi.ValidateCredentials,InstallationManagementApi.Providers};
    Grant(all);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE",grants);
    var issuer=new FixtureIssuer(actorToken);
    var identity=new ManagementIdentity(new(new Links(actor),new(TimeSpan.FromMinutes(5),CryptoRequirement.Classical,CryptoRequirement.Classical),TimeProvider.System),
        [issuer],"management");
    var config=ManagementOperationalConfiguration.Read(k=>k=="ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID"?deployment.ToString("D"):null);
    var evidence=new Journal();Action? onStarting=null;
    var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{Args=[]});
    builder.Services.AddRouting();builder.Logging.ClearProviders();
    builder.WebHost.UseKestrel(o=>{o.Limits.MaxRequestBodySize=0;o.Listen(IPAddress.Loopback,0);});
    await using var app=builder.Build();
    app.Use(async(ctx,next)=>{ctx.Response.OnStarting(()=>{onStarting?.Invoke();return Task.CompletedTask;});await next();});
    InstallationManagementApi.MapWithCredentialReferences(app,identity,evidence,config,null,_=>Task.FromResult(true),
        _=>CryptoEvidence.VerifiedClassical,null,_=>null,null,entries);
    await app.StartAsync();
    var address=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
    using var http=new HttpClient(new SocketsHttpHandler{UseProxy=false}){BaseAddress=address,Timeout=TimeSpan.FromSeconds(10)};
    async Task<(int Code,string Body)> Request(string path,string caller,string? payload=null)
    {
        using var req=new HttpRequestMessage(payload==null?HttpMethod.Get:HttpMethod.Post,"/api/v1/platform/credential-references"+path);
        req.Headers.Authorization=new("Bearer",caller);
        if(payload!=null)req.Content=new StringContent(payload,Encoding.UTF8,"application/json");
        using var response=await http.SendAsync(req);
        return ((int)response.StatusCode,await response.Content.ReadAsStringAsync());
    }
    var list=await Request("",actorToken);
    var page=JsonDocument.Parse(list.Body).RootElement.GetProperty("references");
    Check(list.Code==200 && page.GetArrayLength()==1 && page[0].GetProperty("ref").GetString()==reference,
        "authorized page works with the private envelope absent");
    var detail=await Request("/"+reference,actorToken);
    Check(detail.Code==200 && JsonDocument.Parse(detail.Body).RootElement.GetProperty("version").GetGuid()==version &&
        !new[]{commitment,token,endpoint,gateway.CredentialVariable,folder.FullName,Convert.ToBase64String(envelope)}.Any(s=>detail.Body.Contains(s,StringComparison.Ordinal)),
        "read returns selected version without bindings, commitments, token or custody location");
    Check((await Request("/"+new string('f',64),actorToken)).Code==404 &&
        (await Request("/bad",actorToken)).Code==400 && (await Request("?page=1",actorToken)).Code==400,"unknown or malformed references and unbounded queries refused");
    Check((await Request("","providers-only")).Code!=200 && (await Request("","credentials-only")).Code==403,
        "independent provider and credential disclosure scopes are mandatory");
    Grant(InstallationManagementApi.ReadCredentials,InstallationManagementApi.ValidateCredentials);
    Check((await Request("",actorToken)).Code==403,"provider disclosure grant is independently required");
    Grant(InstallationManagementApi.Providers);
    Check((await Request("",actorToken)).Code==403,"provider inventory authority does not imply credential visibility");
    Grant(all);
    var op=Guid.NewGuid();var uri="/"+reference+"/operations";
    string Body(string receipt,string action="validate-selection")=>JsonSerializer.Serialize(new {operation=op,expectedVersion=version,expectedReceipt=receipt,action});
    Check((await Request(uri,"reviewer",Body(item.Receipt))).Code!=200,"viewer cannot validate without separate grant scope");
    Check((await Request(uri,actorToken,Body(new string('e',64)))).Code==409,"retired or substituted selection receipt refused");
    Check((await Request(uri,actorToken,Body(item.Receipt,"rotate"))).Code==400 &&
        (await Request(uri,actorToken,Body(item.Receipt).Replace("\"action\"","\"unexpected\":true,\"action\""))).Code==400,"mutation and arbitrary external flows declined");
    var validation=await Request(uri,actorToken,Body(item.Receipt));var v=JsonDocument.Parse(validation.Body).RootElement;
    Check(validation.Code==200 && v.GetProperty("operation").GetGuid()==op && v.GetProperty("state").GetString()=="selection-validated" &&
        v.GetProperty("ref").GetString()==reference && v.GetProperty("version").GetGuid()==version && v.GetProperty("receipt").GetString()==item.Receipt,
        "bounded validation returns exact actor-requested public selection");
    Check((await Request(uri,actorToken,Body(item.Receipt))).Body==validation.Body &&
        evidence.Rows.Any(r=>r.Outcome==GovernanceOutcome.Resolved && r.Request==op && r.Actor==actor && r.Deployment==deployment && r.Adapter==GovernanceAdapter.Credentials),
        "repeat validation remains read-only and disclosure evidence identifies the operation and actor");
    evidence.Offline=true;
    Check((await Request("",actorToken)).Code==503,"journal outage suppresses credential metadata");
    evidence.Offline=false;
    bool grantBlocked=false,epochBlocked=false;
    onStarting=()=>{
        try{using var hold=InstallationGrantActivation.Hold(grants,writer:true);}
        catch(IOException){grantBlocked=true;}
        using var dir=PosixPrivateStorage.OpenDirectory(folder.FullName);
        using var handle=PosixPrivateStorage.OpenReceipt(dir,"rotation.lock")!;
        epochBlocked=!PosixPrivateStorage.TryLock(handle,shared:false);
    };
    Check((await Request("/"+reference,actorToken)).Code==200 && grantBlocked && epochBlocked,
        "grant withdrawal and epoch rollover are both excluded at the actual HTTP handoff");
    onStarting=null;
    using var relay=new HttpClient(new LocalTransport(address));
    var terminal=new StringWriter();
    var cli=new EngineerClient(relay,new Uri("https://install.invalid/"),terminal); cli.SignIn(actorToken);
    Check(await cli.ExecuteAsync(["platform","credentials"],true,true)==0 && terminal.ToString().Contains(reference),"headless inventory uses the same credential authority");
    Check(await cli.ExecuteAsync(["platform","credential",reference],true,true)==0 &&
        await cli.ExecuteAsync(["platform","validate-credential",op.ToString("D"),reference,version.ToString("D"),item.Receipt],true,true)==0,
        "headless detail and validation use the actual Worker routes");
    var rolled=Select(2);
    var replacement=new InstalledCredentialReferences(deployment,rolled,_=>gateway).List().References.Single();
    Check(replacement.Reference==reference && replacement.Version==version && replacement.Receipt!=item.Receipt,"re-activating the same UUID under a new epoch invalidates prior receipts");
    Check((await Request("/"+reference,actorToken)).Code==503,"old process cannot disclose after epoch rollover");
    await app.StopAsync();
    File.Move(secretPath+".withheld",secretPath);
    var corrupted=File.ReadAllBytes(secretPath);corrupted[^1]^=1;File.WriteAllBytes(secretPath,corrupted);
    verifyArgs[3]=Hash(File.ReadAllBytes(marker));
    Check(ProviderCredentialVersion.Run(verifyArgs)==2,"operator proof rejects substituted bytes under a retained version UUID");
    var otherVersion=Guid.NewGuid();
    using(var wrong=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new {provider=providerId,certificateSha256=certificate,
        endpoint="https://127.0.0.1:18443/other",token})))
    {
        var otherCommitment=ProviderCredentialVersion.Stage(folder.FullName,otherVersion,wrong);
        route=JsonSerializer.SerializeToUtf8Bytes(new {version=1,routes=new[]{new {provider=providerId,model,binding=gateway.CredentialVariable,
            credentialVersion=otherVersion,commitment=otherCommitment}}});
        File.WriteAllBytes(manifest,route); _=Select(3);
        verifyArgs[3]=Hash(File.ReadAllBytes(marker));verifyArgs[^1]=otherVersion.ToString("D");
        Check(ProviderCredentialVersion.Run(verifyArgs)==2,"a genuine private version for a different endpoint cannot attest to this route");
    }
    Console.WriteLine($"Credential reference checks: {count} passed, 0 failed, 0 skipped.");
}
finally
{
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE",null);
    folder.Delete(true);
}

QualifiedGateway CreateGateway()
{
    var now=DateTimeOffset.UtcNow;
    using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var anchor=Path.Combine(folder.FullName,"authority.der");
    File.WriteAllBytes(anchor,key.ExportSubjectPublicKeyInfo());
    var payload=JsonSerializer.SerializeToUtf8Bytes(new {version=1,contract="orchestrix-inference-v1",provider=providerId,model,
        funding="local",endpoint,certificateSha256=certificate,recipient="fixture",location="inside",enforcement="contained-offline-v1",
        healthy=true,modelReady=true,assessmentSha256=new string('A',64),localMemoryMiB=256,maximumConcurrent=1,
        priceVersion="fixture-v1",currency="USD",maximumUsd=0,prepaidBalanceUsd=(decimal?)null,inputBytes=4096,inputTokens=4096,outputTokens=128,outputBytes=512,
        verifiedAt=now,statusExpiresAt=now.AddMinutes(5),expiresAt=now.AddMinutes(10),
        observations=new[]{"first","second"}.Select(fixture=>new {fixture,reviewVersion="v1",reviewedAt=now,latencyMs=1,totalTokens=5,passed=true})});
    var path=Path.Combine(folder.FullName,"qualification.json");
    File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(new {version=1,algorithm="ES256",payload,signature=
        key.SignData(payload,HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation)}));
    return QualifiedGateway.Load(path,anchor);
}
sealed class Links(Guid actor):IApiIdentityLinks
{
    public ApiIdentityLink? FindVerified(string issuer,string subject)=>issuer=="fixture" && subject=="reviewer"?new(actor,ApiIdentityKind.User):null;
}
sealed class FixtureIssuer(string token):IApiIssuerAdapter
{
    public string Issuer=>"fixture";
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var scopes=bearer==token?new[]{"platform:providers:read","platform:credentials:read","platform:credentials:validate"}:
            bearer switch{"reviewer"=>["platform:providers:read","platform:credentials:read"],"providers-only"=>["platform:providers:read"],
                "credentials-only"=>["platform:credentials:read"],_=>[]};
        var now=DateTimeOffset.UtcNow.AddSeconds(-1);
        return scopes.Length==0?null:new(Issuer,"reviewer","management",scopes.ToImmutableArray(),now,now,now.AddMinutes(1),CryptoEvidence.VerifiedClassical);
    }
}
sealed class Journal:IGovernanceDecisionJournal
{
    internal bool Offline;
    internal System.Collections.Concurrent.ConcurrentQueue<GovernanceAttribution> Rows {get;}=new();
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution entry,SecurityDecision classification,CancellationToken token)
    {
        if(Offline)throw new IOException("Synthetic unavailable journal.");
        Rows.Enqueue(entry);return Task.CompletedTask;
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
