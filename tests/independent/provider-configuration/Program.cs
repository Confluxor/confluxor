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

var root = Directory.CreateTempSubdirectory("provider-configuration-");
var deployment = Guid.NewGuid();
var actor = Guid.NewGuid();
var primary = Guid.NewGuid();
var alternate = Guid.NewGuid();
var manifest = Path.Combine(root.FullName, "inventory.json");
var grants = Path.Combine(root.FullName, "grants.json");
var prior = InstallationGrantActivation.First;
var store = new Store();
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
const string prefix = "/api/v1/platform/provider-configuration";
var passed = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidDataException(name);
    passed++;
    Console.WriteLine("PASS " + name);
}
static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
string Catalog(Guid generation) => Path.Combine(root.FullName, generation.ToString("N") + ".json");
string Write(string path, object data)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(data, web);
    File.WriteAllBytes(path, bytes);
    return Digest(bytes);
}
void Grant(bool configure, bool mutate = true)
{
    var names = new List<string> { "installation.providers.read", "installation.engineering.read" };
    if (mutate) names.AddRange(["installation.engineering.stage", "installation.engineering.activate", "installation.engineering.rollback"]);
    if (configure) names.Add("installation.providers.configure");
    var digest = Write(grants + ".new", new { version = 1, deployment, grants = names.Select(operation => new { principal = actor, operation }) });
    File.Move(grants + ".new", grants, overwrite: true);
    prior = InstallationGrantActivation.Activate(grants, deployment, prior, digest).ToString("D");
}

