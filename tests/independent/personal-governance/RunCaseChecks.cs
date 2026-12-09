using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;

internal static class RunCaseChecks
{
    public static async Task RunAsync()
    {
        var store=new Cases();
        var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions {Args=[]});
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options=>options.Listen(IPAddress.Loopback,0));
        await using var app=builder.Build();
        PersonalGovernanceApi.Map(app,store,ctx=>store.SignedIn && ctx.Request.Headers.Authorization=="Bearer verified"?
            new(store.Actor,ApiIdentityKind.User):null);
        await app.StartAsync();
        try
        {
            var origin=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var http=new HttpClient(new SocketsHttpHandler{UseProxy=false}){BaseAddress=new(origin)};
            var route=$"/api/v1/workspaces/{store.Workspace}/self/unresolved";
            var q=$"?task={store.Target.Task}&run={store.Target.Run}";
            var entered=0;
            var passed=0;
            await Expect(q,401);
            http.DefaultRequestHeaders.Authorization=new("Bearer","verified");
            await Expect(q+"&after="+Guid.NewGuid(),400);
            await Expect(q+"&limit=1",400);
            await Expect(q+"&actor="+store.Actor,400);
            await Expect(q+"&run="+store.Target.Run,400);
            await Expect($"?run={Guid.NewGuid()}&task={store.Target.Task}",404);
            await Expect($"?run={store.Target.Run}&task={Guid.NewGuid()}",404);
            await Expect(q,200);
            store.WithdrawIdentity=true;await Expect(q,404);
            store.SignedIn=true;store.WithdrawIdentity=false;
            store.ResolveBeforeDelivery=true;await Expect(q,404);
            store.ResolveBeforeDelivery=false;await Expect(q,200);
            store.CurrentMember=false;await Expect(q,404);
            store.CurrentMember=true;store.Saturated=true;await Expect(q,429);
            store.Saturated=false;store.Unavailable=true;await Expect(q,503);
            if(entered!=14 || passed!=entered)throw new Exception("Incomplete HTTP acceptance.");
            Console.WriteLine($"Personal unresolved HTTP: {passed} passed, 0 failed, 0 skipped.");
            async Task Expect(string query,int code)
            {
                entered++;
                using var response=await http.GetAsync(route+query);
                var body=await response.Content.ReadAsByteArrayAsync();
                if((int)response.StatusCode!=code || response.Headers.CacheControl?.NoStore!=true)
                    throw new Exception($"HTTP {code} expected, received {(int)response.StatusCode}.");
                if(code==200)
                {
                    using var document=JsonDocument.Parse(body);
                    var page=document.RootElement;
                    var rows=page.GetProperty("rows");
                    if(!body.AsSpan().SequenceEqual(store.Sealed) || page.GetProperty("workspace").GetGuid()!=store.Workspace ||
                        page.GetProperty("run").GetGuid()!=store.Target.Run || page.GetProperty("task").GetGuid()!=store.Target.Task ||
                        page.GetProperty("nextAfter").ValueKind!=JsonValueKind.Null || !page.GetProperty("watermark").TryGetDateTimeOffset(out _) ||
                        page.GetProperty("coverage").GetString()!="current-personal-run-dispatches" ||
                        page.GetProperty("suppression").GetString()!="unattributed-and-other-recipients-excluded" ||
                        rows.GetArrayLength()!=store.Rows.Count || rows.EnumerateArray().Any(row=>row.EnumerateObject().Count()!=5 ||
                            row.GetProperty("job").GetGuid()!=store.Target.Run || row.GetProperty("reason").GetString()!="UncertainDispatch"))
                        throw new Exception("Unsealed or unscoped case reply.");
                }
                else if(body.Length!=0)throw new Exception("Refusal disclosed a body.");
                passed++;
            }
        }
        finally{await app.StopAsync();}
    }

    private sealed class Cases : IPersonalRunCaseReader
    {
        public Guid Actor{get;}=Guid.NewGuid();
        public Guid Workspace{get;}=Guid.NewGuid();
        public OperationalRunTarget Target{get;}=new(Guid.NewGuid(),Guid.NewGuid(),"immutable-revision");
        public List<PersonalRunCase> Rows{get;}=[];
        public Cases()=>Rows.Add(new(Target.Run,Guid.NewGuid(),17,SchedulingReason.UncertainDispatch,DateTimeOffset.UnixEpoch));
        public bool SignedIn=true,CurrentMember=true,WithdrawIdentity,ResolveBeforeDelivery,Saturated,Unavailable;
        public byte[] Sealed=[];
        public Task<PersonalRunCases?> ReadPersonalRunCasesAsync(Guid workspace,Guid actor,Guid task,Guid run,CancellationToken token)
        {
            if(Saturated)throw new OperationalQueryCapacityException();
            if(Unavailable)throw new IOException("Synthetic unavailable store.");
            if(WithdrawIdentity)SignedIn=false;
            return Task.FromResult<PersonalRunCases?>(actor==Actor && workspace==Workspace && task==Target.Task && run==Target.Run && CurrentMember?
                new(Target,Rows.ToArray(),DateTimeOffset.UnixEpoch):null);
        }
        public Task<PersonalGovernancePage?> ReadPersonalGovernanceAsync(Guid workspace,Guid actor,Guid task,Guid run,Guid after,int limit,
            CancellationToken token)=>throw new InvalidOperationException("Wrong reader.");
        public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision,SecurityDecision classification,CancellationToken token)
        {
            if(decision.Actor!=Actor || decision.Rule!=GovernanceRule.EngineeringDisclosure || decision.Workspace!=null ||
                decision.Outcome!=GovernanceOutcome.Denied || classification!=SecurityDecision.AuthorizationDenied)
                throw new Exception("Unverified resource attributed to denial.");
            return Task.CompletedTask;
        }
        public Task<bool> DeliverWithCurrentAuthorityAsync(OperationalDisclosure disclosure, ReadOnlyMemory<byte> payload,
            Func<bool> current, Func<Func<bool>, CancellationToken, Task> write, CancellationToken token) =>
            DeliverOperationalResponseAsync(disclosure, payload, current, ct => write(() => current() && CurrentMember && Rows.SequenceEqual(disclosure.ExpectedRunCases!), ct), token);

        public async Task<bool> DeliverOperationalResponseAsync(OperationalDisclosure disclosure,ReadOnlyMemory<byte> payload,Func<bool> current,
            Func<CancellationToken,Task> write,CancellationToken token)
        {
            if(!disclosure.Valid || disclosure.View!="self-unresolved" || disclosure.RequiresAdministrator || disclosure.Actor!=Actor ||
                disclosure.Workspace!=Workspace || disclosure.Runs.Single()!=Target || disclosure.ExpectedRunCases is null)
                throw new Exception("Wrong case grant.");
            if(ResolveBeforeDelivery)Rows.Clear();
            if(!current() || !CurrentMember || !Rows.SequenceEqual(disclosure.ExpectedRunCases))return false;
            Sealed=payload.ToArray();await write(token);return true;
        }
    }
}
