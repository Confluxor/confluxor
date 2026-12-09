using System.Collections.Immutable;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;

if (args is ["native", var lineage, var port])
{
    await NativeDelegations.Run(lineage, int.Parse(port));
    return;
}

var root = Directory.CreateTempSubdirectory("workspace-provider-delegations-");
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
var deployment = Guid.NewGuid();
var workspace = Guid.NewGuid();
var neighbor = Guid.NewGuid();
var issuer = new FixtureIdentity();
var identity = new ManagementIdentity(new ScopedApiIdentity(issuer,
    new(TimeSpan.FromMinutes(2), CryptoRequirement.Classical, CryptoRequirement.Classical),
    TimeProvider.System), [issuer], "fixture");
var store = new FixtureStore(workspace, issuer.Admin, issuer.Delegate) { Allowed = ["stock-b"] };
var grants = Path.Combine(root.FullName, "installation-grants.json");
var previous = InstallationGrantActivation.First;
var authorityLive = true;
var cases = 0;

try
{
    Activate(workspace);
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
    await using var app = builder.Build();
    WorkspaceProviderPolicyApi.Baseline Baseline() => new(new string('a', 64), ["stock-a", "stock-b"]);
    CryptoEvidence Transport(HttpContext _) => authorityLive ? CryptoEvidence.VerifiedClassical : CryptoEvidence.Unverified;
    WorkspaceProviderPolicyApi.Map(app, identity, store, grants, deployment, Baseline, Transport);
    WorkspaceProviderDelegationApi.Map(app, store, identity, grants, deployment, Baseline, Transport);
    app.MapGet("/api/v1/workspaces/{selected:guid}/membership", (Guid selected) =>
        Results.Json(new { workspace = selected, principal = issuer.Delegate, revision = 1, role = "Engineer", status = "Active" }));
    await app.StartAsync(timeout.Token);
    var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    using var network = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(address) };
    var path = $"/api/v1/workspaces/{workspace:D}/delegations";
    var recipientPath = path + "/provider-eligibility";

    var initial = await Fetch("/" + path.TrimStart('/') + "/" + issuer.Delegate.ToString("D"), "admin");
    using var adminView = JsonDocument.Parse(initial.Body);
    var grantRevision = adminView.RootElement.GetProperty("grantRevision").GetString()!;
    Check(initial.Code == 200 && adminView.RootElement.GetProperty("revision").GetInt64() == 0 &&
        (await Fetch(recipientPath, "delegate")) is { Code: 404, Body: "" }, "outer grant holder sees only the exact target and the recipient starts denied");

    var operation = Guid.NewGuid();
    var input = Write(operation, grantRevision, 0);
    var first = await Fetch(path + "/changes", "admin", input);
    var replay = await Fetch(path + "/changes", "admin", input);
    Check(first.Code == 201 && replay.Code == 200 && first.Body == replay.Body && store.Events == 1,
        "original grant and exact replay return the same scoped receipt");
    Check((await Fetch(path + "/changes", "admin", Write(operation, grantRevision, 0, "withdrawn"))).Code == 409 &&
        (await Fetch(path + "/changes", "admin", Write(Guid.NewGuid(), grantRevision, 0))).Code == 409,
        "changed replay and stale revision cannot create another event");
    var effective = await Fetch(recipientPath, "delegate");
    using var projection = JsonDocument.Parse(effective.Body);
    Check(effective.Code == 200 && projection.RootElement.EnumerateObject().Count() == 3 &&
        projection.RootElement.GetProperty("effectiveProviderRefs").EnumerateArray().Select(item => item.GetString()).SequenceEqual(["stock-b"]),
        "current recipient gains effective policy refs only");
    Check((await Fetch(path + "/changes", "delegate", input)).Code == 401 &&
        (await Fetch($"/api/v1/configuration/workspaces/{workspace:D}/providers/eligibility", "delegate", "{}")).Code == 401 &&
        (await Fetch(path + "/changes", "admin-no-delegate", input)).Code == 401,
        "delegate cannot modify policy, and direct provider authority alone cannot issue delegation");
    Check((await Fetch($"/api/v1/workspaces/{neighbor:D}/delegations/provider-eligibility", "delegate")).Code == 404 &&
        (await Fetch(recipientPath, "outsider")).Code == 404 &&
        (await Fetch(path + "/changes", "admin", Write(Guid.NewGuid(), grantRevision, 1,
            operations: ["workspace.providers.read", "installation.finance.manage"]))).Code == 400,
        "cross-workspace, wrong principal and broader permission requests are denied");
    store.AfterPolicyRead = () => authorityLive = false;
    Check((await Fetch(recipientPath, "delegate")) is { Code: 404, Body: "" },
        "authority withdrawal after policy read suppresses actual HTTP receipt");
    authorityLive = true;
    store.AfterPolicyRead = null;
    store.WithdrawRecipient = true;
    Check((await Fetch(recipientPath, "delegate")).Code == 404, "withdrawn canonical member cannot read");
    store.WithdrawRecipient = false;
    store.OverrideExpiry = DateTimeOffset.UtcNow.AddSeconds(-1);
    Check((await Fetch(recipientPath, "delegate")).Code == 404, "expired delegated authority cannot read");
    store.OverrideExpiry = null;

    using var clientHttp = new HttpClient(new LoopbackClient(network));
    using var output = new StringWriter();
    var cli = new EngineerClient(clientHttp, new Uri("https://workspace.fixture/"), output);
    cli.SignIn("delegate");
    Check(await cli.SelectWorkspaceAsync(workspace, timeout.Token) &&
        await cli.ExecuteAsync(["workspace", "delegated-providers"], true, true, cancellationToken: timeout.Token) == 0 &&
        output.ToString().Contains("stock-b", StringComparison.Ordinal), "headless CLI reads the same exact effective view");
    var revoked = await Fetch(path + "/changes", "admin", Write(Guid.NewGuid(), grantRevision, 1, "withdrawn"));
    Check(revoked.Code == 201 && (await Fetch(recipientPath, "delegate")).Code == 404,
        "explicit CAS withdrawal prevents further policy disclosure");

    var renewed = await Fetch(path + "/changes", "admin", Write(Guid.NewGuid(), grantRevision, 2));
    Check(renewed.Code == 201 && (await Fetch(recipientPath, "delegate")).Code == 200,
        "fresh authorized mutation restores the narrow read");
    cli.SignIn("admin");
    var cliOperation = Guid.NewGuid();
    var cliExpiry = DateTimeOffset.UtcNow.AddHours(1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
    Check(await cli.SelectWorkspaceAsync(workspace, timeout.Token) &&
        await cli.ExecuteAsync(["workspace", "change-provider-delegation", cliOperation.ToString("D"),
            issuer.Delegate.ToString("D"), "3", grantRevision, "active", cliExpiry],
            true, true, cancellationToken: timeout.Token) == 0 &&
        store.LastCommand is { Active: true, ExpiresAt.Offset: var offset } written &&
        written.Operation == cliOperation && offset == TimeSpan.Zero,
        "headless CLI writes the same scoped CAS command and validates its bound receipt");
    Activate(neighbor);
    Check((await Fetch(recipientPath, "delegate")) is { Code: 404, Body: "" },
        "changing the actual installation grant activation withdraws the delegated read");

    Console.WriteLine($"Workspace provider delegation checks: {cases} passed, 0 failed, 0 skipped.");

    async Task<(int Code, string Body)> Fetch(string route, string bearer, string? json = null)
    {
        using var request = new HttpRequestMessage(json is null ? HttpMethod.Get : HttpMethod.Post, route);
        request.Headers.Authorization = new("Bearer", bearer);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await network.SendAsync(request, timeout.Token);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(timeout.Token));
    }
}
finally { root.Delete(recursive: true); }

