using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using System.Text;
using Orchestrix.Cli;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;

if (args is ["--probe-activation-lease", var gate])
{
    try { using var lease=InstallationGrantActivation.Hold(gate,writer:true); Environment.ExitCode=0; }
    catch(IOException) { Environment.ExitCode=27; }
    return;
}

if (args is ["--native-handoff"])
{
    await BoundedHandoffChecks.Run();
    return;
}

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
    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(revoked,UnixFileMode.UserRead|UnixFileMode.UserWrite);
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
    var approved = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(revoked)));
    store.RejectAdvance = true;
    try { await OwnerRevocationActivation.Activate(identity,"uninitialized",approved,store,default); throw new Exception("Missing database fence acknowledgment."); }
    catch(InvalidDataException) { Check("filesystem-only activation cannot report success",store.Receipt==null); }
    store.RejectAdvance = false;
    var fence = await OwnerRevocationActivation.Activate(identity,"uninitialized",approved,store,default);
    Check("identical retry reconciles first owner fence",fence!=Guid.Empty && store.Receipt==fence);
    async Task<int> ProbeGate()
    {
        var process = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute=false };
        if (Path.GetFileNameWithoutExtension(process.FileName)=="dotnet")
            process.ArgumentList.Add(typeof(BoundedHandoffChecks).Assembly.Location);
        process.ArgumentList.Add("--probe-activation-lease");
        process.ArgumentList.Add(revoked+".bootstrap-owner-v1");
        using var child = Process.Start(process) ?? throw new InvalidOperationException("Missing test child.");
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        return child.ExitCode;
    }
    using(var hold=OwnerRevocationActivation.HoldCurrent(identity))
    {
        try { await OwnerRevocationActivation.Activate(identity,fence.ToString("D"),approved,store,default); throw new Exception("Withdrawal crossed an active handoff."); }
        catch(IOException){Check("active owner claim lease serializes activation",true);}
        Check("separate process cannot acquire withdrawal while claim holds authority", await ProbeGate()==27);
    }
    Check("separate process obtains withdrawal authority after release",await ProbeGate()==0);
    PersonalWorkspaceApi.Map(app, store, identity, _ => CryptoEvidence.VerifiedClassical);
    var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToArray();
    async Task<(int Code,JsonElement? Data)> Request(string method, string token, string? json = null, string? path = null)
    {
        var endpoint = routes.Single(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Contains(method));
        if (path != null) Check($"CLI resolves canonical {method} route", endpoint.RoutePattern.RawText == path);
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
    var invalidOwnerEvidence = new[]
    {
        ("missing token", ""), ("missing authentication time", Token()),
        ("stale authentication time", Token(authenticationTime: now-65)),
        ("other human principal", Token("admin", authenticationTime: now)),
        ("service principal", Token("agent", authenticationTime: now)),
        ("ordinary audience", Token(audience: "ordinary", authenticationTime: now)),
        ("ordinary client", Token(client: "ordinary-client", authenticationTime: now)),
        ("ordinary authentication context", Token(context: "ordinary", authenticationTime: now)),
        ("unrelated elevated scope", Token(scope: "governance:exception", authenticationTime: now))
    };
    foreach (var (reason, invalid) in invalidOwnerEvidence)
        Check($"owner status concealed for {reason}", (await Request("GET",invalid)).Code == 404);
    Check("initial refusals are journaled before response",store.Denials==9);
    JsonElement initial = (await Request("GET",good)).Data!.Value;
    Check("unclaimed state belongs to exact owner", initial.GetProperty("state").GetString() == "unclaimed" &&
        initial.GetProperty("revision").GetInt32() == 0 && initial.GetProperty("owner").GetGuid() == owner && initial.EnumerateObject().Count() == 3);
    Check("bootstrap status delivery seals exact returned bytes",store.LastSeal==Hash(initial.GetRawText()) && store.LastProjection is WorkspaceProjection.BootstrapStatus);
    store.Withdraw=true;
    Check("final owner withdrawal conceals prepared status",(await Request("GET",good)).Code==404);
    store.Withdraw=false;
    store.StaleDatabase=true;
    Check("obsolete host receipt cannot disclose scope",(await Request("GET",good)).Code==404);
    store.StaleDatabase=false;
    var operation = Guid.NewGuid();
    string Command(Guid operationId, Guid? expectedOwner = null, string name = "Private workspace", int version = 0)
        => JsonSerializer.Serialize(new { operation=operationId, expectedRevision=version, expectedOwner=expectedOwner??owner, displayName=name });
    Check("owner mismatch refused before claim", (await Request("POST",good,Command(operation,Guid.NewGuid()))).Code == 404 && store.Prior == null);
    var malformedCommands = new[]
    {
        ("missing fields", "{}"), ("empty operation ID", Command(Guid.Empty)),
        ("leading whitespace in name", Command(operation,name:" outside")),
        ("control character in name", Command(operation,name:"a\nb")),
        ("unknown field", Command(operation)[..^1] + ",\"extra\":1}")
    };
    foreach (var (reason, bad) in malformedCommands)
        Check($"invalid command has no effect for {reason}", (await Request("POST",good,bad)).Code == 400 && store.Prior == null);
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
    Check("claim delivery seals exact returned bytes",store.LastSeal==Hash(replay.GetRawText()) && store.LastProjection is WorkspaceProjection.BootstrapClaim);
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
    var directoryStore = new DirectoryStore(owner, claimed.Workspace, args is ["--member-projections"]);
    WorkspaceApi.Map(app,directoryStore,identity,_=>CryptoEvidence.VerifiedClassical);
    if (args is ["--member-projections"]) WorkspaceClientApi.Map(app,directoryStore,identity,_=>CryptoEvidence.VerifiedClassical);
    var directoryRoutes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source=>source.Endpoints).OfType<RouteEndpoint>();
    var ordinary = Token(client:"ordinary-client",audience:"ordinary",scope:"workspace:read");
    async Task<(int Code,JsonElement? Doc)> Directory(string template, string token, Guid? workspace=null)
    {
        var ep = directoryRoutes.Single(e=>e.RoutePattern.RawText==template);
        var ctx = new DefaultHttpContext{RequestServices=app.Services};
        if (workspace!=null) ctx.Request.RouteValues["workspace"]=workspace.ToString();
        ctx.Request.Headers.Authorization=token;
        using var stream=new MemoryStream(); ctx.Response.Body=stream;
        await ep.RequestDelegate!(ctx);
        if (stream.Length==0) return(ctx.Response.StatusCode,null);
        using var document=JsonDocument.Parse(stream.ToArray());
        return(ctx.Response.StatusCode,document.RootElement.Clone());
    }
    const string directoryRoute="/api/v1/session/workspaces", settingsRoute="/api/v1/workspaces/{workspace:guid}/settings";
    var directory = (await Directory(directoryRoute,ordinary)).Doc!.Value;
    Check("directory exposes active personal default and display name",directory.GetProperty("defaultPersonalWorkspace").GetGuid()==claimed.Workspace &&
        directory.GetProperty("entries")[0].GetProperty("displayName").GetString()=="Personal workspace");
    Check("directory delivery seals exact returned bytes",directoryStore.LastSeal==Hash(directory.GetRawText()) && directoryStore.LastProjection is WorkspaceProjection.Directory);
    var settings=(await Directory(settingsRoute,ordinary,claimed.Workspace)).Doc!.Value;
    Check("settings delivery seals exact returned bytes",directoryStore.LastSeal==Hash(settings.GetRawText()) && directoryStore.LastProjection is WorkspaceProjection.Settings);
    directoryStore.Withdraw=true;
    Check("authority withdrawn at settings handoff suppresses all bytes",(await Directory(settingsRoute,ordinary,claimed.Workspace)) is {Code:404, Doc:null});
    directoryStore.Withdraw=false;
    Check("settings reports actual display name, ownership and version",settings.GetProperty("displayName").GetString()=="Personal workspace" &&
        settings.GetProperty("revision").GetInt32()==1 && settings.GetProperty("ownership").GetString()=="bootstrap");
    Check("wrong resource token cannot disclose directory", (await Directory(directoryRoute,good)).Code==401);
    Check("no settings disclosure for other workspace", (await Directory(settingsRoute,ordinary,Guid.NewGuid())).Code==404);
    if (args is ["--member-history"])
    {
        const string historyRoute = "/api/v1/workspaces/{workspace:guid}/membership-history";
        var admin = Token(client:"ordinary-client",audience:"ordinary",scope:"workspace:admin");
        var history = (await Directory(historyRoute,admin,claimed.Workspace)).Doc!.Value;
        Check("administrative membership history seals every event and recipient", directoryStore.LastProjection is WorkspaceProjection.History h &&
            h.Workspace==claimed.Workspace && h.EventCount==history.GetArrayLength() && h.EventCount==1 &&
            history[0].GetProperty("membership").GetProperty("principal").GetGuid()==owner && directoryStore.LastSeal==Hash(history.GetRawText()));
        directoryStore.Withdraw=true;
        Check("withdrawn administrator cannot receive prepared membership history", (await Directory(historyRoute,admin,claimed.Workspace)) is { Code:404, Doc:null });
        directoryStore.Withdraw=false;
        directoryStore.Conflict=true;
        Check("changed membership history is withheld for refresh", (await Directory(historyRoute,admin,claimed.Workspace)) is {Code:409,Doc:null});
        directoryStore.Conflict=false;
        Check("ordinary read scope cannot obtain membership history",(await Directory(historyRoute,ordinary,claimed.Workspace)).Code==401);
        Check("foreign membership history remains concealed",(await Directory(historyRoute,admin,Guid.NewGuid())) is {Code:404,Doc:null});
    }
    if (args is ["--member-projections"])
    {
        var admin = Token(client:"ordinary-client",audience:"ordinary",scope:"workspace:admin");
        const string membershipRoute = "/api/v1/workspaces/{workspace:guid}/membership";
        const string membersRoute = "/api/v1/workspaces/{workspace:guid}/members";
        var self = (await Directory(membershipRoute,ordinary,claimed.Workspace)).Doc!.Value;
        Check("current membership seals bytes to the signed recipient", directoryStore.LastProjection is WorkspaceProjection.Membership m &&
            m.View.Principal == owner && self.GetProperty("principal").GetGuid()==owner && directoryStore.LastSeal==Hash(self.GetRawText()));
        var members=(await Directory(membersRoute,admin,claimed.Workspace)).Doc!.Value;
        Check("administrative member page seals rows cursor and limit", directoryStore.LastProjection is WorkspaceProjection.Members p &&
            p.Workspace==claimed.Workspace && p.After==Guid.Empty && p.Limit==50 && p.Rows.Length==1 &&
            members[0].GetProperty("principal").GetGuid()==owner && directoryStore.LastSeal==Hash(members.GetRawText()));
        Check("member directory requires separate administrative scope", (await Directory(membersRoute,ordinary,claimed.Workspace)).Code==401);
        directoryStore.Withdraw=true;
        Check("withdrawal before member directory handoff withholds every row",(await Directory(membersRoute,admin,claimed.Workspace)) is { Code:404, Doc:null });
        Check("withdrawal before current membership handoff withholds revision",(await Directory(membershipRoute,ordinary,claimed.Workspace)) is {Code:404, Doc:null});
        directoryStore.Withdraw=false;
        Check("foreign workspace has no administrative page",(await Directory(membersRoute,admin,Guid.NewGuid())) is {Code:404, Doc:null});
    }
    directoryStore.Status=SchedulingStatus.Conflict;
    Check("directory withdrawal during lookup refuses stale page",(await Directory(directoryRoute,ordinary)).Code==409);
    directoryStore.Status=SchedulingStatus.Denied;
    Check("denied directory conceals default pointer and content",(await Directory(directoryRoute,ordinary)).Code==401);
    Check("denied settings conceal private name",(await Directory(settingsRoute,ordinary,claimed.Workspace)).Code==404);
    Revoke([owner]);
    var withdrawn=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(revoked)));
    store.LoseAfterCommit=true;
    try {await OwnerRevocationActivation.Activate(identity,fence.ToString("D"),withdrawn,store,default);throw new Exception("Lost commit acknowledged.");}
    catch(IOException){Check("uncertain database commit is not acknowledged",store.Receipt!=fence);}
    store.LoseAfterCommit=false;
    var withdrawalReceipt=await OwnerRevocationActivation.Activate(identity,fence.ToString("D"),withdrawn,store,default);
    Check("acknowledged withdrawal has a distinct matching DB receipt",withdrawalReceipt!=fence && store.Receipt==withdrawalReceipt);
    Check("issuer withdrawal conceals installation", (await Request("GET",good)).Code==404);
    using (var removed=OwnerRevocationActivation.HoldCurrent(identity))
    {
        Revoke([]);
        Check("staging cannot substitute a different revocation decision for the pinned bytes",
            identity.ReauthenticatedOwner(good,CryptoEvidence.VerifiedClassical,"installation:bootstrap",removed.Allows)==null && !removed.Current());
        Revoke([owner]);
    }
}
finally { folder.Delete(true); }

