using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

if (args is ["--unresolved"]) { await RunCaseChecks.RunAsync(); return; }

var store = new Reader();
var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args=[] });
builder.Services.AddRouting();
builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback,0));
await using var app = builder.Build();
PersonalGovernanceApi.Map(app,store,context => context.Request.Headers.Authorization == "Bearer local-fixture" && store.SignedIn ?
    new ApiActor(store.Actor,ApiIdentityKind.User) : null);
await app.StartAsync();
try
{
    var origin = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy=false }) { BaseAddress=new(origin) };
    var path = $"/api/v1/workspaces/{store.Workspace}/self/governance";
    var query = $"?task={store.TaskId}&run={store.Run}";
    var entered=0;
    var passed=0;
    await Expect(query,HttpStatusCode.Unauthorized);
    http.DefaultRequestHeaders.Authorization = new("Bearer","local-fixture");
    foreach (var bad in new[]{"","?task=x&run=x",query+"&task="+store.TaskId,query+"&actor="+store.Actor,
        query+"&run=",query+"&limit=26",query+"&limit=0",query+"&after="+Guid.Empty})
        await Expect(bad,HttpStatusCode.BadRequest);
    await Expect($"?task={Guid.NewGuid()}&run={store.Run}",HttpStatusCode.NotFound);
    await Expect($"?task={store.TaskId}&run={Guid.NewGuid()}",HttpStatusCode.NotFound);
    await Expect(query,HttpStatusCode.OK);
    var after = Guid.NewGuid();
    await Expect(query+$"&after={after}&limit=1",HttpStatusCode.OK);
    if (store.After!=after || store.Limit!=1) throw new Exception("Bounded cursor lost.");
    store.CurrentGrant=false;
    await Expect(query,HttpStatusCode.NotFound);
    store.CurrentGrant=true;store.WithdrawAfterRead=true;
    await Expect(query,HttpStatusCode.NotFound);
    store.SignedIn=true;store.WithdrawAfterRead=false;store.Unavailable=true;
    await Expect(query,HttpStatusCode.ServiceUnavailable);
    if(entered!=16 || passed!=entered) throw new Exception("Incomplete personal governance request matrix.");
    Console.WriteLine($"Personal governance HTTP: {passed} passed, 0 failed, 0 skipped.");
    async Task Expect(string suffix,HttpStatusCode status)
    {
        entered++;
        using var reply = await http.GetAsync(path+suffix);
        var bytes = await reply.Content.ReadAsByteArrayAsync();
        if (reply.StatusCode!=status || reply.Headers.CacheControl?.NoStore!=true) throw new Exception($"Unexpected status {reply.StatusCode}");
        if (status==HttpStatusCode.OK)
        {
            using var json=JsonDocument.Parse(bytes);
            var page=json.RootElement;
            if (!bytes.SequenceEqual(store.LastSeal) || page.GetProperty("run").GetGuid()!=store.Run ||
                page.GetProperty("rows")[0].GetProperty("request").GetGuid()!=store.Request ||
                page.GetProperty("rows")[0].EnumerateObject().Count()!=4 ||
                page.GetProperty("coverage").GetString()!="operational-window-personal-run-decisions") throw new Exception("Unsealed disclosure.");
        }
        else if(bytes.Length!=0) throw new Exception("Refusal exposed a result.");
        passed++;
        Console.WriteLine($"PASS HTTP {(int)status} {suffix}");
    }
}
finally {await app.StopAsync();}

sealed class Reader : IPersonalGovernanceReader
{
    public Guid Workspace { get; }=Guid.NewGuid();
    public Guid Actor { get; }=Guid.NewGuid();
    public Guid TaskId { get; }=Guid.NewGuid();
    public Guid Run { get; }=Guid.NewGuid();
    public Guid Request { get; }=Guid.NewGuid();
    public Guid After; public int Limit;
    public bool CurrentGrant=true, SignedIn=true, WithdrawAfterRead, Unavailable;
    public byte[] LastSeal=[];
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision,SecurityDecision classification,CancellationToken token)
    {
        if (decision.Actor!=Actor || decision.Workspace!=null || decision.Rule!=GovernanceRule.EngineeringDisclosure ||
            decision.Outcome!=GovernanceOutcome.Denied || classification!=SecurityDecision.AuthorizationDenied)
            throw new Exception("Denial attributed an unverified resource.");
        return Task.CompletedTask;
    }
    public Task<PersonalGovernancePage?> ReadPersonalGovernanceAsync(Guid workspace,Guid actor,Guid task,Guid run,
        Guid after,int limit,CancellationToken token)
    {
        After=after;Limit=limit;
        if(Unavailable) throw new IOException("Fixture unavailable.");
        if(WithdrawAfterRead) SignedIn=false;
        return Task.FromResult<PersonalGovernancePage?>(workspace==Workspace && actor==Actor && task==TaskId && run==Run ?
            new(new(task,run,"assigned-revision"),[new(Request,GovernanceRule.DispatchAuthority,GovernanceOutcome.Unconfirmed,
            DateTimeOffset.UnixEpoch)],DateTimeOffset.UnixEpoch,null):null);
    }
    public Task<bool> DeliverWithCurrentAuthorityAsync(OperationalDisclosure disclosure, ReadOnlyMemory<byte> payload,
        Func<bool> current, Func<Func<bool>, CancellationToken, Task> write, CancellationToken token) =>
        DeliverOperationalResponseAsync(disclosure, payload, current, ct => write(() => current() && CurrentGrant, ct), token);

    public async Task<bool> DeliverOperationalResponseAsync(OperationalDisclosure disclosure,ReadOnlyMemory<byte> payload,
        Func<bool> current,Func<CancellationToken,Task> write,CancellationToken token)
    {
        if(!disclosure.Valid || disclosure.RequiresAdministrator || disclosure.View!="self-governance" ||
            disclosure.Workspace!=Workspace || disclosure.Actor!=Actor || disclosure.Runs.Single()!=new OperationalRunTarget(TaskId,Run,"assigned-revision"))
            throw new Exception("Wrong disclosure authority.");
        if(!CurrentGrant || !current()) return false;
        LastSeal=payload.ToArray();await write(token);return true;
    }
}