void Activate(Guid target)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment,
        grants = new[] { new { principal = issuer.Admin, operation = "installation.workspace-providers.manage", workspace = target } } });
    File.WriteAllBytes(grants + ".next", bytes);
    File.Move(grants + ".next", grants, overwrite: true);
    previous = InstallationGrantActivation.Activate(grants, deployment, previous,
        Convert.ToHexStringLower(SHA256.HashData(bytes))).ToString("D");
}

string Write(Guid operation, string expectedGrantRevision, long expectedRevision, string state = "active", string[]? operations = null) =>
    JsonSerializer.Serialize(new { version = 1, operation, principal = issuer.Delegate, resource = workspace,
        operations = operations ?? ["workspace.providers.read"], state, expectedGrantRevision, expectedRevision });

void Check(bool condition, string label)
{
    if (!condition) throw new InvalidDataException(label);
    ++cases;
    Console.WriteLine("PASS " + label);
}

sealed class FixtureIdentity : IApiIdentityLinks, IApiIssuerAdapter
{
    public string Issuer => "fixture";
    internal Guid Admin { get; } = Guid.NewGuid();
    internal Guid Delegate { get; } = Guid.NewGuid();
    internal Guid Outsider { get; } = Guid.NewGuid();

    public bool IsVerifiedUser(Guid principal) => principal == Admin || principal == Delegate || principal == Outsider;

