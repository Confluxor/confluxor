using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;

int count = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
    count++;
}
if (args is ["native", var chain, var port])
{
    await NativeWorkspaceNames.Run(chain, int.Parse(port), Check);
    Console.WriteLine($"Native workspace name driver checks: {count} passed, 0 failed, 0 skipped.");
    return;
}

var folder = Directory.CreateTempSubdirectory("ox-workspace-names-");
try
{
    var deployment = Guid.NewGuid(); var workspace = Guid.NewGuid(); var admin = Guid.NewGuid(); var outsider = Guid.NewGuid();
    var manifest = Path.Combine(folder.FullName, "names.json");
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 1,
        deployment,
        managePersonal = true,
        workspaces = new[] { new { workspace, ownership = "managed", displayName = "Team" } }
    });
    File.WriteAllBytes(manifest, bytes);
    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(manifest, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
    string? Settings(string name) => name switch
    {
        "ORCHESTRIX_MANAGEMENT_WORKSPACE_NAMES_FILE" => manifest,
        "ORCHESTRIX_MANAGEMENT_WORKSPACE_NAMES_SHA256" => hash,
        _ => null
    };
    Check(WorkspaceNameConfiguration.Read(_ => null, null) == null, "historical installations keep external ownership");
    try { _=WorkspaceNameConfiguration.Read(Settings,deployment); throw new Exception("Missing activation was accepted"); }
    catch(IOException) { Check(true,"staged declaration alone confers no naming authority"); }
    var active = WorkspaceNameConfiguration.Activate(manifest,deployment,"uninitialized",hash);
    Check(WorkspaceNameConfiguration.Activate(manifest,deployment,"uninitialized",hash)==active,"initial activation is exactly replayable");
    var policy = WorkspaceNameConfiguration.Read(Settings, deployment)!;
    Check(WorkspaceNamePolicy.IsDigest(policy.Digest) && hash!=policy.Digest,"public policy revision binds the activated generation");
    Check(policy.Current() && policy.Find(workspace, false) == new WorkspaceNameEnrollment(workspace, "managed", "Team"), "exact deployment-owned declaration and digest");
    Check(policy.Find(outsider, false) == null && policy.Find(outsider, true)?.Ownership == "managed", "only proven personal bootstraps inherit personal enrollment");
    try { WorkspaceNameConfiguration.Read(Settings, Guid.NewGuid()); throw new Exception("Foreign deployment accepted"); }
    catch (InvalidDataException) { Check(true, "foreign deployment declaration refused"); }
    var reversed = Guid.NewGuid();
    var explicitOwner = new WorkspaceNamePolicy(deployment, hash, true, [new(reversed, "declarative", "External")], () => true, () => new MemoryStream());
    Check(explicitOwner.Find(reversed, true)?.Ownership == "declarative", "explicit external ownership takes precedence over personal enrollment");
    try { _ = new WorkspaceNamePolicy(deployment, hash, false, [new(workspace, "managed", null), new(workspace, "declarative", null)], () => true, () => new MemoryStream()); throw new Exception("Duplicate workspace accepted"); }
    catch (InvalidDataException) { Check(true, "ambiguous duplicate workspace ownership rejected"); }
    var view = new WorkspaceSettingsView(workspace, 1, "managed", "Personal") { PolicyRevision = hash };
    var command = new WorkspaceNameCommand(Guid.NewGuid(), 1, hash, "Café");
    var claim = WorkspaceNames.Admit(view, admin, command, null);
    Check(claim == new WorkspaceNameOutcome(201, new(command.Operation, workspace, 2)), "immutable personal bootstrap begins at revision one");
    var prior = new RecordedWorkspaceName(admin, 2, command.DisplayName, hash);
    Check(WorkspaceNames.Admit(view with { Revision = 3 }, admin, command, prior).Status == 200, "exact earlier operation remains replayable");
    Check(WorkspaceNames.Admit(view, outsider, command, prior).Status == 409 &&
        WorkspaceNames.Admit(view, admin, command with { DisplayName = "Edited" }, prior).Status == 409, "replay binds actor and name");
    Check(WorkspaceNames.Admit(view with { Ownership = "declarative" }, admin, command, prior).Status == 409 &&
        WorkspaceNames.Admit(view with { PolicyRevision = new string('b', 64) }, admin, command, prior).Status == 409, "ownership and policy changes block replay");

    var identity = new ManagementIdentity(new(new Links(admin, outsider), new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), TimeProvider.System),
        [new IssuerAdapter()], "management");
    var store = new Store(workspace, admin, policy.Digest);
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.Logging.ClearProviders();
    builder.WebHost.UseKestrel(o => { o.Limits.MaxRequestBodySize = 0; o.Listen(IPAddress.Loopback, 0); });
    await using var app = builder.Build();
    WorkspaceApi.Map(app, store, identity, _ => CryptoEvidence.VerifiedClassical);
    await app.StartAsync();
    var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
    using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(8) };
    var route = $"/api/v1/workspaces/{workspace:D}/settings";
    async Task<(HttpStatusCode Code, string Body)> Request(string method, string auth, string? body = null)
    {
        using var req = new HttpRequestMessage(new HttpMethod(method), route + (method == "GET" ? "" : "/display-name"));
        req.Headers.Authorization = new("Bearer", auth);
        if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(req);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }
    var op = Guid.NewGuid();
    var payload = JsonSerializer.Serialize(new { version = 1, operation = op, expectedRevision = 0, expectedPolicy = policy.Digest, displayName = "Design" });
    var before = await Request("GET", "read");
    Check(before.Code == HttpStatusCode.OK && JsonDocument.Parse(before.Body).RootElement.GetProperty("policyRevision").GetString() == policy.Digest, "separate read authority exposes exact current ownership pin");
    Check((await Request("POST", "read", payload)).Code == HttpStatusCode.Unauthorized &&
        (await Request("POST", "write", payload)).Code == HttpStatusCode.Unauthorized, "read and mutation identity scopes required independently");
    Check((await Request("POST", "outsider", payload)).Code == HttpStatusCode.NotFound, "matching token scopes alone cannot grant workspace administration");
    Check((await Request("POST", "admin", payload.Replace("\"version\":1", "\"version\":1,\"version\":1"))).Code == HttpStatusCode.BadRequest &&
        (await Request("POST", "admin", payload.Replace("Design", " Design"))).Code == HttpStatusCode.BadRequest, "duplicate property and invalid label rejected");
    Check((await Request("POST", "admin", new string('x', 2049))).Code == HttpStatusCode.BadRequest && store.Changed == 0, "oversized body rejected before storage");
    var first = await Request("POST", "admin", payload);
    var receipt = JsonDocument.Parse(first.Body).RootElement;
    Check(first.Code == HttpStatusCode.Created && receipt.GetProperty("operation").GetGuid() == op &&
        receipt.GetProperty("workspace").GetGuid() == workspace && receipt.GetProperty("revision").GetInt64() == 1, "bounded stock Kestrel body and exact receipt");
    Check((await Request("POST", "admin", payload)).Code == HttpStatusCode.OK && store.Changed == 1, "identical retry emits original receipt once");
    Check((await Request("POST", "admin", payload.Replace("Design", "Change"))).Code == HttpStatusCode.Conflict, "changed replay rejected");
    var after = await Request("GET", "admin");
    Check(JsonDocument.Parse(after.Body).RootElement.GetProperty("displayName").GetString() == "Design", "next settings read includes committed name");
    store.Withhold = true;
    var withheld = await Request("POST", "admin", payload);
    Check(withheld.Code == HttpStatusCode.NotFound && !withheld.Body.Contains(op.ToString()), "withdrawal before receipt handoff suppresses data");
    store.Withhold = false;
    using var bridge = new HttpClient(new LocalCommandTransport(address, workspace));
    var cli = new EngineerClient(bridge, new Uri("https://workspace.invalid/"), TextWriter.Null);
    cli.SignIn("admin");
    Check(await cli.SelectWorkspaceAsync(workspace), "CLI confirms selected workspace");
    var cliExit = await cli.ExecuteAsync(["workspace", "rename", Guid.NewGuid().ToString("D"), "1", policy.Digest, "Engineering"], true, true);
    Check(cliExit == 0 && store.Changed == 2 && store.View.DisplayName == "Engineering", "headless CLI edits through actual Worker route");
    await app.StopAsync();
    async Task<(int Code,string Receipt)> ChildActivate(string previous,string approved)
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet"){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach (var argument in new[]{typeof(ManagementHost).Assembly.Location,"workspace-names","activate",manifest,deployment.ToString("D"),previous,approved})
            start.ArgumentList.Add(argument);
        using var child=System.Diagnostics.Process.Start(start) ?? throw new Exception("Missing operator command process.");
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
        return(child.ExitCode,(await child.StandardOutput.ReadToEndAsync()).Trim());
    }
    var changed=Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace("managed","declarative"));
    var next=Convert.ToHexStringLower(SHA256.HashData(changed));
    using(var live=policy.Hold() ?? throw new Exception("Unable to acquire active naming authority"))
    {
        File.WriteAllBytes(manifest,changed);
        Check((await ChildActivate(active.ToString("D"), next)).Code==2,"real operator process cannot activate over shared effect or disclosure");
    }
    var rotation=await ChildActivate(active.ToString("D"),next);
    Check(rotation.Code==0 && Guid.TryParseExact(rotation.Receipt,"D",out _),"operator activates after in-flight shared authority releases");
    Check(!policy.Current() && policy.Hold()==null,"old Worker refuses the retired receipt");
    File.WriteAllBytes(manifest,bytes);
    Check((await ChildActivate(active.ToString("D"),hash)).Code==2,"stale compare-and-swap cannot restore former ownership");
    Check((await ChildActivate(rotation.Receipt,hash)).Code==0 && !policy.Current(),"reactivation of prior bytes cannot revive the earlier activation identity");
    var reactivated=WorkspaceNameConfiguration.Read(Settings,deployment)!;
    Check(reactivated.Digest!=policy.Digest,"restored declaration requires a new client policy revision");
    File.Delete(manifest);
    Check(!reactivated.Current(), "withdrawal or absence invalidates policy");
    File.WriteAllBytes(manifest, bytes);
    Check(!reactivated.Current(), "restoring prior bytes cannot reactivate an observed withdrawn handle");
}
finally { folder.Delete(true); }
Console.WriteLine($"Workspace name checks: {count} passed, 0 failed, 0 skipped.");

