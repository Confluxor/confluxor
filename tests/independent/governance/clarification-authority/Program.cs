using System.Collections.Immutable;
using Npgsql;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Worker.Management;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

PostgreSqlConnectionSource? runtime=null;
IAtomicSchedulingStorage storage;
if (args is ["native",var chain,var portText])
{
    if (!int.TryParse(portText,out var port) || port is <1024 or >65535 || !Console.IsInputRedirected) throw new ArgumentException("Expected fixture port and redirected synthetic password.");
    var lineage=chain switch {"portable"=>PostgreSqlMigrationLineage.PortableV1,"legacy"=>PostgreSqlMigrationLineage.Legacy,_=>throw new ArgumentException()};
    var deployment=lineage==PostgreSqlMigrationLineage.Legacy ? PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
    var secret=Console.ReadLine() ?? throw new InvalidDataException();
    PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose)=>new(new PostgreSqlConnectionOptions(purpose,PostgreSqlTlsMode.DisableOnLoopback,deployment,lineage)
    {Host="127.0.0.1",Port=port,Database=deployment.Test.Database,
        Username=purpose==PostgreSqlConnectionPurpose.TestMigration ? deployment.Test.Migrator : deployment.Test.Runtime},secret);
    await using(var migrator=Connect(PostgreSqlConnectionPurpose.TestMigration))
    {
        var applied=await new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage)).RunAsync(migrator,new(MigrationAction.Apply,AllowMigration:true));
        if (applied.Error!=MigrationError.None) throw new Exception("Fixture migration failed.");
    }
    runtime=Connect(PostgreSqlConnectionPurpose.TestRuntime);
    storage=new PostgreSqlOrchestrationPersistence(runtime);
}
else if (args.Length==0) storage=new Memory();
else throw new ArgumentException("Unexpected arguments.");
await using var ownership=runtime;
var workspace=Guid.NewGuid();var owner=Guid.NewGuid();var other=Guid.NewGuid();
const string provider="synthetic-clarification";
var slots=new ResourceKey(ResourceKind.ConcurrentExecutions);
await storage.TransactAsync(tx=>
{
    tx.BootstrapWorkspace(workspace,owner);
    tx.ChangeMembership(workspace,owner,other,0,MembershipChange.Invite);
    tx.ChangeMembership(workspace,other,other,1,MembershipChange.Accept);
    tx.Configure(new(Guid.NewGuid(),CapacityScope.Global,null,slots,5));
    tx.Configure(new(Guid.NewGuid(),CapacityScope.Provider,provider,slots,5));
    return true;
});
var scheduler=new DurableScheduling(storage);
var proof=new string('a',64);
async Task<(ClarificationDecision Decision,long Version)> Prepare(ClarificationChange change)
{
    var run=Guid.NewGuid();var task=Guid.NewGuid();
    var scope=new StepInputScope(workspace.ToString("D"),task.ToString("D"),"fixture-v1");
    var now = DateTimeOffset.UtcNow;
    if (storage is PostgreSqlOrchestrationPersistence relational &&
        await relational.RegisterTaskAsync(new(scope.Task, null, now), default) != PersistenceWriteResult.Applied)
        throw new InvalidDataException("Fixture task registration failed.");
    var work=new ScheduledWork(run,provider,scope.Task,null,"fixture-question",scope.Revision,ExecutionFunding.Local,[],now);
    var definition=new StepInputDefinition(1,"v1","investigate",WorkflowMode.Analyze,[WorkflowBoundary.Enqueue,WorkflowBoundary.Resume],
        [new("approve","Approve?",TimeSpan.FromHours(1),[new(ContextOrigin.OwnerDecision,"question-answer")],["yes"])]);
    var result=await scheduler.EnqueueWorkspaceAsync(work,new(definition,new(scope,owner,owner,[]),"fixture-v1",[]));
    if (result.Job is not {State:ScheduledState.AwaitingClarification} job) throw new Exception("Expected an unanswered scheduled question: "+result.Status+" "+result.Reason);
    return (new(Guid.NewGuid(),run,owner,job.Version,scope,proof,true,change),job.Version);
}
var passed=0;
void Check(bool value,string label){if (!value) throw new Exception(label);Console.WriteLine("PASS "+label);passed++;}
var commands=new ClarificationChange[]{new ClarificationChange.Answer(new Dictionary<string,string>{{"approve","yes"}}),
    new ClarificationChange.Assignment(owner,[other]),new ClarificationChange.Supersession("replacement")};