try
{
    var qualification = QualifiedGatewayFixture.Write(Path.Combine(root.FullName, "signed"), DateTimeOffset.UtcNow, provider: "fixture:qualified/route",
        change: value => value["modelRevision"] = "exact-model-v2");
    var gateway = QualifiedGateway.Load(qualification.Evidence, qualification.PublicKey);
    var baseCatalog = new StockEngineeringSettings(2, "subscription-first", Guid.NewGuid(), Guid.NewGuid(), "private-container",
        "private-repository", root.CreateSubdirectory("mirror").FullName, Environment.ProcessPath!,
        new string('b', 40), ["src/a.cs"], [], [], root.CreateSubdirectory("output").FullName);
    var grant = new EngineeringRunGrant(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "authorized-source", "Analyze",
        gateway.Route.ProviderId, gateway.Route.Model, gateway.Funding.ToString(), gateway.Recipient, gateway.EvidenceDigest,
        gateway.MaximumUsd, gateway.ExpiresAt);
    var selectedFallback = grant with { Run = Guid.NewGuid(), FallbackFrom = grant.Run,
        AllowPaidFallback = MonetaryExecutionPolicy.IsMonetary(gateway.Funding) };
    var enrolled = baseCatalog with { Profile = StockEngineeringCatalog.QualifiedProfile,
        Gateways = new([qualification.Evidence], [grant, selectedFallback])
        { Routing = new("explicit-fixture", RoutePriority.Provider, gateway.Route.ProviderId) } };
    var firstRevision = Write(Catalog(primary), baseCatalog);
    var secondRevision = Write(Catalog(alternate), enrolled);
    var inventory = Write(manifest, new { version = 1, deployment, @default = primary,
        generations = new[] { new { id = primary, revision = firstRevision }, new { id = alternate, revision = secondRevision } } });

    Task<EngineeringGenerations> Restart() => EngineeringGenerations.Load(manifest, inventory, deployment, Catalog(primary),
        new NoScheduling(), store, false, qualification.PublicKey, null, null, stop.Token);
    var running = await Restart();
    var originalRegistry = new ProviderRegistry();
    await using var disposeOriginal = originalRegistry;
    running.Running.Register(originalRegistry);
    Check(originalRegistry.ListRegistered().All(route => !route.Enabled) && running.RunningGeneration == primary,
        "initial stock startup has no enabled inference provider");
    Grant(true);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", grants);
    var issuer = new Issuer(actor);
    var identity = new ManagementIdentity(new(issuer, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical),
        TimeProvider.System), [issuer], "management");
    var config = ManagementOperationalConfiguration.Read(key => key switch
    {
        "ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID" => deployment.ToString("D"),
        "ORCHESTRIX_MANAGEMENT_DISPATCH" => "disabled",
        _ => null,
    });
    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(options => { options.Limits.MaxRequestBodySize = 0; options.Listen(IPAddress.Loopback, 0); });
    await using var app = builder.Build();
    InstallationManagementApi.MapWithGenerations(app, identity, store, config, null, _ => Task.FromResult(true),
        _ => CryptoEvidence.VerifiedClassical, originalRegistry, running.Running.ConfiguredModel, running);
    await app.StartAsync(stop.Token);
    var local = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = local };
    async Task<(int Code, JsonElement? Body)> Request(string path = "", object? body = null, string bearer = "operator")
    {
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, prefix + path);
        request.Headers.Authorization = new("Bearer", bearer);
        if (body != null)
        {
            request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
            request.Content.Headers.ContentType = new("application/json");
        }
        using var response = await http.SendAsync(request, stop.Token);
        var bytes = await response.Content.ReadAsByteArrayAsync(stop.Token);
        return ((int)response.StatusCode, bytes.Length == 0 ? null : JsonSerializer.Deserialize<JsonElement>(bytes));
    }
    object Plan(Guid target, long expectedVersion = 0) => new { version = 1, expectedInventory = inventory, expectedVersion, generation = target };
    object Stage(Guid id, string seal) => new { version = 1, operation = id, expectedInventory = inventory,
        expectedVersion = 0, generation = alternate, planDigest = seal };
    object Transition(Guid id, long expectedVersion, long sourceVersion) => new { version = 1, operation = id, expectedInventory = inventory,
        expectedVersion, sourceVersion, generation = (Guid?)null };
    var first = await Request();
    var profiles = first.Body!.Value.GetProperty("generations").EnumerateArray().ToArray();
    var qualified = profiles.Single(item => item.GetProperty("generation").GetGuid() == alternate);
    var model = qualified.GetProperty("providers").EnumerateArray().Single();
    Check(first.Code == 200 && model.GetProperty("model").GetString() == gateway.Route.Model &&
        model.GetProperty("provider").GetString() == "fixture:qualified/route" &&
        model.GetProperty("modelRevision").GetString() == "exact-model-v2" &&
        !first.Body.Value.GetProperty("dispatchEnabled").GetBoolean() &&
        model.GetProperty("outputTokens").GetInt32() == gateway.OutputTokens &&
        model.GetProperty("evidenceRevision").GetString() == gateway.EvidenceDigest.ToLowerInvariant() &&
        qualified.GetProperty("hasEnrolledFallback").GetBoolean(), "projection reports approved model evidence, capability bound and fallback presence");
    var response = first.Body.Value.GetRawText();
    Check(!response.Contains(root.FullName) && !response.Contains(gateway.Endpoint.AbsoluteUri) && !response.Contains("private-repository"),
        "disclosure excludes filesystem, endpoint and workspace input");
    Check((await Request(bearer: "read-only")).Code == 401 && (await Request("/plan", Plan(Guid.NewGuid()))).Code == 422 &&
        (await Request("/plan", new { version = 1, endpoint = "unknown-origin" })).Code == 400,
        "ordinary provider read, unenrolled generation and arbitrary endpoint cannot enter lifecycle");
    Grant(false);
    Check((await Request()).Code == 403, "engineering authority does not imply purpose-specific provider configuration");
    Grant(true, mutate: false);
    var planned = await Request("/plan", Plan(alternate));
    var seal = planned.Body!.Value.GetProperty("planDigest").GetString()!;
    var operation = Guid.NewGuid();
    Check(planned.Code == 200 && store.Events.Count == 0 &&
        (await Request("/stage", Stage(operation, seal))).Code == 403, "plan has no effect and stage requires the engineering stage grant");
    Grant(true);
    Check((await Request("/stage", Stage(operation, new string('0', 64)))).Code == 409, "stage refuses a changed plan digest");
    var evidence = File.ReadAllBytes(qualification.Evidence);
    File.WriteAllText(qualification.Evidence, "{}");
    Check((await Request("/stage", Stage(operation, seal))).Code == 422 && store.Events.Count == 0, "evidence drift cannot stage a new registration");
    using (var oldRoute = new HttpRequestMessage(HttpMethod.Post, "/api/v1/platform/engineering/stage"))
    {
        oldRoute.Headers.Authorization = new("Bearer", "operator");
        oldRoute.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new { version = 1, operation,
            expectedInventory = inventory, expectedVersion = 0, generation = alternate, sourceVersion = 0 }));
        oldRoute.Content.Headers.ContentType = new("application/json");
        using var oldResponse = await http.SendAsync(oldRoute, stop.Token);
        Check((int)oldResponse.StatusCode == 422 && store.Events.Count == 0, "shared engineering ledger route cannot bypass stale qualification");
    }
    File.WriteAllBytes(qualification.Evidence, evidence);
    Check((await Request("/stage", Stage(operation, seal))).Code == 201 &&
        (await Request("/stage", Stage(operation, seal))).Code == 200 && store.Events.Count == 1,
        "plan stages the same generation once and replays the exact command");
    File.WriteAllText(qualification.Evidence, "{}");
    Check((await Request("/stage", Stage(operation, seal))).Code == 200 &&
        (await Request("/activate", Transition(Guid.NewGuid(), 1, 1))).Code == 422 && store.Events.Count == 1,
        "withdrawn evidence preserves prior receipt replay and prevents new selection");
    File.WriteAllBytes(qualification.Evidence, evidence);
    Check((await Request("/activate", Transition(Guid.NewGuid(), 0, 1))).Code == 409, "stale version cannot activate");
    using var cliHttp = new HttpClient(new Relay(http));
    var cliOutput = new StringWriter();
    var cli = new EngineerClient(cliHttp, new Uri("https://management.invalid/"), cliOutput);
    cli.SignIn("operator");
    var activation = Guid.NewGuid();
    Check(await cli.ExecuteAsync(["platform", "provider-config", "activate", activation.ToString("D"),
        "1", inventory, "1"], true, true) == 0 && store.Events.Count == 2 && store.Events[1].Generation.Id == alternate,
        "headless CLI selects the same qualified staged configuration");
    var beforeRestart = (await Request()).Body!.Value;
    Check(beforeRestart.GetProperty("runningGeneration").GetGuid() == primary && beforeRestart.GetProperty("selected").GetProperty("generation").GetGuid() == alternate,
        "selection does not alter the active composition before restart");
    var rebooted = await Restart();
    await using var newRegistry = new ProviderRegistry();
    rebooted.Running.Register(newRegistry);
    Check(rebooted.LoadedVersion == 2 && newRegistry.ListRegistered().Any(record =>
        record.Enabled && record.Capabilities.ProviderId == gateway.Route.ProviderId) &&
        rebooted.Running.ConfiguredModel(gateway.Route.ProviderId) == gateway.Route.Model,
        "stock restart actually loads the selected signed provider and model into the running registry");
    Check((await Request("/rollback", Transition(Guid.NewGuid(), 2, 0))).Code == 201, "rollback appends the approved default");
    var restored = await Restart();
    await using var restoredRegistry = new ProviderRegistry();
    restored.Running.Register(restoredRegistry);
    Check(restored.LoadedVersion == 3 && restoredRegistry.ListRegistered().All(record => !record.Enabled &&
        record.Capabilities.ProviderId != gateway.Route.ProviderId), "stock restart after rollback removes the enrolled route");
    await app.StopAsync(stop.Token);
}
finally
{
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    root.Delete(recursive: true);
}
Console.WriteLine($"Provider configuration checks: {passed} passed, 0 failed, 0 skipped.");