static string Hash(string raw) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

static void Check(string description,bool value)
{
    if (!value) throw new Exception(description);
    Console.WriteLine("PASS "+description);
}

sealed class RouteHandler(Func<HttpRequestMessage,Task<HttpResponseMessage>> route) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => route(request);
}

sealed class Store : ReceiptSink,IPersonalWorkspaceStore,IGovernanceDecisionJournal,IOwnerBootstrapFenceStore
{
    public Guid? Receipt {get;private set;}
    public bool RejectAdvance, LoseAfterCommit, StaleDatabase;
    public Task<Guid?> CurrentOwnerFenceAsync(Guid owner,CancellationToken ct)=>Task.FromResult(Receipt);
    public Task<bool> AdvanceOwnerFenceAsync(OwnerBootstrapFence fence,CancellationToken ct)
    {
        if(RejectAdvance || Receipt!=fence.Previous && Receipt!=fence.Receipt) return Task.FromResult(false);
        Receipt=fence.Receipt;
        if(LoseAfterCommit) throw new IOException("Simulated lost acknowledgment after database commit.");
        return Task.FromResult(true);
    }
    public int Denials {get;private set;}
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision,SecurityDecision classification,CancellationToken ct)
    {
        if (decision.Outcome!=GovernanceOutcome.Denied || decision.Request==Guid.Empty) throw new Exception("Invalid refusal evidence.");
        Denials++;
        return Task.CompletedTask;
    }
    private readonly object gate = new();
    public PersonalWorkspaceClaim? Prior {get;private set;}
    public bool Existing {get;set;}
    public bool Active {get;set;}=true;
    private WorkspaceMembership? Member => Prior is { } claim ? new(claim.Workspace,claim.Owner,1,WorkspaceRole.Administrator,
        Active ? MembershipStatus.Active : MembershipStatus.Disabled) : null;
    public Task<PersonalWorkspaceStatus?> ReadPersonalWorkspaceAsync(Guid actor, Guid receipt, Func<bool> current, CancellationToken ct)
    {
        lock(gate) return Task.FromResult(current() && !StaleDatabase && receipt==Receipt ? PersonalWorkspaceAuthority.Describe(Prior,Existing,actor,Member):null);
    }
    public Task<PersonalWorkspaceDecision> ClaimPersonalWorkspaceAsync(Guid actor, Guid receipt, PersonalWorkspaceCommand command, Func<bool> current, CancellationToken ct)
    {
        lock(gate)
        {
            var decision = current() && !StaleDatabase && receipt==Receipt ? PersonalWorkspaceAuthority.Admit(Prior,Existing,actor,Member,command) : new(SchedulingStatus.Denied);
            if (decision.Status==SchedulingStatus.Applied) Prior=decision.Claim;
            return Task.FromResult(decision);
        }
    }
}


