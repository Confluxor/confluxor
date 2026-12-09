using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Orchestrix.Cli;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Management;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

if (args is ["native", var lineage, var port])
{
    await NativeTeamWorkspaceCreation.RunAsync(lineage, int.Parse(port));
    return;
}

const string route = "/api/v1/platform/workspaces/changes";
const string grantVariable = "ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE";
var root = Directory.CreateTempSubdirectory("team-workspace-creation-");
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
var deployment = Guid.NewGuid();
var issuer = new FixtureIdentity();
var identity = new ManagementIdentity(new ScopedApiIdentity(issuer,
    new(TimeSpan.FromMinutes(2), CryptoRequirement.Classical, CryptoRequirement.Classical),
    TimeProvider.System), [issuer], FixtureIdentity.Resource);
var config = ManagementOperationalConfiguration.Read(key => key.EndsWith("DEPLOYMENT_ID", StringComparison.Ordinal)
    ? deployment.ToString("D") : null);
var store = new FixtureCreationStore();
var grantFile = Path.Combine(root.FullName, "grants.json");
var activation = InstallationGrantActivation.First;
var currentEpoch = true;
var cases = 0;

try
{
    SetGrants(issuer.Owner);
    Environment.SetEnvironmentVariable(grantVariable, grantFile);
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
    await using var app = builder.Build();
    InstallationManagementApi.MapWithInfrastructure(app, identity, store, config, null, _ => Task.FromResult(true),
        _ => CryptoEvidence.VerifiedClassical, null, _ => null, null, null, null, null,
        currentEpoch: () => currentEpoch, teamWorkspaces: store);
    await app.StartAsync(timeout.Token);
    var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(address) };

    var caps = await Fetch(http, HttpMethod.Get, "/api/v1/session/capabilities", "owner");
    using var parsed = JsonDocument.Parse(caps.Body);
    var grant = parsed.RootElement.GetProperty("installationGrants").EnumerateArray().Single();
    var revision = grant.GetProperty("revision").GetString()!;
    Check(caps.Code == 200 && caps.NoStore && grant.GetProperty("operation").GetString() == "installation.workspaces.create" &&
        revision == TeamWorkspaceApi.GrantRevision(InstallationGrantActivation.Read(grantFile, deployment)),
        "capabilities disclose the effective installation grant revision to its owner");

    var operation = Guid.NewGuid();
    var command = Command(operation, revision, "Research");
    var first = await Fetch(http, HttpMethod.Post, route, "owner", command);
    var replay = await Fetch(http, HttpMethod.Post, route, "owner", command);
    using var receipt = JsonDocument.Parse(first.Body);
    var workspace = receipt.RootElement.GetProperty("workspace").GetGuid();
    Check(first.Code == 201 && replay.Code == 200 && first.Body == replay.Body && first.NoStore &&
        workspace != Guid.Empty && workspace != operation && receipt.RootElement.EnumerateObject().Count() == 3 &&
        receipt.RootElement.GetProperty("operation").GetGuid() == operation && store.Count == 1 &&
        store.LastActor == issuer.Owner, "new creation and exact replay expose only the same founder receipt");

    Check((await Fetch(http, HttpMethod.Post, route, "no-grant", command)) is { Code: 403, Body: "" } &&
        (await Fetch(http, HttpMethod.Post, route, "workspace-admin", command)) is { Code: 401, Body: "" } &&
        (await Fetch(http, HttpMethod.Post, route, "service", command)) is { Code: 401, Body: "" },
        "scope, installation grant and linked human identity are independent prerequisites");
    Check((await Fetch(http, HttpMethod.Post, route, "owner", Command(operation, revision, "Changed"))) is { Code: 409, Body: "" } &&
        (await Fetch(http, HttpMethod.Post, route, "owner", Command(Guid.NewGuid(), new string('a', 64), "Stale"))) is { Code: 409, Body: "" } &&
        (await Fetch(http, HttpMethod.Post, route, "owner", Command(Guid.NewGuid(), revision, "Stale revision", expectedRevision: 1))) is { Code: 409, Body: "" },
        "changed replays and stale installation or resource revisions prevent new effects");
    Check((await Fetch(http, HttpMethod.Post, route, "owner",
        Command(Guid.NewGuid(), revision, "Other")!.Replace("\"action\":\"create\"", "\"action\":\"create\",\"owner\":\"other\"", StringComparison.Ordinal))) is
            { Code: 400, Body: "" } && store.Count == 1,
        "callers cannot nominate an owner or submit extra fields");

    store.AfterCommit = () => currentEpoch = false;
    var withdrew = await Fetch(http, HttpMethod.Post, route, "owner", Command(Guid.NewGuid(), revision, "Committed"));
    Check(withdrew is { Code: 404, Body: "" } && store.Count == 2,
        "withdrawal after committed effect suppresses the receipt without undoing the effect");
    currentEpoch = true;
    store.AfterCommit = null;

    using var cliHttp = new HttpClient(new FixtureTransport(http));
    using var output = new StringWriter();
    var cli = new EngineerClient(cliHttp, new Uri("https://management.test/"), output);
    cli.SignIn("owner");
    var cliId = Guid.NewGuid();
    Check(await cli.ExecuteAsync(["platform", "create-workspace", cliId.ToString("D"), revision, "CLI Team"],
        machine: true, json: true, cancellationToken: timeout.Token) == 0 && store.LastOperation == cliId &&
        output.ToString().Contains(cliId.ToString("D"), StringComparison.Ordinal) && store.Count == 3,
        "headless CLI uses the same unscoped command and verifies the exact receipt");

    SetGrants(issuer.Other);
    Check((await Fetch(http, HttpMethod.Post, route, "owner", command)) is { Code: 403, Body: "" },
        "a revoked founder grant prevents further receipt disclosure");
    var latest = TeamWorkspaceApi.GrantRevision(InstallationGrantActivation.Read(grantFile, deployment));
    var other = await Fetch(http, HttpMethod.Post, route, "no-grant", Command(operation, latest, "Independent Team"));
    using var otherReceipt = JsonDocument.Parse(other.Body);
    Check(other.Code == 201 && otherReceipt.RootElement.GetProperty("workspace").GetGuid() != workspace &&
        store.LastActor == issuer.Other && store.Count == 4,
        "another authorized actor cannot replay or discover a neighbor's creation");

    File.WriteAllText(grantFile + ".next", "{");
    File.Move(grantFile + ".next", grantFile, overwrite: true);
    Check((await Fetch(http, HttpMethod.Post, route, "no-grant", Command(Guid.NewGuid(), latest, "Unavailable"))) is
        { Code: 503, Body: "" } && store.Count == 4,
        "an unavailable installation grant declaration prevents effects and identity disclosure");

    Console.WriteLine($"Team workspace HTTP and CLI checks: {cases} passed, 0 failed, 0 skipped.");
}
finally
{
    Environment.SetEnvironmentVariable(grantVariable, null);
    root.Delete(recursive: true);
}

