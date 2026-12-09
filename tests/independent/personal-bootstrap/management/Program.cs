using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using System.Text;
using Orchestrix.Cli;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;

const string issuer = "https://issuer.invalid", resource = "bootstrap-resource", acr = "fixture-user-presence";
using var key = RSA.Create(2048);
var owner = Guid.NewGuid();
var folder = Directory.CreateTempSubdirectory("ox-owner-proof-");
try
{
    var revoked = Path.Combine(folder.FullName, "withdrawn.json");
    void Revoke(Guid[] principals) => File.WriteAllText(revoked, JsonSerializer.Serialize(new
        { Version = 1, Issuers = Array.Empty<string>(), Keys = Array.Empty<object>(), Principals = principals }));
    Revoke([]);
    var config = JsonSerializer.SerializeToUtf8Bytes(new {
        Resource = "ordinary", MaximumLifetimeSeconds = 300, Transport = "Classical", Signature = "Classical",
        RevocationFile = revoked,
        Owner = new { Principal = owner, Issuer = issuer, Client = "owner-client", Resource = resource,
            AuthenticationContext = acr, MaximumAgeSeconds = 60 },
        Issuers = new[] { new { Issuer = issuer, Provider = "auth0", Clients = new[] { "owner-client", "ordinary-client" },
            Keys = new[] { new { Id = "fixture", PublicKeyPem = key.ExportSubjectPublicKeyInfoPem() } } } },
        Links = new[] { new { Issuer = issuer, Subject = "owner", PrincipalId = owner, Kind = "User" },
            new { Issuer = issuer, Subject = "admin", PrincipalId = Guid.NewGuid(), Kind = "User" },
            new { Issuer = issuer, Subject = "agent", PrincipalId = Guid.NewGuid(), Kind = "Service" } }
    });
    var identity = ManagementIdentity.Load(new MemoryStream(config));
    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    string Token(string subject = "owner", string client = "owner-client", string audience = resource,
        string context = acr, long? authenticationTime = null, string scope = "installation:bootstrap")
    {
        var header = Encode(JsonSerializer.SerializeToUtf8Bytes(new { typ = "at+jwt", alg = "RS256", kid = "fixture" }));
        var payload = Encode(JsonSerializer.SerializeToUtf8Bytes(new { iss = issuer, sub = subject, client_id = client,
            aud = audience, scope, acr = context, auth_time = authenticationTime, iat = now, nbf = now, exp = now + 90 }));
        var data = System.Text.Encoding.ASCII.GetBytes(header + "." + payload);
        return "Bearer " + header + "." + payload + "." + Encode(key.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }
    static string Encode(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+','-').Replace('/','_');
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel();
    await using var app = builder.Build();
    var store = new Store();
    PersonalWorkspaceApi.Map(app, store, identity, _ => CryptoEvidence.VerifiedClassical);
    var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToArray();
    async Task<(int Code,JsonElement? Data)> Request(string method, string token, string? json = null, string? path = null)
    {
        var endpoint = routes.Single(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Contains(method));
        if (path != null) Check("CLI resolves canonical route", endpoint.RoutePattern.RawText == path);
        var ctx = new DefaultHttpContext { RequestServices = app.Services };
        ctx.Request.Method = method;
        ctx.Request.Headers.Authorization = token;
        if (json != null)
        {
            var payload = Encoding.UTF8.GetBytes(json);
            ctx.Request.Body = new MemoryStream(payload); ctx.Request.ContentLength = payload.Length;
            ctx.Request.ContentType = "application/json";
        }
        using var output = new MemoryStream();
        ctx.Response.Body = output;
        await endpoint.RequestDelegate!(ctx);
        if (ctx.Response.Headers.CacheControl != "no-store") throw new Exception("Bootstrap response cache policy missing.");
        if (output.Length == 0) return (ctx.Response.StatusCode, null);
        using var parsed = JsonDocument.Parse(output.ToArray()); return (ctx.Response.StatusCode, parsed.RootElement.Clone());
    }
    var good = Token(authenticationTime: now);
    foreach (var invalid in new [] { "", Token(), Token(authenticationTime: now-65), Token("admin", authenticationTime: now),
        Token("agent", authenticationTime: now), Token(audience: "ordinary", authenticationTime: now),
        Token(client: "ordinary-client", authenticationTime: now), Token(context: "ordinary", authenticationTime: now),
        Token(scope: "governance:exception", authenticationTime: now) })
        Check("unauthorized owner evidence conceals status", (await Request("GET",invalid)).Code == 404);
    JsonElement initial = (await Request("GET",good)).Data!.Value;
    Check("unclaimed state belongs to exact owner", initial.GetProperty("state").GetString() == "unclaimed" &&
        initial.GetProperty("revision").GetInt32() == 0 && initial.GetProperty("owner").GetGuid() == owner && initial.EnumerateObject().Count() == 3);
    var operation = Guid.NewGuid();
    string Command(Guid operationId, Guid? expectedOwner = null, string name = "Private workspace", int version = 0)
        => JsonSerializer.Serialize(new { operation=operationId, expectedRevision=version, expectedOwner=expectedOwner??owner, displayName=name });
    Check("owner mismatch refused before claim", (await Request("POST",good,Command(operation,Guid.NewGuid()))).Code == 404 && store.Prior == null);
    foreach (var bad in new[] { "{}", Command(Guid.Empty), Command(operation,name:" outside"), Command(operation,name:"a\nb"), Command(operation)[..^1] + ",\"extra\":1}" })
        Check("malformed operation has no effect", (await Request("POST",good,bad)).Code == 400 && store.Prior == null);
    Check("stale CAS refuses first claim", (await Request("POST",good,Command(operation,version:1))).Code == 409 && store.Prior == null);
    store.Existing = true;
    Check("declarative installation hidden by default", (await Request("GET",good)).Data!.Value.GetProperty("state").GetString()=="existing");
    Check("existing tenant not adopted", (await Request("POST",good,Command(operation))).Code==409 && store.Prior==null);
    store.Existing = false;
    var other = Guid.NewGuid();
    var pair = await Task.WhenAll(new[]{operation,other}.Select(id=>Task.Run(()=>Request("POST",good,Command(id)))));
    Check("competing claims elect exactly one owner workspace", pair.Count(x=>x.Code==200)==1 && pair.Count(x=>x.Code==409)==1 && store.Prior!=null);
    var first = pair.Single(x=>x.Code==200).Data!.Value;
    var claimed = store.Prior!;
    var replay = (await Request("POST",good,Command(claimed.Operation))).Data!.Value;
    Check("same request has exact stable workspace and receipt", first.GetRawText()==replay.GetRawText());
    Check("same operation cannot change name", (await Request("POST",good,Command(claimed.Operation,name:"other"))).Code==409);
    Check("owner status bound to original receipt", (await Request("GET",good)).Data!.Value.GetProperty("readinessReceipt").GetGuid()==claimed.Receipt);
    using var http = new HttpClient(new RouteHandler(async request =>
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync();
        var result = await Request(request.Method.Method,request.Headers.Authorization!.ToString(),body,request.RequestUri!.AbsolutePath);
        return new HttpResponseMessage((System.Net.HttpStatusCode)result.Code) { Content = new StringContent(result.Data?.GetRawText()??"") };
    }));
    var writer = new StringWriter();
    var cli = new EngineerClient(http,new Uri("https://fixture.invalid/"),writer);
    cli.SignIn(good["Bearer ".Length..]);
    Check("workspace-less CLI reads current Worker status",await cli.ExecuteAsync(["bootstrap","status"],true,true)==0 && writer.ToString().Contains(claimed.Receipt.ToString()));
    Check("workspace-less CLI replays the same signed claim",await cli.ExecuteAsync(["bootstrap","personal-workspace",claimed.Operation.ToString(),owner.ToString(),claimed.DisplayName],true,true)==0);
    store.Active=false;
    var hidden=(await Request("GET",good)).Data!.Value;
    Check("withdrawn membership conceals receipt", hidden.GetProperty("state").GetString()=="existing" && hidden.EnumerateObject().Count()==3);
    Check("withdrawn membership cannot reuse receipt", (await Request("POST",good,Command(claimed.Operation))).Code==409);
    Revoke([owner]);
    Check("issuer withdrawal conceals installation", (await Request("GET",good)).Code==404);
}
finally { folder.Delete(true); }

static void Check(string description,bool value)
{
    if (!value) throw new Exception(description);
    Console.WriteLine("PASS "+description);
}

sealed class RouteHandler(Func<HttpRequestMessage,Task<HttpResponseMessage>> route) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => route(request);
}