sealed class Issuer(Guid actor) : IApiIdentityLinks, IApiIssuerAdapter
{
    public string IssuerName => "provider-fixture";
    string IApiIssuerAdapter.Issuer => IssuerName;
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == IssuerName && subject == "user" ? new(actor, ApiIdentityKind.User) : null;
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return bearer switch
        {
            "operator" => new(IssuerName, "user", "management", ["platform:providers:read", "platform:providers:configure",
                "platform:engineering:read", "platform:engineering:stage", "platform:engineering:activate", "platform:engineering:rollback"],
                now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical),
            "read-only" => new(IssuerName, "user", "management", ["platform:providers:read"],
                now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical),
            _ => null
        };
    }
}

sealed class Store : IGovernanceDecisionJournal, IEngineeringGenerationStore
{
    private readonly object gate = new();
    public List<EngineeringGenerationEvent> Events { get; } = [];
    private EngineeringGenerationState State()
    {
        var selected = Events.LastOrDefault(e => e.Action != InstallationControlAction.Stage);
        return new(Events.Count, selected, Events.LastOrDefault(), selected == null ? [] :
            [.. Events.Where(e => e.Action != InstallationControlAction.Stage && e.Version < selected.Version)]);
    }
    public Task<EngineeringGenerationState> ReadEngineeringGenerationsAsync(Guid deployment, CancellationToken token)
    {
        lock (gate) return Task.FromResult(State());
    }
    public Task<(int Status, EngineeringGenerationEvent? Event)> ChangeEngineeringGenerationAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command, Func<bool> current, CancellationToken token)
    {
        lock (gate)
        {
            if (!current()) return Task.FromResult<(int, EngineeringGenerationEvent?)>((403, null));
            var result = inventory.Decide(State(), Events.SingleOrDefault(e => e.Operation == command.Operation),
                Events.SingleOrDefault(e => e.Version == command.SourceVersion), actor, command);
            if (result is { Status: 201, Event: { } accepted }) Events.Add(accepted);
            return Task.FromResult(result);
        }
    }
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token) => Task.CompletedTask;
}

sealed class NoScheduling : IAtomicSchedulingStorage
{
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default) =>
        throw new InvalidOperationException("Unexpected execution effect");
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) =>
        throw new InvalidOperationException("Unexpected scheduling read");
}

sealed class Relay(HttpClient http) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var forwarded = new HttpRequestMessage(request.Method, new Uri(http.BaseAddress!, request.RequestUri!.PathAndQuery));
        forwarded.Headers.Authorization = request.Headers.Authorization;
        if (request.Content != null)
        {
            forwarded.Content = new ByteArrayContent(await request.Content.ReadAsByteArrayAsync(token));
            forwarded.Content.Headers.ContentType = request.Content.Headers.ContentType;
        }
        return await http.SendAsync(forwarded, token);
    }
}

// Required by the shared signed gateway fixture source.
sealed class FixtureClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
