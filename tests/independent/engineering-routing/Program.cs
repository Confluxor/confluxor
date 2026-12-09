using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Inference;
using Orchestrix.Worker.Management;
using Orchestrix.Worker.Workflows;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
var ct = timeout.Token;
var root = Directory.CreateTempSubdirectory("engineering-routing-");
var deployment = Guid.NewGuid();
var actor = Guid.NewGuid();
var workspace = Guid.NewGuid();
var task = Guid.NewGuid();
var primary = Guid.NewGuid();
var alternate = Guid.NewGuid();
var changedPredecessor = Guid.NewGuid();
var manifest = Path.Combine(root.FullName, "inventory.json");
var grants = Path.Combine(root.FullName, "grants.json");
var grantsVersion = InstallationGrantActivation.First;
var store = new FixtureStore();
var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
const string route = "/api/v1/configuration/installation/routing/engineering";
var passed = 0;
var epoch = true;
try
{
    using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var now = DateTimeOffset.UtcNow;
    var left = QualifiedGatewayFixture.Write(Path.Combine(root.FullName, "left"), now,
        provider: "fixture-left", funding: "local", signer: signer);
    var right = QualifiedGatewayFixture.Write(Path.Combine(root.FullName, "right"), now,
        provider: "fixture-right", funding: "local", signer: signer);
    var first = QualifiedGateway.Load(left.Evidence, left.PublicKey);
    var second = QualifiedGateway.Load(right.Evidence, left.PublicKey);
    var ranked = Guid.NewGuid();
    var generated = Guid.NewGuid();
    var fallback = Guid.NewGuid();
    const string workRevision = "fixture-revision";
    var authority = new StepInputAuthority(new(workspace.ToString("D"), task.ToString("D"), workRevision), actor, actor, []);
    EngineeringRunGrant Grant(QualifiedGateway gateway, Guid run, WorkflowMode mode) =>
        new(run, actor, task, workRevision, mode.ToString(), gateway.Route.ProviderId, gateway.Route.Model, gateway.Funding.ToString(),
            gateway.Recipient, gateway.EvidenceDigest, 0, gateway.ExpiresAt);
    EngineeringRunGrant[] bindings =
    [
        Grant(first, ranked, WorkflowMode.Analyze), Grant(second, ranked, WorkflowMode.Analyze),
        Grant(first, generated, WorkflowMode.Build), Grant(first, generated, WorkflowMode.Build) with { Role = "author" },
        Grant(second, generated, WorkflowMode.Build) with { Role = "review" },
        Grant(second, fallback, WorkflowMode.Analyze) with { FallbackFrom = ranked }
    ];
    var profile = new StockEngineeringSettings(2, StockEngineeringCatalog.QualifiedProfile, workspace, Guid.NewGuid(),
        "fixture-container", "fixture-repository", root.CreateSubdirectory("mirror").FullName, Environment.ProcessPath!,
        new string('b', 40), ["src/a.cs"], [], [], root.CreateSubdirectory("output").FullName,
        Gateways: new([left.Evidence, right.Evidence], bindings)
        {
            Routing = new("rank-left", RoutePriority.Provider, first.Route.ProviderId)
        });
    EngineeringRunGrant[] roles = [.. bindings];
    roles[3] = roles[3] with { Role = "review" };
    roles[4] = roles[4] with { Role = "author" };
    var other = profile with { Gateways = profile.Gateways! with
        { Runs = roles, Routing = new("rank-right", RoutePriority.Provider, second.Route.ProviderId) } };
    var illicit = other with { Gateways = other.Gateways! with
        { Runs = [.. roles.Take(5), roles[5] with { FallbackFrom = Guid.NewGuid() }] } };
    var inventory = Write(manifest, new
    {
        version = 1, deployment, @default = primary,
        generations = new[]
        {
            new { id = primary, revision = Write(Catalog(primary), profile) },
            new { id = alternate, revision = Write(Catalog(alternate), other) },
            new { id = changedPredecessor, revision = Write(Catalog(changedPredecessor), illicit) }
        }
    });
    Task<EngineeringGenerations> Boot() => EngineeringGenerations.Load(manifest, inventory, deployment, Catalog(primary),
        new NoScheduling(), store, false, left.PublicKey, null, () => epoch, ct);
    var startup = await Boot();
    string? Chooses(EngineeringGenerations boot, StepInputAuthority caller, Guid run, string? role = null) =>
        boot.Running.ResolveRoutingChoice(caller, role == null ? WorkflowMode.Analyze : WorkflowMode.Build,
            run, null, DateTimeOffset.UtcNow, role)?.Grant.Provider;
    Check(Chooses(startup, authority, ranked) == first.Route.ProviderId &&
        Chooses(startup, authority, generated, "author") == first.Route.ProviderId,
        "the initial catalog resolves its preferred route and named author under exact scope");

    SetGrants(true);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", grants);
    var issuer = new FixtureIdentity(actor);
    var identity = new ManagementIdentity(new(issuer, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical),
        TimeProvider.System), [issuer], "management");
    var config = ManagementOperationalConfiguration.Read(key => key.EndsWith("DEPLOYMENT_ID", StringComparison.Ordinal)
        ? deployment.ToString("D") : null);
    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(options => { options.Limits.MaxRequestBodySize = 0; options.Listen(IPAddress.Loopback, 0); });
    await using var app = builder.Build();
    InstallationManagementApi.MapWithInfrastructure(app, identity, store, config, null, _ => Task.FromResult(true),
        _ => CryptoEvidence.VerifiedClassical, null, _ => null, startup, null, null, null, currentEpoch: () => epoch);
    await app.StartAsync(ct);
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress =
        new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
    async Task<(int Status, JsonElement Data)> Call(string suffix = "", object? data = null, string credential = "operator")
    {
        using var outbound = new HttpRequestMessage(data == null ? HttpMethod.Get : HttpMethod.Post, route + suffix);
        outbound.Headers.Authorization = new("Bearer", credential);
        if (data != null)
        {
            outbound.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(data));
            outbound.Content.Headers.ContentType = new("application/json");
        }
        using var response = await http.SendAsync(outbound, ct);
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        return ((int)response.StatusCode, bytes.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(bytes));
    }
    object Request(Guid operation, long expectedVersion, Guid expectedBase, Guid target, Guid? declaration = null, long? sourceVersion = null) =>
        new { version = 1, operation, expectedVersion, expectedInventory = inventory, expectedBase, target, declaration, sourceVersion };

    var page = (await Call()).Data;
    var offered = page.GetProperty("choices").EnumerateArray().ToArray();
    Check(offered.Length == 1 && offered[0].GetProperty("generation").GetGuid() == alternate &&
        page.GetProperty("roleBindings").GetArrayLength() > 0 &&
        page.GetProperty("eligibleModels").GetArrayLength() == 2 &&
        offered[0].GetProperty("fallback").GetProperty("policy").GetString() == "enrolled-predecessor" &&
        !page.GetRawText().Contains(first.Endpoint.AbsoluteUri) && !page.GetRawText().Contains(task.ToString("D")),
        "projection exposes only the approved routing delta and omits recipients' private details");
    var declared = Guid.NewGuid();
    var declaration = Request(declared, 0, primary, alternate);
    Check((await Call(credential: "provider-only")).Status == 401 && (await Call("/declare", declaration, "read-only")).Status == 401,
        "provider and routing-read scopes grant no routing mutation");
    SetGrants(false);
    Check((await Call("/declare", declaration)).Status == 403, "routing credentials also need a current management grant");
    SetGrants(true);
    Check((await Call("/declare", Request(Guid.NewGuid(), 0, primary, changedPredecessor))).Status == 409 &&
        (await Call("/declare", new { version = 1, paidFallback = true, endpoint = "outside" })).Status == 400,
        "routing authority cannot change an enrolled fallback predecessor, spending or endpoint");
    Check((await Call("/declare", declaration)).Status == 201 && (await Call("/declare", declaration)).Status == 200,
        "declare records exact consent once and replays identically");
    Check((await Call("/activate", Request(Guid.NewGuid(), 1, primary, alternate, Guid.NewGuid(), 1))).Status == 409 &&
        (await Call("/activate", Request(Guid.NewGuid(), 0, primary, alternate, declared, 1))).Status == 409,
        "substituted consent and stale ledger versions cannot activate");
    using var cliTransport = new HttpClient(new Relay(http));
    var output = new StringWriter();
    var cli = new EngineerClient(cliTransport, new Uri("https://management.invalid/"), output);
    cli.SignIn("operator");
    Check(await cli.ExecuteAsync(["platform", "routing", "activate", Guid.NewGuid().ToString("D"), "1", inventory,
        primary.ToString("D"), alternate.ToString("D"), declared.ToString("D"), "1"], true, true) == 0 &&
        JsonSerializer.Deserialize<JsonElement>(output.ToString()).GetProperty("data").GetProperty("generationVersion").GetInt64() == 2,
        "CLI activates the same declared routing profile without workspace selection");
    Check(Chooses(startup, authority, ranked) == first.Route.ProviderId &&
        (await Call()).Data.GetProperty("selectedGeneration").GetGuid() == alternate, "activation leaves running routing intact until restart");
    var running = await Boot();
    Check(running.LoadedVersion == 2 && Chooses(running, authority, ranked) == second.Route.ProviderId &&
        Chooses(running, authority, generated, "author") == second.Route.ProviderId &&
        Chooses(running, authority, generated, "review") == first.Route.ProviderId,
        "restarted stock resolver applies the preferred route and exact new agent bindings");
    var foundFallback = running.Running.ResolveRoutingChoice(authority, WorkflowMode.Analyze, fallback, null, DateTimeOffset.UtcNow);
    Check(foundFallback?.Grant.FallbackFrom == ranked && foundFallback.Grant.AllowPaidFallback == false &&
        Chooses(running, authority with { Requester = Guid.NewGuid() }, ranked) == null,
        "current-run authority remains enforced and the fallback stays bound to its original predecessor and funding");
    var restore = Guid.NewGuid();
    Check((await Call("/declare", Request(restore, 2, alternate, primary))).Status == 201 &&
        (await Call("/activate", Request(Guid.NewGuid(), 3, alternate, primary, restore, 3))).Status == 201 &&
        Chooses(await Boot(), authority, ranked) == first.Route.ProviderId,
        "a new authorized reverse selection restores the prior stock routing choice after restart");
    epoch = false;
    Check((await Call()).Status == 401, "withdrawn credential epoch denies routing administration");
}
finally
{
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    root.Delete(recursive: true);
}
Console.WriteLine($"Engineering routing checks: {passed} passed, 0 failed, 0 skipped.");