foreach(var change in commands)
{
    var (decision,version)=await Prepare(change);
    var label=change.GetType().Name;
    var denied=await storage.TransactAsync(tx=>decision.Apply(tx,()=>false,_=>true));
    Check(denied.Status==SchedulingStatus.Denied && (await storage.ReadAsync()).Jobs.Single(j=>j.Work.Id==decision.Job).Version==version,
        label+" withdrawn signer cannot alter recorded job version");
    var current=true;
    var available=true;
    Task<SchedulingResult> Apply(bool withdraw,bool withdrawLink=false)
    {
        var request=decision with {Request=Guid.NewGuid()};
        var currentReads=0;var linkReads=0;
        bool Current()=>current && (!withdraw || ++currentReads==1);
        bool Linked(Guid id)=>available && (id!=other || !withdrawLink || ++linkReads==1);
        return ((IClarificationDecisionStore)storage).DecideClarificationAsync(request,Current,Linked,default);
    }
    var interrupted=await Apply(true);
    Check(interrupted.Status==SchedulingStatus.Denied && (await storage.ReadAsync()).Jobs.Single(j=>j.Work.Id==decision.Job).Version==version,
        label+" final actor withdrawal retains the original checkpoint");
    if (change is ClarificationChange.Assignment)
    {
        var unknown=await Apply(false,true);
        Check(unknown.Status==SchedulingStatus.Denied && (await storage.ReadAsync()).Jobs.Single(j=>j.Work.Id==decision.Job).Version==version,
            "delegate identity withdrawn after assignment staging blocks the version change");
    }
    var accepted=await Apply(false);
    Check(accepted.Status is SchedulingStatus.Applied or SchedulingStatus.Deferred &&
        (await storage.ReadAsync()).Jobs.Single(j=>j.Work.Id==decision.Job).Version==version+1,
        label+" current authority applies exactly one new version");
    var retry=await Apply(false);
    Check(retry.Status is SchedulingStatus.Conflict or SchedulingStatus.Denied &&
        (await storage.ReadAsync()).Jobs.Single(j=>j.Work.Id==decision.Job).Version==version+1,
        label+" replay of previous question version creates no second effect");
    var evidence=decision.Evidence(accepted,DateTimeOffset.UtcNow);
    Check(evidence.Job==decision.Job && evidence.Workspace==workspace && evidence.Governance is {Rule:GovernanceRule.ClarificationAuthority} attribution &&
        attribution.Request==decision.Request && attribution.Actor==owner && attribution.ArtifactDigest==proof && attribution.PolicyDigest?.Length==64,
        label+" effect evidence binds actor, run, exact version, request, command digest and rule");
}
if (storage is Memory memory)
{
    var principal=new Principal(owner,other);
    var identity=new ManagementIdentity(new ScopedApiIdentity(principal,
        new(TimeSpan.FromMinutes(5),CryptoRequirement.Classical,CryptoRequirement.Classical),TimeProvider.System),[principal],"fixture-api");
    var builder=WebApplication.CreateEmptyBuilder(new(){Args=[]});
    builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");builder.Services.AddRouting();
    await using var app=builder.Build();
    new ClarificationApi(memory,true).Map(app,_=>CryptoEvidence.VerifiedClassical,identity);
    await app.StartAsync();
    using var client=new HttpClient{BaseAddress=new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())};
    client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer","synthetic");
    foreach(var change in commands)
    {
        var (decision,version)=await Prepare(change);
        var (route,scope,body)=change switch
        {
            ClarificationChange.Answer a=>("answer","question:answer",JsonSerializer.Serialize(new {version,scope=decision.Scope,values=a.Values})),
            ClarificationChange.Assignment a=>("assignment","question:assign",JsonSerializer.Serialize(new {version,scope=decision.Scope,owner=a.Owner,delegates=a.Delegates})),
            ClarificationChange.Supersession s=>("supersede","question:supersede",JsonSerializer.Serialize(new {version,scope=decision.Scope,replacementRevision=s.ReplacementRevision})),
            _=>throw new Exception()
        };
        var path=$"/api/v1/runs/{decision.Job:D}/clarification/{route}";
        using var input=new StringContent(body,Encoding.UTF8,"application/json");
        using var response=await client.PostAsync(path,input);
        var digest=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"clarification/v1/{scope}/{decision.Job:D}\n"+body)));
        Check(response.IsSuccessStatusCode && memory.Decisions.Last() is { } captured && captured.CommandDigest==digest &&
            captured.Actor==owner && captured.Change.GetType()==change.GetType(),scope+" real HTTP parsed and sealed exactly the authenticated operation bytes");
        using var wide = new StringContent(body, Encoding.Unicode, "application/json");
        using var wideResponse = await client.PostAsync(path, wide);
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hasher.AppendData(Encoding.UTF8.GetBytes($"clarification/v1/{scope}/{decision.Job:D}\n"));
        hasher.AppendData(Encoding.Unicode.GetBytes(body));
        Check(memory.Decisions.Last().CommandDigest == Convert.ToHexStringLower(hasher.GetHashAndReset()) &&
            wideResponse.StatusCode != HttpStatusCode.BadRequest, scope + " declared UTF-16 sealed original bytes");
        var admitted=memory.Decisions.Count;
        using var duplicate=new StringContent(body.Replace("{\"version\":","{\"version\":1,\"version\":"),Encoding.UTF8,"application/json");
        using var invalid=await client.PostAsync(path,duplicate);
        Check(invalid.StatusCode==HttpStatusCode.BadRequest && memory.Decisions.Count==admitted,scope+" duplicate command property denied before admission");
    }
    await app.StopAsync();
}
if (runtime!=null)
{
    await using var connection=await runtime.OpenConnectionAsync();
    await using var cmd=new NpgsqlCommand("""
        SELECT governance->>'outcome',count(*) FROM observability.operational_events
        WHERE governance->>'actor'=$1 AND governance->>'artifactDigest'=$2 GROUP BY 1
        """,connection);
    cmd.Parameters.AddWithValue(owner.ToString("D"));cmd.Parameters.AddWithValue(proof);
    await using var rows=await cmd.ExecuteReaderAsync();
    var outcomes=new Dictionary<string,long>();while(await rows.ReadAsync()) outcomes.Add(rows.GetString(0),rows.GetInt64(1));
    var intents=outcomes.GetValueOrDefault(((int)GovernanceOutcome.Unconfirmed).ToString());
    var approved=outcomes.GetValueOrDefault(((int)GovernanceOutcome.Allowed).ToString());
    Check(intents==10 && approved==3 && outcomes.Values.Sum()==20,"independent PostgreSQL connection sees one durable linked outcome per intent and only three successful effects");
}
Console.WriteLine($"Clarification authority checks: {passed} passed, 0 failed, 0 skipped.");