sealed class Store : IPersonalWorkspaceStore
{
    private readonly object gate = new();
    public PersonalWorkspaceClaim? Prior {get;private set;}
    public bool Existing {get;set;}
    public bool Active {get;set;}=true;
    private WorkspaceMembership? Member => Prior is { } claim ? new(claim.Workspace,claim.Owner,1,WorkspaceRole.Administrator,
        Active ? MembershipStatus.Active : MembershipStatus.Disabled) : null;
    public Task<PersonalWorkspaceStatus?> ReadPersonalWorkspaceAsync(Guid actor, Func<bool> current, CancellationToken ct)
    {
        lock(gate) return Task.FromResult(current()?PersonalWorkspaceAuthority.Describe(Prior,Existing,actor,Member):null);
    }
    public Task<PersonalWorkspaceDecision> ClaimPersonalWorkspaceAsync(Guid actor, PersonalWorkspaceCommand command, Func<bool> current, CancellationToken ct)
    {
        lock(gate)
        {
            var decision = current() ? PersonalWorkspaceAuthority.Admit(Prior,Existing,actor,Member,command) : new(SchedulingStatus.Denied);
            if (decision.Status==SchedulingStatus.Applied) Prior=decision.Claim;
            return Task.FromResult(decision);
        }
    }
}