string Catalog(Guid generation) => Path.Combine(root.FullName, generation.ToString("N") + ".json");
string Write(string path, object value)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(value, web);
    File.WriteAllBytes(path, bytes);
    return Convert.ToHexStringLower(SHA256.HashData(bytes));
}
void SetGrants(bool manage)
{
    string[] names = manage ? [InstallationManagementApi.RoutingRead, InstallationManagementApi.RoutingManage] : [InstallationManagementApi.RoutingRead];
    var seal = Write(grants + ".new", new { version = 1, deployment, grants = names.Select(operation => new { principal = actor, operation }) });
    File.Move(grants + ".new", grants, overwrite: true);
    grantsVersion = InstallationGrantActivation.Activate(grants, deployment, grantsVersion, seal).ToString("D");
}
void Check(bool accepted, string name)
{
    if (!accepted) throw new InvalidDataException(name);
    passed++;
    Console.WriteLine("PASS " + name);
}

sealed class FixtureIdentity(Guid actor) : IApiIdentityLinks, IApiIssuerAdapter
{
    public string Issuer => "routing-fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuer == Issuer && subject == "user" ? new(actor, ApiIdentityKind.User) : null;
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return bearer switch
        {
            "operator" => new(Issuer, "user", "management", [InstallationManagementApi.RoutingReadScope, InstallationManagementApi.RoutingManageScope],
                now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical),
            "read-only" => new(Issuer, "user", "management", [InstallationManagementApi.RoutingReadScope],
                now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical),
            "provider-only" => new(Issuer, "user", "management", ["platform:providers:registration:manage"],
                now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical),
            _ => null
        };
    }
}