internal sealed class Memory : IAtomicSchedulingStorage,IClarificationDecisionStore
{
    public readonly List<ClarificationDecision> Decisions=[];
    private SchedulingSnapshot snapshot=SchedulingSnapshot.Empty;
    public Task<SchedulingResult> DecideClarificationAsync(ClarificationDecision request,Func<bool> current,Func<Guid,bool> linked,CancellationToken token)
    {
        Decisions.Add(request);
        var staged=SchedulingTransaction.ReadAtCurrentTime(snapshot,TimeProvider.System);
        var result=request.Apply(staged,current,linked);
        if (result.Status is SchedulingStatus.Applied or SchedulingStatus.Deferred && !request.Current(current,linked))
            return Task.FromResult(new SchedulingResult(SchedulingStatus.Denied,SchedulingReason.PolicyDenied));
        snapshot=staged.Snapshot;
        return Task.FromResult(result);
    }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token=default)=>Task.FromResult(snapshot);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> change,CancellationToken token=default)
    {
        var tx=SchedulingTransaction.ReadAtCurrentTime(snapshot,TimeProvider.System);
        var result=change(tx);snapshot=tx.Snapshot;return Task.FromResult(result);
    }
}

internal sealed class Principal(Guid actor,Guid other) : IApiIssuerAdapter,IApiIdentityLinks
{
    readonly DateTimeOffset issued=DateTimeOffset.UtcNow.AddSeconds(-2);
    public string Issuer=>"synthetic";
    public ApiIdentityLink? FindVerified(string issuer,string subject)=>issuer==Issuer && subject=="synthetic" ? new(actor,ApiIdentityKind.User) : null;
    public bool IsVerifiedUser(Guid id)=>id==actor || id==other;
    public VerifiedApiToken? VerifyAccessToken(string token)=>token=="synthetic" ?
        new(Issuer,token,"fixture-api",["question:answer","question:assign","question:supersede"],issued,issued,issued.AddMinutes(3),CryptoEvidence.VerifiedClassical) : null;
}
