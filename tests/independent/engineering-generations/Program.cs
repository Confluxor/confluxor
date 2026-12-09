using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Worker.Workflows;
using Orchestrix.Worker.Inference;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Workflows;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;
using Orchestrix.Worker.Management;

int count = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new InvalidDataException(message);
    Console.WriteLine("PASS " + message);
    count++;
}
var root = Directory.CreateTempSubdirectory("engineering-generation-");
var deployment = Guid.NewGuid(); var actor = Guid.NewGuid();
var grants = Path.Combine(root.FullName, "grants.json");
var store = new Store();
ManagementOperationalConfiguration Baseline() => ManagementOperationalConfiguration.Read(k => k switch
{
    "ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID" => deployment.ToString("D"),
    "ORCHESTRIX_MANAGEMENT_DISABLED_PROVIDERS" => "external",
    _ => null
});
var baseline = Baseline();
var first = Guid.NewGuid(); var second = Guid.NewGuid();
var mirror = root.CreateSubdirectory("mirror"); var output = root.CreateSubdirectory("output");
var stock = new StockEngineeringSettings(2, "offline-rehearsal", Guid.NewGuid(), Guid.NewGuid(), "private-container",
    "private-repo", mirror.FullName, Environment.ProcessPath!, new string('b', 40), ["src/a.cs"], [], [], output.FullName);
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
string StockFile(Guid id) => Path.Combine(root.FullName, id.ToString("N") + ".json");
string Put(Guid id, StockEngineeringSettings value)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(value, options);
    File.WriteAllBytes(StockFile(id), bytes);
    return Convert.ToHexStringLower(SHA256.HashData(bytes));
}
var a = Put(first, stock);
var b = Put(second, stock with { Profile = "subscription-first" });
var list = Path.Combine(root.FullName, "inventory.json");
string Inventory(string digest)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 1,
        deployment,
        @default = first,
        generations = new[] { new { id = first, revision = a }, new { id = second, revision = digest } }
    });
    File.WriteAllBytes(list, bytes);
    return Convert.ToHexStringLower(SHA256.HashData(bytes));
}
var revision = Inventory(b);
Task<EngineeringGenerations> Start(bool rehearsal = true, string? pin = null) => EngineeringGenerations.Load(list, pin ?? revision,
    deployment, StockFile(first), new NoScheduling(), store, rehearsal, null, null, null, default);