void SetGrants(Guid principal)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment,
        grants = new[] { new { principal, operation = "installation.workspaces.create" } } });
    File.WriteAllBytes(grantFile + ".next", bytes);
    File.Move(grantFile + ".next", grantFile, overwrite: true);
    activation = InstallationGrantActivation.Activate(grantFile, deployment, activation,
        Convert.ToHexStringLower(SHA256.HashData(bytes))).ToString("D");
}

void Check(bool condition, string title)
{
    if (!condition) throw new InvalidDataException(title);
    ++cases;
    Console.WriteLine("PASS " + title);
}

static string Command(Guid operation, string expectedGrantRevision, string displayName, long expectedRevision = 0) =>
    JsonSerializer.Serialize(new { version = 1, operation, action = "create", expectedRevision, expectedGrantRevision, displayName });

async Task<(int Code, string Body, bool NoStore)> Fetch(HttpClient http, HttpMethod method, string path, string token, string? json = null)
{
    using var request = new HttpRequestMessage(method, path);
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
    using var response = await http.SendAsync(request, timeout.Token);
    return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(timeout.Token),
        response.Headers.CacheControl?.NoStore == true);
}

sealed class FixtureIdentity : IApiIssuerAdapter, IApiIdentityLinks
{
    internal const string Resource = "team-workspace-fixture";
    internal Guid Owner { get; } = Guid.NewGuid();
    internal Guid Other { get; } = Guid.NewGuid();
    public string Issuer => "fixture";

    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var at = DateTimeOffset.UtcNow.AddSeconds(-1);
        return new(Issuer, bearer, Resource, bearer == "workspace-admin"
            ? ["workspace:admin", "identity:read"] : ["identity:read", "platform:workspaces:create"],
            at, at, at.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }

