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
var root = Directory.CreateTempSubdirectory("managed-stop-policy-");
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
var revision = baseline.PolicyDigest();
using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
try
{
    var activeReceipt = InstallationGrantActivation.First;
    void Grant(bool allow)
    {
        var operations = allow ? new[] { "read", "stage", "activate", "rollback" } : ["read"];
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment, grants = operations.Select(s => new { principal = actor, operation = "installation.configuration." + s }) });
        File.WriteAllBytes(grants + ".next", bytes);
        File.Move(grants + ".next", grants, true);
        activeReceipt = InstallationGrantActivation.Activate(grants, deployment, activeReceipt,
            Convert.ToHexStringLower(SHA256.HashData(bytes))).ToString("D");
    }
    Grant(true);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", grants);
    var identity = new ManagementIdentity(new(new Links(actor), new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical),
        TimeProvider.System), [new IssuerAdapter()], "management");
    var running = await baseline.AtStartup("managed", store, default);
    Console.WriteLine("Managed stop fixture: composing HTTP server");
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.Logging.ClearProviders();
    builder.WebHost.UseKestrel(o => { o.Limits.MaxRequestBodySize = 0; o.Listen(IPAddress.Loopback, 0); });
    await using var app = builder.Build();
    InstallationManagementApi.Map(app, identity, store, running, null, _ => Task.FromResult(true), _ => CryptoEvidence.VerifiedClassical, null, _ => null);
    using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    Console.WriteLine("Managed stop fixture: starting HTTP server");
    await app.StartAsync(startup.Token);
    Console.WriteLine("Managed stop fixture: server started");
    client.Timeout = TimeSpan.FromSeconds(10);
    client.BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
    client.DefaultRequestHeaders.Authorization = new("Bearer", "admin");
    var prefix = "/api/v1/platform/configuration/";
    async Task<JsonElement> Read() => (await client.GetFromJsonAsync<JsonElement>(prefix + "lifecycle"));
    object Body(Guid id, long expected, long source, object? proposed, string? expectedBase = null) =>
        new { version = 1, operation = id, expectedVersion = expected, expectedBase = expectedBase ?? revision, sourceVersion = source, proposed };
    async Task<(int Code, JsonElement? Event)> Post(string action, object data)
    {
        using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(data));
        content.Headers.ContentType = new("application/json");
        using var reply = await client.PostAsync(prefix + action, content);
        var bytes = await reply.Content.ReadAsByteArrayAsync();
        if (!reply.IsSuccessStatusCode && bytes.Length != 0) throw new InvalidDataException("Denied configuration details leaked.");
        return ((int)reply.StatusCode, bytes.Length == 0 ? null : JsonSerializer.Deserialize<JsonElement>(bytes));
    }
    var stop = new { admissionEnabled = false, dispatchEnabled = false, publicationEnabled = false, disabledProviders = new[] { "external", "pause" } };
    var state = await Read();
    Check(state.GetProperty("owner").GetString() == "managed" && state.GetProperty("version").GetInt64() == 0 &&
        state.GetProperty("runningRevision").GetString() == revision, "empty managed state agrees with effective startup");
    var op = Guid.NewGuid();
    var stage = Body(op, 0, 0, stop);
    var protectedCommit = false;
    store.BeforeAppend = () =>
    {
        try { using var writer = InstallationGrantActivation.Hold(grants, writer: true); }
        catch (IOException) { protectedCommit = true; return; }
        throw new InvalidOperationException("A withdrawal writer entered the active configuration transaction.");
    };
    var first = await Post("stage", stage);
    store.BeforeAppend = null;
    Check(protectedCommit, "the current installation receipt is leased across configuration commit");
    Check(first is { Code: 201, Event: { } } && first.Event.Value.GetProperty("actor").GetGuid() == actor, "typed stage crosses default-zero Kestrel boundary and records actor");
    Check((await Post("stage", stage)).Code == 200 && store.Events.Count == 1, "exact retry recovers the same staged event");
    Check((await Post("stage", Body(op, 0, 0, new { admissionEnabled = true, dispatchEnabled = false, publicationEnabled = false, disabledProviders = Array.Empty<string>() }))).Code == 409, "operation identity cannot be reused with changed proposal");
    Check((await Post("stage", Body(Guid.NewGuid(), 1, 0, stop, new string('f', 64)))).Code == 409, "external policy CAS checked");
    Check((await Post("stage", Body(Guid.NewGuid(), 1, 0, new { admissionEnabled = true, dispatchEnabled = true, publicationEnabled = true, disabledProviders = Array.Empty<string>() }))).Code == 422, "external provider stop cannot be removed");
    Check((await Post("stage", Body(Guid.NewGuid(), 1, 0, new { admissionEnabled = true, dispatchEnabled = true, publicationEnabled = true, disabledProviders = new[] { "external", "external" } }))).Code == 400, "duplicate provider identifiers refused");
    var staged = await Read();
    Check(staged.GetProperty("selected").ValueKind == JsonValueKind.Null && staged.GetProperty("latest").GetProperty("version").GetInt64() == 1, "staging does not select or apply policy");
    var results = await Task.WhenAll(Post("activate", Body(Guid.NewGuid(), 1, 1, null)), Post("activate", Body(Guid.NewGuid(), 1, 1, null)));
    Check(results.Select(r => r.Code).Order().SequenceEqual([201, 409]) && store.Events.Count == 2, "concurrent activation CAS has one winner");
    var selected = await Read();
    Check(selected.GetProperty("loadedVersion").GetInt64() == 0 && selected.GetProperty("selected").GetProperty("version").GetInt64() == 2 &&
        running.AdmissionEnabled, "selection is visible before restart without fabricating an active process revision");
    var restarted = await baseline.AtStartup("managed", store, default);
    var controls = new EngineeringOperationalControls(); restarted.Apply(controls);
    Check(!controls.AdmissionEnabled && !controls.DispatchEnabled && !controls.PublicationEnabled && restarted.DisabledProviders.Contains("pause") &&
        restarted.DisabledProviders.Contains("external") && restarted.LoadedVersion == 2, "real startup controls apply selected stops and generation");
    Check((await Post("activate", Body(Guid.NewGuid(), 2, 2, null))).Code == 409, "selection cannot masquerade as staged source");
    Check((await Post("rollback", Body(Guid.NewGuid(), 2, 2, null))).Code == 409, "rollback requires an older selected policy or baseline");
    Check((await Post("rollback", Body(Guid.NewGuid(), 2, 0, null))).Code == 201, "rollback selects external baseline in an append-only revision");
    var rollback = await baseline.AtStartup("managed", store, default);
    Check(rollback.AdmissionEnabled && rollback.LoadedVersion == 3 && !controls.AdmissionEnabled, "rollback takes effect on fresh process while old stop stays monotonic");
    var rs = await Read();
    Check(rs.GetProperty("rollbackVersions").EnumerateArray().Select(x => x.GetInt64()).SequenceEqual([2L, 0L]), "rollback history holds previous activated generation and baseline");
    Check((await Post("rollback", Body(Guid.NewGuid(), 3, 2, null))).Code == 201, "older selected version can be restored");
    Grant(false);
    Check((await Post("stage", Body(Guid.NewGuid(), 4, 0, stop))).Code == 403 && store.Events.Count == 4, "withdrawn installation actor cannot append a policy");
    Grant(true);
    store.Offline = true;
    Check((await Post("stage", Body(Guid.NewGuid(), 4, 0, stop))).Code == 503 && store.Events.Count == 4, "unavailable journal refuses change");
    store.Offline = false;
    var external = await baseline.AtStartup("deployment", store, default);
    Check(external.ManagedBaseline == null && external.AdmissionEnabled, "deployment-owned startup ignores managed declarations");
    foreach (var lineage in new[] { PostgreSqlMigrationLineage.Legacy, PostgreSqlMigrationLineage.PortableV1 })
    {
        var catalog = MigrationCatalog.LoadEmbedded(lineage);
        var migration = catalog.Migrations.Single(m => m.Id == (lineage == PostgreSqlMigrationLineage.Legacy ? 22 : 1022));
        Check(migration.Checksum == "dedc079b7c6978ad863aaf8e35cb831d4d28edadf90c7b9c5698ae3035aa8799" &&
            migration.Sql.Contains("GRANT SELECT, INSERT"), "additive append-only migration " + lineage);
    }
    await app.StopAsync();
    Console.WriteLine($"Managed stop-policy checks: {count} passed, 0 failed, 0 skipped.");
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
        return bearer == "admin" ? new(Issuer, "operator", "management", ["platform:configuration:read","platform:configuration:stage",
            "platform:configuration:activate","platform:configuration:rollback"], now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical) : null;
    }
}
sealed class Store : IGovernanceDecisionJournal, IInstallationStopPolicyStore
{
    public List<InstallationControlEvent> Events { get; } = [];
    public bool Offline { get; set; }
    public Action? BeforeAppend { get; set; }
    private readonly object gate = new();
    private InstallationControlState State()
    {
        var selected = Events.LastOrDefault(e => e.Action != InstallationControlAction.Stage);
        return new(Events.Count, selected, Events.LastOrDefault())
        {
            RollbackVersions = selected == null ? [] :
            [.. Events.Where(e => e.Action != InstallationControlAction.Stage && e.Version < selected.Version).Select(e => e.Version).OrderDescending(), 0]
        };
    }
    public Task<InstallationControlState> ReadStopPolicyAsync(Guid deployment, CancellationToken token) { lock (gate) return Task.FromResult(State()); }
    public Task<(int Status, InstallationControlEvent? Event)> ChangeStopPolicyAsync(Guid deployment, Guid actor, string grantRevision,
        InstallationStopPolicy baseline, InstallationControlCommand cmd, Func<bool> current, CancellationToken token)
    {
        lock (gate)
        {
            if (!current()) return Task.FromResult<(int, InstallationControlEvent?)>((403, null));
            var result = InstallationStopPolicyTransitions.Decide(baseline, State(), Events.SingleOrDefault(e => e.Operation == cmd.Operation),
                Events.SingleOrDefault(e => e.Version == cmd.SourceVersion), actor, cmd);
            if (result is { Status: 201, Event: { } value }) { BeforeAppend?.Invoke(); Events.Add(value); }
            return Task.FromResult(result);
        }
    }
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token) =>
        Offline ? throw new IOException("Synthetic outage") : Task.CompletedTask;
}