async Task Refused(Func<Task> command, string name)
{
    try { await command(); } catch (InvalidDataException) { Check(true, name); return; }
    throw new InvalidOperationException(name);
}
using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
try
{
    var activeReceipt = InstallationGrantActivation.First;
    void Grant(bool allow)
    {
        var operations = allow ? new[] { "read", "stage", "activate", "rollback" } : ["read"];
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment, grants = operations.Select(s => new { principal = actor, operation = "installation.engineering." + s }) });
        File.WriteAllBytes(grants + ".next", bytes);
        File.Move(grants + ".next", grants, true);
        activeReceipt = InstallationGrantActivation.Activate(grants, deployment, activeReceipt,
            Convert.ToHexStringLower(SHA256.HashData(bytes))).ToString("D");
    }
    Grant(true);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", grants);
    var identity = new ManagementIdentity(new(new Links(actor), new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical),
        TimeProvider.System), [new IssuerAdapter()], "management");
    await Refused(() => Start(false), "offline generation refused against production database");
    await Refused(() => Start(pin: new string('0', 64)), "unapproved inventory refused");
    var configured = await Start();
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.Logging.ClearProviders();
    builder.WebHost.UseKestrel(o => { o.Limits.MaxRequestBodySize = 0; o.Listen(IPAddress.Loopback, 0); });
    await using var app = builder.Build();
    InstallationManagementApi.MapWithGenerations(app, identity, store, baseline, null, _ => Task.FromResult(true), _ => CryptoEvidence.VerifiedClassical, null, _ => null, configured);
    using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    Console.WriteLine("Engineering generation fixture: starting HTTP server");
    await app.StartAsync(startup.Token);
    Console.WriteLine("Engineering generation fixture: server started");
    client.Timeout = TimeSpan.FromSeconds(10);
    client.BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
    client.DefaultRequestHeaders.Authorization = new("Bearer", "admin");
    var prefix = "/api/v1/platform/engineering/";
    async Task<JsonElement> Read() => (await client.GetFromJsonAsync<JsonElement>(prefix + "generations"));
    object Body(Guid id, long expected, long source, Guid? generation, string? inventory = null) =>
        new { version = 1, operation = id, expectedVersion = expected, expectedInventory = inventory ?? revision, sourceVersion = source, generation };
    async Task<(int Code, JsonElement? Event)> Post(string action, object data)
    {
        using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(data));
        content.Headers.ContentType = new("application/json");
        using var reply = await client.PostAsync(prefix + action, content);
        var bytes = await reply.Content.ReadAsByteArrayAsync();
        if (!reply.IsSuccessStatusCode && bytes.Length != 0) throw new InvalidDataException("Denied configuration details leaked.");
        return ((int)reply.StatusCode, bytes.Length == 0 ? null : JsonSerializer.Deserialize<JsonElement>(bytes));
    }
    var state = await Read();
    Check(state.GetProperty("owner").GetString() == "managed" && state.GetProperty("runningGeneration").GetGuid() == first &&
        state.GetProperty("inventory").GetString() == revision, "default approved generation and inventory disclosed");
    var views = state.GetProperty("generations").EnumerateArray().ToArray();
    Check(views.Length == 2 && views[0].GetProperty("providers")[0].GetProperty("enabled").GetBoolean() &&
        !views[1].GetProperty("providers")[0].GetProperty("enabled").GetBoolean(), "disabled unqualified provider remains disabled across selection");
    Check(!state.GetRawText().Contains(root.FullName) && !state.GetRawText().Contains(stock.Repository) &&
        !state.GetRawText().Contains(stock.Container), "configuration projection omits private paths and workspace metadata");
    Check((await Post("stage", Body(Guid.NewGuid(), 0, 0, Guid.NewGuid()))).Code == 422, "unapproved generation rejected");
    var operation = Guid.NewGuid(); var stage = Body(operation, 0, 0, second);
    bool held = false;
    store.BeforeAppend = () =>
    {
        try { using var writer = InstallationGrantActivation.Hold(grants, writer: true); }
        catch (IOException) { held = true; return; }
        throw new InvalidDataException("Grant writer entered configuration effect.");
    };
    Check((await Post("stage", stage)).Code == 201 && held, "stage appends under active grant lease");
    Check((await Post("stage", stage)).Code == 200 && store.Events.Count == 1, "exact retry replays one event");
    Check((await Post("stage", Body(operation, 0, 0, first))).Code == 409, "operation cannot switch generation");
    Check((await Post("activate", Body(Guid.NewGuid(), 0, 1, null))).Code == 409, "stale CAS refuses activation");
    var active = await Post("activate", Body(Guid.NewGuid(), 1, 1, null));
    Check(active.Code == 201 && active.Event!.Value.GetProperty("actor").GetGuid() == actor, "activation selects exact staged generation and actor");
    var pending = await Read();
    Check(pending.GetProperty("selected").GetProperty("generation").GetGuid() == second &&
        pending.GetProperty("runningGeneration").GetGuid() == first, "selected and running generations independently visible");
    var reboot = await Start();
    Check(reboot.RunningGeneration == second && !reboot.Running.IsOfflineRehearsal && reboot.LoadedVersion == 2 &&
        reboot.Running.UnavailableReasons.Length > 0, "restart selects actual stock catalog and retains unqualified-route denial");
    var rollback = await Post("rollback", Body(Guid.NewGuid(), 2, 0, null));
    Check(rollback.Code == 201 && (await Start()).Running.IsOfflineRehearsal, "rollback restarts from the approved operational baseline");
    var activeHistory = (await Read()).GetProperty("rollbackVersions").EnumerateArray().Select(v => v.GetInt64()).ToArray();
    Check(activeHistory.SequenceEqual([2L, 0L]), "only previously selected versions offered for rollback");
    store.Events[1] = store.Events[1] with { Generation = new(Guid.NewGuid(), new string('e', 64)) };
    var retiredHistory = (await Read()).GetProperty("rollbackVersions").EnumerateArray().Select(v => v.GetInt64()).ToArray();
    Check(retiredHistory.SequenceEqual([0L]) && (await Post("rollback", Body(Guid.NewGuid(), 3, 2, null))).Code == 409,
        "retired generation omitted from rollback choices and cannot be restored");
    store.Events[1] = store.Events[1] with { Generation = new(second, b) };
    var latest = store.Events[^1];
    store.Events[^1] = latest with { Inventory = new string('1', 64) };
    Check((await client.GetAsync(prefix + "generations")).StatusCode == HttpStatusCode.Conflict &&
        (await Post("stage", Body(Guid.NewGuid(), 3, 0, first))).Code == 409, "outdated host refuses inventory view and mutation");
    store.Events[^1] = latest;
    Grant(false);
    Check((await Post("stage", Body(Guid.NewGuid(), 3, 0, second))).Code == 403 && store.Events.Count == 3, "withdrawn grant denies mutation");
    Grant(true);
    store.Offline = true;
    Check((await Post("stage", Body(Guid.NewGuid(), 3, 0, second))).Code == 503 && store.Events.Count == 3, "unavailable journal prevents mutation");
    store.Offline = false;
    var original = File.ReadAllBytes(StockFile(second));
    File.AppendAllText(StockFile(second), " ");
    Check((await client.GetAsync(prefix + "generations")).StatusCode == HttpStatusCode.Conflict, "stale approved inventory is not disclosed as actionable");
    Check((await Post("stage", Body(Guid.NewGuid(), 3, 0, second))).Code == 409, "changed deployment leaf cannot be selected");
    await Refused(() => Start(), "changed approved leaf prevents startup");
    File.WriteAllBytes(StockFile(second), original);
    var signed = QualifiedGatewayFixture.Write(Path.Combine(root.FullName, "signed"), DateTimeOffset.UtcNow);
    var qualified = QualifiedGateway.Load(signed.Evidence, signed.PublicKey, TimeProvider.System);
    var grant = new EngineeringRunGrant(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "selected-task", "Analyze",
        qualified.Route.ProviderId, qualified.Route.Model, qualified.Funding.ToString(), qualified.Recipient, qualified.EvidenceDigest,
        qualified.MaximumUsd, qualified.ExpiresAt);
    var routing = new EngineeringRoutePreference("operator-v1", RoutePriority.Provider, qualified.Route.ProviderId);
    var routed = stock with
    {
        Profile = StockEngineeringCatalog.QualifiedProfile,
        Gateways = new EngineeringGatewaySettings([signed.Evidence], [grant]) { Routing = routing }
    };
    var qualifiedDigest = Put(second, routed);
    var nextRevision = Inventory(qualifiedDigest);
    store.Events.Clear();
    store.Events.Add(new(1, Guid.NewGuid(), actor, InstallationControlAction.Activate, 0, nextRevision, new(second, qualifiedDigest)));
    var qualifiedRead = await EngineeringGenerations.Load(list, nextRevision, deployment, StockFile(first), new NoScheduling(), store, true, signed.PublicKey, null, null, default);
    await Refused(() => EngineeringGenerations.Load(list, nextRevision, deployment, StockFile(first), new NoScheduling(), store, true, signed.PublicKey, null, null,
        default, syntheticPublisher: true), "remote inference catalog incompatible with synthetic publisher at enrollment");
    var projected = qualifiedRead.Views.Single(v => v.Generation == second);
    Check(qualifiedRead.Running.ConfiguredModel(qualified.Route.ProviderId) == qualified.Route.Model && projected.Providers.Single().Enabled &&
        projected.Routing == "Provider" && projected.Providers.Single().Model == qualified.Route.Model, "approved signed provider/model and exact routing configure actual stock catalog");
    var malformed = Put(second, routed with { Gateways = new([signed.Evidence], [grant with { MaximumRunUsd = grant.MaximumRunUsd + 1 }]) });
    var invalidInventory = Inventory(malformed); store.Events.Clear();
    await Refused(() => EngineeringGenerations.Load(list, invalidInventory, deployment, StockFile(first), new NoScheduling(), store, true, signed.PublicKey, null, null, default),
        "operator generation cannot bypass actual stock financial grant validation");
    var cross = Put(second, stock with { Workspace = Guid.NewGuid() });
    revision = Inventory(cross); store.Events.Clear();
    await Refused(() => Start(), "installation selection cannot switch workspace authority");
    await app.StopAsync();
    Console.WriteLine($"Engineering generation checks: {count} passed, 0 failed, 0 skipped.");
}
finally { Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", null); root.Delete(true); }

sealed class Links(Guid actor) : IApiIdentityLinks
{
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == "fixture" && subject == "operator" ? new(actor, ApiIdentityKind.User) : null;
}
sealed class IssuerAdapter : IApiIssuerAdapter
{
    public string Issuer => "fixture";
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return bearer == "admin" ? new(Issuer, "operator", "management", ["platform:engineering:read","platform:engineering:stage",
            "platform:engineering:activate","platform:engineering:rollback"], now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical) : null;
    }
}
sealed class Store : IGovernanceDecisionJournal, IEngineeringGenerationStore
{
    public List<EngineeringGenerationEvent> Events { get; } = [];
    public bool Offline { get; set; }
    public Action? BeforeAppend { get; set; }
    private readonly object gate = new();
    private EngineeringGenerationState State()
    {
        var selected = Events.LastOrDefault(e => e.Action != InstallationControlAction.Stage);
        return new(Events.Count, selected, Events.LastOrDefault(), selected == null ? [] :
            [.. Events.Where(e => e.Action != InstallationControlAction.Stage && e.Version < selected.Version).OrderByDescending(e => e.Version)]);
    }
    public Task<EngineeringGenerationState> ReadEngineeringGenerationsAsync(Guid deployment, CancellationToken token) { lock (gate) return Task.FromResult(State()); }
    public Task<(int Status, EngineeringGenerationEvent? Event)> ChangeEngineeringGenerationAsync(Guid deployment, Guid actor, string grantRevision,
        EngineeringGenerationInventory baseline, EngineeringGenerationCommand cmd, Func<bool> current, CancellationToken token)
    {
        lock (gate)
        {
            if (!current()) return Task.FromResult<(int, EngineeringGenerationEvent?)>((403, null));
            var result = baseline.Decide(State(), Events.SingleOrDefault(e => e.Operation == cmd.Operation),
                Events.SingleOrDefault(e => e.Version == cmd.SourceVersion), actor, cmd);
            if (result is { Status: 201, Event: { } value }) { BeforeAppend?.Invoke(); Events.Add(value); }
            return Task.FromResult(result);
        }
    }
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token) =>
        Offline ? throw new IOException("Synthetic outage") : Task.CompletedTask;
}

sealed class NoScheduling : IAtomicSchedulingStorage
{
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Unexpected effect");
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("Unexpected scheduling read");
}

sealed class FixtureClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