    public ApiIdentityLink? FindVerified(string issuer, string subject) => subject switch
    {
        "admin" or "admin-no-delegate" => new(Admin, ApiIdentityKind.User),
        "delegate" => new(Delegate, ApiIdentityKind.User),
        "outsider" => new(Outsider, ApiIdentityKind.User),
        _ => null
    };

    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        var scopes = bearer switch
        {
            "admin" => new[] { "workspace:delegations:manage", "platform:workspace-providers:manage", "workspace:admin", "workspace:read" },
            "admin-no-delegate" => ["platform:workspace-providers:manage", "workspace:admin", "workspace:read"],
            _ => ["workspace:providers:read", "workspace:read"]
        };
        return new(Issuer, bearer, "fixture", [.. scopes], now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}

sealed class FixtureStore(Guid workspace, Guid issuer, Guid recipient) :
    IWorkspaceProviderDelegations, IWorkspaceProviderPolicies, IWorkspaceResponseDelivery
{
    private readonly List<(WorkspaceProviderDelegation Binding, WorkspaceProviderDelegationRequest Command)> events = [];
    internal int Events => events.Count;
    internal WorkspaceProviderDelegationRequest LastCommand => events[^1].Command;
    internal ImmutableArray<string> Allowed { get; init; }
    internal DateTimeOffset? OverrideExpiry { get; set; }
    internal Action? AfterPolicyRead { get; set; }
    internal bool WithdrawRecipient { get; set; }
    private WorkspaceProviderDelegation? Latest => events.Count == 0 ? null : events[^1].Binding with { ExpiresAt = OverrideExpiry };

    public Task<WorkspaceProviderDelegationOutcome> ReadProviderDelegationAsync(Guid selected, Guid actor, Guid principal,
        Func<bool> current, CancellationToken token) =>
        Task.FromResult(selected == workspace && actor == issuer && principal == recipient && current()
            ? new WorkspaceProviderDelegationOutcome(200, Latest) : new WorkspaceProviderDelegationOutcome(404));

    public Task<WorkspaceProviderDelegationOutcome> ChangeProviderDelegationAsync(Guid deployment, Guid selected, Guid actor,
        Guid principal, Guid activation, string activeGrantRevision, DateTimeOffset? outerExpiry,
        WorkspaceProviderDelegationRequest command, Func<bool> current, CancellationToken token)
    {
        if (selected != workspace || actor != issuer || principal != recipient || !current())
            return Task.FromResult(new WorkspaceProviderDelegationOutcome(404));
        var previous = events.FirstOrDefault(row => row.Command.Operation == command.Operation);
        if (previous.Binding is { } binding)
            return Task.FromResult(previous.Command == command ? new WorkspaceProviderDelegationOutcome(200, binding)
                : new WorkspaceProviderDelegationOutcome(409));
        if (activeGrantRevision != command.ExpectedGrantRevision || (Latest?.Revision ?? 0) != command.ExpectedRevision)
            return Task.FromResult(new WorkspaceProviderDelegationOutcome(409));
        var recorded = new WorkspaceProviderDelegation(deployment, workspace, principal, actor, command.ExpectedRevision + 1,
            command.Operation, activation, 1, 2, command.Active, command.ExpiresAt ?? outerExpiry);
        events.Add((recorded, command));
        return Task.FromResult(new WorkspaceProviderDelegationOutcome(201, recorded));
    }

    public Task<DelegatedProviderPolicy?> ReadDelegatedProviderPolicyAsync(Guid selected, Guid principal,
        Func<WorkspaceProviderDelegation, bool> current, CancellationToken token)
    {
        var grant = Latest;
        if (selected != workspace || principal != recipient || WithdrawRecipient || grant is not { Active: true } || !current(grant))
            return Task.FromResult<DelegatedProviderPolicy?>(null);
        var response = new DelegatedProviderPolicy(grant, new(workspace, 1, Guid.NewGuid(), Allowed, new string('b', 64)));
        AfterPolicyRead?.Invoke();
        return Task.FromResult<DelegatedProviderPolicy?>(response);
    }

    public Task<WorkspaceProviderPolicyResult> ReadWorkspaceProviderPolicyAsync(Guid workspace, Guid actor, Func<bool> current, CancellationToken token) =>
        Task.FromResult(new WorkspaceProviderPolicyResult(404));
    public Task<WorkspaceProviderPolicyResult> SetWorkspaceProviderPolicyAsync(Guid workspace, Guid actor, Guid deployment,
        string grantRevision, string installationRevision, ImmutableArray<string> providers, WorkspaceProviderChange command,
        Func<bool> current, CancellationToken token) => throw new InvalidOperationException("Narrow read must not admit direct mutations.");

    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection,
        ReadOnlyMemory<byte> payload, Func<bool> currentIdentity, Func<CancellationToken, Task> beginWrite, CancellationToken token)
    {
        if (!currentIdentity() || projection is WorkspaceProjection.DelegatedProviderRead read && read.Grant != Latest)
            return SchedulingStatus.Denied;
        await beginWrite(token);
        return SchedulingStatus.Applied;
    }
}

sealed class LoopbackClient(HttpClient target) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var local = new HttpRequestMessage(request.Method, request.RequestUri!.PathAndQuery);
        local.Headers.Authorization = request.Headers.Authorization;
        if (request.Content is not null)
        {
            local.Content = new ByteArrayContent(await request.Content.ReadAsByteArrayAsync(cancellationToken));
            local.Content.Headers.ContentType = request.Content.Headers.ContentType;
        }
        return await target.SendAsync(local, cancellationToken);
    }
}
