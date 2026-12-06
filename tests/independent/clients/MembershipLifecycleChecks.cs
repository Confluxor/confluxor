using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;

var workspace = Guid.NewGuid();
var foreign = Guid.NewGuid();
var admin = Guid.NewGuid();
var foreignAdmin = Guid.NewGuid();
var engineer = Guid.NewGuid();
var time = new DateTimeOffset(2026, 1, 3, 12, 0, 0, TimeSpan.Zero);
var store = new MembershipStore(time);
await store.TransactAsync(tx => tx.BootstrapWorkspace(workspace, admin));
await store.TransactAsync(tx => tx.BootstrapWorkspace(foreign, foreignAdmin));
var issuer = new Accounts([admin, foreignAdmin, engineer], time);
var identity = new ManagementIdentity(new ScopedApiIdentity(issuer,
    new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), new FixedClock(time)),
    [issuer], "fixture-api");
var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(config => config.Listen(IPAddress.Loopback, 0));
await using var app = builder.Build();
typeof(ManagementHost).Assembly.GetType("Orchestrix.Worker.Management.WorkspaceApi")!
    .GetMethod("Map", BindingFlags.Static | BindingFlags.NonPublic)!
    .Invoke(null,[app,store,identity,(Func<HttpContext,CryptoEvidence>)(_=>CryptoEvidence.VerifiedClassical)]);
await app.StartAsync();
using var http = new HttpClient { BaseAddress = new(app.Services.GetRequiredService<IServer>()
    .Features.Get<IServerAddressesFeature>()!.Addresses.Single()), Timeout = TimeSpan.FromSeconds(5) };
var count = 0;
async Task<JsonElement?> Request(Guid actor, Guid team, HttpMethod method, string route, int expected)
{
    using var request = new HttpRequestMessage(method, $"/api/v1/workspaces/{team:D}/" + route);
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", issuer.Token(actor));
    using var response = await http.SendAsync(request);
    if ((int)response.StatusCode != expected) throw new Exception($"Membership request {count + 1} expected {expected}, observed {(int)response.StatusCode}.");
    count++;
    if (expected != 200) return null;
    using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
    return json.RootElement.Clone();
}
var member = $"members/{engineer:D}/";
var after = await Request(admin,workspace,HttpMethod.Get,"membership-history",200);
if (after!.Value.GetArrayLength() != 1) throw new Exception("Missing initial bootstrap evidence.");
await Request(foreignAdmin,workspace,HttpMethod.Get,"membership-history",404);
await Request(foreignAdmin,workspace,HttpMethod.Put,member+"invitation?revision=0",404);
await Request(engineer,workspace,HttpMethod.Get,"membership",404);
await Request(admin,workspace,HttpMethod.Put,member+"invitation?revision=0",204);
var pending = (await Request(engineer,workspace,HttpMethod.Get,"membership",200))!.Value;
if (pending.GetProperty("revision").GetInt64()!=1 || pending.GetProperty("status").GetInt32()!=(int)MembershipStatus.Invited)
    throw new Exception("Unexpected invitation receipt.");
await Request(engineer,foreign,HttpMethod.Post,"invitations/accept?revision=1",404);
await Request(engineer,workspace,HttpMethod.Post,"invitations/accept?revision=1",204);
await Request(engineer,workspace,HttpMethod.Get,"membership-history",404); // The token has admin scope; membership does not.
await Request(engineer,workspace,HttpMethod.Put,member+"role?revision=2&role=Administrator",404);
await Request(admin,workspace,HttpMethod.Put,member+"role?revision=1&role=Administrator",409);
await Request(admin,workspace,HttpMethod.Put,member+"role?revision=2&role=Administrator",204);
var promoted = (await Request(engineer,workspace,HttpMethod.Get,"membership-history",200))!.Value;
if (promoted.GetArrayLength()!=4 || promoted.EnumerateArray().Any(e=>e.GetProperty("membership").GetProperty("workspace").GetGuid()!=workspace))
    throw new Exception("Membership audit crossed the tenant boundary.");
await Request(engineer,foreign,HttpMethod.Get,"membership-history",404);
await Request(engineer,foreign,HttpMethod.Put,$"members/{foreignAdmin:D}/disabled?revision=1",404);
await Request(admin,workspace,HttpMethod.Put,member+"disabled?revision=3",204);
await Request(engineer,workspace,HttpMethod.Get,"membership",404);
await Request(engineer,workspace,HttpMethod.Get,"membership-history",404);
await Request(engineer,workspace,HttpMethod.Put,member+"role?revision=4&role=Administrator",404);
var history=(await Request(admin,workspace,HttpMethod.Get,"membership-history",200))!.Value.EnumerateArray()
    .Where(e=>e.GetProperty("membership").GetProperty("principal").GetGuid()==engineer).ToArray();
if (!history.Select(e=>e.GetProperty("membership").GetProperty("revision").GetInt64()).SequenceEqual([1L,2,3,4]) ||
    !history.Select(e=>e.GetProperty("actor").GetGuid()).SequenceEqual([admin,engineer,admin,admin]))
    throw new Exception("Membership revision or actor audit evidence was lost.");
if ((await Request(foreignAdmin,foreign,HttpMethod.Get,"membership-history",200))!.Value.GetArrayLength()!=1)
    throw new Exception("Administrative requests changed the foreign workspace.");
await app.StopAsync();
Console.WriteLine($"PASS {count} direct workspace membership requests with two independent tenants and continuously valid tokens.");

sealed class FixedClock(DateTimeOffset now):TimeProvider
{
    public override DateTimeOffset GetUtcNow()=>now;
}

sealed class Accounts(IEnumerable<Guid> ids,DateTimeOffset now):IApiIdentityLinks,IApiIssuerAdapter
{
    private readonly Dictionary<Guid,string> tokens=ids.ToDictionary(id=>id,_=>Guid.NewGuid().ToString("N"));
    public string Token(Guid actor)=>tokens[actor];
    public string Issuer=>"fixture-issuer";
    public bool IsVerifiedUser(Guid id)=>tokens.ContainsKey(id);
    public ApiIdentityLink? FindVerified(string issuer,string subject)=>issuer==Issuer&&Guid.TryParse(subject,out var id)&&tokens.ContainsKey(id)
        ?new(id,ApiIdentityKind.User):null;
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var actor=tokens.SingleOrDefault(t=>t.Value==bearer).Key;
        return actor==Guid.Empty ? null : new(Issuer,actor.ToString("D"),"fixture-api",
            ["workspace:read","workspace:admin","workspace:join"],now,now,now.AddMinutes(3),CryptoEvidence.VerifiedClassical);
    }
}

// Exercise the same storage-independent fallback used by compatible adapters without scoped reads.
sealed class MembershipStore(DateTimeOffset now):IAtomicSchedulingStorage
{
    private SchedulingSnapshot snapshot=SchedulingSnapshot.Empty;
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token=default) => Task.FromResult(snapshot);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> action,CancellationToken token=default)
    {
        lock(this)
        {
            var tx=new SchedulingTransaction(snapshot,now);
            var result=action(tx);
            snapshot=tx.Snapshot;
            return Task.FromResult(result);
        }
    }
}