sealed class Links(Guid admin, Guid outsider) : IApiIdentityLinks
{
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer != "fixture" ? null : new(subject == "outsider" ? outsider : admin, ApiIdentityKind.User);
}
sealed class IssuerAdapter : IApiIssuerAdapter
{
    public string Issuer => "fixture";
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        string[] scopes = bearer switch
        {
            "read" => ["workspace:read"],
            "write" => ["workspace:admin"],
            "outsider" or "admin" => ["workspace:admin", "workspace:read"],
            _ => []
        };
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return scopes.Length == 0 ? null : new(Issuer, bearer, "management", scopes.ToImmutableArray(), now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}
sealed class LocalCommandTransport(Uri address, Guid workspace) : HttpMessageHandler
{
    private readonly HttpClient local = new(new SocketsHttpHandler { UseProxy = false });
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri!.AbsolutePath == $"/api/v1/workspaces/{workspace:D}/membership")
            return new(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        using var forwarded = new HttpRequestMessage(request.Method, new Uri(address, request.RequestUri.PathAndQuery));
        forwarded.Headers.Authorization = request.Headers.Authorization;
        forwarded.Content = new ByteArrayContent(await request.Content!.ReadAsByteArrayAsync(token));
        forwarded.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return await local.SendAsync(forwarded, token);
    }
    protected override void Dispose(bool disposing) { if (disposing) local.Dispose(); base.Dispose(disposing); }
}
sealed class Store(Guid workspace, Guid admin, string hash) : IAtomicSchedulingStorage, IWorkspaceDirectoryDisclosure, IWorkspaceNameAdministration, IWorkspaceResponseDelivery
{
    public WorkspaceSettingsView View = new(workspace, 0, "managed", "Team") { PolicyRevision = hash };
    private readonly Dictionary<Guid, RecordedWorkspaceName> events = [];
    public int Changed => events.Count;
    public bool Withhold;
    public bool CurrentNameAuthority() => true;
    public Task<WorkspaceNameOutcome> RenameWorkspaceAsync(Guid id, Guid by, WorkspaceNameCommand command, Func<bool> current, CancellationToken ct)
    {
        if (id != workspace || by != admin || !current()) return Task.FromResult(new WorkspaceNameOutcome(404));
        var result = WorkspaceNames.Admit(View, by, command, events.GetValueOrDefault(command.Operation));
        if (result is { Status: 201, Receipt: { } row })
        {
            events.Add(command.Operation, new(by, row.Revision, command.DisplayName, command.ExpectedPolicy));
            View = View with { Revision = row.Revision, DisplayName = command.DisplayName };
        }
        return Task.FromResult(result);
    }
    public Task<WorkspaceSettingsView?> DiscloseSettingsAsync(Guid actor, Guid id, Func<bool> current, CancellationToken ct) =>
        Task.FromResult<WorkspaceSettingsView?>(actor == admin && id == workspace && current() ? View : null);
    public Task<WorkspaceDirectoryDisclosure> DiscloseDirectoryAsync(Guid actor, Guid after, int maximum, Func<bool> current, CancellationToken ct) => throw new NotSupportedException();
    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> bytes,
        Func<bool> current, Func<CancellationToken, Task> write, CancellationToken ct)
    {
        if (Withhold || !current() || actor != admin) return SchedulingStatus.Denied;
        if (projection is not (WorkspaceProjection.NameChange or WorkspaceProjection.Settings)) throw new InvalidOperationException();
        await write(ct);
        return SchedulingStatus.Applied;
    }
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken ct = default) => throw new NotSupportedException();
}