sealed class DirectoryStore(Guid owner,Guid workspace,bool rejectHistory) : ReceiptSink,IWorkspaceDirectoryDisclosure,IAtomicSchedulingStorage,IWorkspaceMembershipReader,IWorkspaceMembersPageReader
{
    public SchedulingStatus Status {get;set;}=SchedulingStatus.Applied;
    public Task<WorkspaceMembership?> ReadMembershipAsync(Guid id,Guid principal,CancellationToken ct) =>
        Task.FromResult<WorkspaceMembership?>(id==workspace && principal==owner ? new(id,principal,1,WorkspaceRole.Administrator,MembershipStatus.Active) : null);
    public async Task<ImmutableArray<MembershipEvent>?> ReadMembershipHistoryAsync(Guid id,Guid actor,CancellationToken ct)
    {
        if (rejectHistory)
            throw new Exception("A bounded member page cannot load full history.");
        var member = await ReadMembershipAsync(id,actor,ct);
        return member == null ? null : [new(member,null,DateTimeOffset.UnixEpoch)];
    }
    public async Task<ImmutableArray<WorkspaceMembership>?> ReadMembersPageAsync(Guid id,Guid actor,Guid after,int limit,CancellationToken ct)
    {
        if(after!=Guid.Empty || limit!=50) throw new Exception("Unexpected member page cursor or size.");
        var member = await ReadMembershipAsync(id,actor,ct);
        return member == null ? null : [member];
    }
    public Task<WorkspaceDirectoryDisclosure> DiscloseDirectoryAsync(Guid actor, Guid after, int maximumRows, Func<bool> current, CancellationToken ct)
    {
        if(actor!=owner || !current() || maximumRows!=51) throw new Exception("Incorrect page binding.");
        var member=new WorkspaceMembership(workspace,actor,1,WorkspaceRole.Administrator,MembershipStatus.Active);
        return Task.FromResult(new WorkspaceDirectoryDisclosure(Status,[new(member,"Personal workspace")],workspace,DateTimeOffset.UtcNow));
    }
    public Task<WorkspaceSettingsView?> DiscloseSettingsAsync(Guid actor,Guid id,Func<bool> current,CancellationToken ct) =>
        Task.FromResult<WorkspaceSettingsView?>(actor==owner && current() && id==workspace && Status==SchedulingStatus.Applied
            ? new(workspace,1,"bootstrap","Personal workspace") : null);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction,T> transition,CancellationToken token=default) =>
        throw new Exception("Unbounded scheduling access.");
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token=default) => throw new Exception("Unbounded scheduling snapshot.");
}

abstract class ReceiptSink : IWorkspaceResponseDelivery
{
    public volatile bool Withdraw;
    public bool Conflict {get; set;}
    public string? LastSeal {get;private set;}
    public WorkspaceProjection? LastProjection {get;private set;}
    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> bytes,
        Func<bool> current, Func<CancellationToken,Task> write, CancellationToken token)
    {
        if (actor==Guid.Empty || !current() || Withdraw) return SchedulingStatus.Denied;
        if (Conflict) return SchedulingStatus.Conflict;
        LastProjection=projection;
        LastSeal=Convert.ToHexStringLower(SHA256.HashData(bytes.Span));
        await write(token);
        return SchedulingStatus.Applied;
    }
}