    public ApiIdentityLink? FindVerified(string issuer, string subject) => subject switch
    {
        "owner" or "workspace-admin" => new(Owner, ApiIdentityKind.User),
        "no-grant" => new(Other, ApiIdentityKind.User),
        "service" => new(Other, ApiIdentityKind.Service),
        _ => null
    };
}

sealed class FixtureCreationStore : ITeamWorkspaceCreation, IWorkspaceResponseDelivery, IGovernanceDecisionJournal
{
    private readonly Dictionary<(Guid, Guid), (TeamWorkspaceCommand, TeamWorkspaceReceipt)> entries = [];
    internal Action? AfterCommit { get; set; }
    internal Guid LastActor { get; private set; }
    internal Guid LastOperation { get; private set; }
    internal int Count => entries.Count;

    public Task<TeamWorkspaceOutcome> CreateTeamWorkspaceAsync(Guid deployment, Guid actor, string grantRevision,
        TeamWorkspaceCommand command, Func<bool> currentAuthority, CancellationToken token)
    {
        if (!currentAuthority()) return Task.FromResult(new TeamWorkspaceOutcome(403));
        if (command.ExpectedRevision != 0 || command.ExpectedGrantRevision != grantRevision)
            return Task.FromResult(new TeamWorkspaceOutcome(409));
        if (entries.TryGetValue((actor, command.Operation), out var prior))
            return Task.FromResult(prior.Item1 == command ? new TeamWorkspaceOutcome(200, prior.Item2) : new TeamWorkspaceOutcome(409));
        var receipt = new TeamWorkspaceReceipt(command.Operation, Guid.NewGuid(), 1);
        LastActor = actor;
        LastOperation = command.Operation;
        entries[(actor, command.Operation)] = (command, receipt);
        AfterCommit?.Invoke();
        return Task.FromResult(new TeamWorkspaceOutcome(201, receipt));
    }

    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<CancellationToken, Task> beginWrite, CancellationToken token)
    {
        if (!currentIdentity() || projection is not WorkspaceProjection.TeamCreation created ||
            !entries.TryGetValue((actor, created.Receipt.Operation), out var stored) || stored.Item2 != created.Receipt)
            return SchedulingStatus.Denied;
        await beginWrite(token);
        return SchedulingStatus.Applied;
    }

    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token) =>
        Task.CompletedTask;
}

sealed class FixtureTransport(HttpClient target) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var proxied = new HttpRequestMessage(request.Method, request.RequestUri!.PathAndQuery);
        proxied.Headers.Authorization = request.Headers.Authorization;
        if (request.Content is not null)
        {
            proxied.Content = new ByteArrayContent(await request.Content.ReadAsByteArrayAsync(cancellationToken));
            proxied.Content.Headers.ContentType = request.Content.Headers.ContentType;
        }
        return await target.SendAsync(proxied, cancellationToken);
    }
}