sealed class FixtureStore : IGovernanceDecisionJournal, IEngineeringRoutingChangeStore
{
    private readonly List<EngineeringGenerationEvent> events = [];
    private readonly Dictionary<Guid, string> seals = [];
    private readonly object gate = new();

    private EngineeringGenerationState State() => new(events.Count,
        events.LastOrDefault(item => item.Action == InstallationControlAction.Activate), events.LastOrDefault(), []);
    public Task<EngineeringGenerationState> ReadEngineeringGenerationsAsync(Guid deployment, CancellationToken token)
    {
        lock (gate) return Task.FromResult(State());
    }
    public Task<(int Status, EngineeringGenerationEvent? Event)> ChangeEngineeringGenerationAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command, Func<bool> current,
        CancellationToken token) => throw new InvalidOperationException("Expected dedicated routing consent.");
    public Task<(int Status, EngineeringGenerationEvent? Event)> ChangeEngineeringRoutingAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command,
        EngineeringRoutingConsent consent, Func<bool> current, CancellationToken token)
    {
        lock (gate)
        {
            if (!current()) return Task.FromResult<(int, EngineeringGenerationEvent?)>((403, null));
            var prior = events.SingleOrDefault(e => e.Operation == command.Operation);
            var source = events.SingleOrDefault(e => e.Version == command.SourceVersion);
            if (prior != null && seals.GetValueOrDefault(prior.Operation) != consent.RequestDigest ||
                prior == null && consent.DeclarationDigest != null &&
                (source == null || seals.GetValueOrDefault(source.Operation) != consent.DeclarationDigest))
                return Task.FromResult<(int, EngineeringGenerationEvent?)>((409, null));
            var result = inventory.Decide(State(), prior, source, actor, command);
            if (result is { Status: 201, Event: { } accepted })
            {
                events.Add(accepted);
                seals.Add(accepted.Operation, consent.RequestDigest);
            }
            return Task.FromResult(result);
        }
    }
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token) =>
        Task.CompletedTask;
}
