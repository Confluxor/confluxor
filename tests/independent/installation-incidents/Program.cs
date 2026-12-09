using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;
using Orchestrix.Worker.Management;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var ct = timeout.Token;
PostgreSqlConnectionSource? runtime = null;
PostgreSqlOrchestrationPersistence? raw = null;
if (args is ["native", var name, var portText] && int.TryParse(portText, out var port) &&
    port is >= 1024 and <= 65535 && Console.IsInputRedirected)
{
    var lineage = name switch
    {
        "portable" => PostgreSqlMigrationLineage.PortableV1,
        "legacy" => PostgreSqlMigrationLineage.Legacy,
        _ => throw new ArgumentException("Unsupported fixture lineage.")
    };
    var databaseIdentity = lineage == PostgreSqlMigrationLineage.Legacy ? PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
    var secret = Console.ReadLine() ?? throw new InvalidDataException("Missing disposable fixture input.");
    PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) =>
        new(new PostgreSqlConnectionOptions(purpose, PostgreSqlTlsMode.DisableOnLoopback, databaseIdentity, lineage)
        {
            Host = "127.0.0.1", Port = port, Database = databaseIdentity.Test.Database,
            Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? databaseIdentity.Test.Migrator : databaseIdentity.Test.Runtime
        }, secret);
    await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration))
    {
        var report = await new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage)).RunAsync(migration,
            new(MigrationAction.Apply, AllowMigration: true), ct);
        if (report.Error != MigrationError.None) throw new InvalidDataException("Fixture migration failed.");
    }
    runtime = Connect(PostgreSqlConnectionPurpose.TestRuntime);
    raw = new PostgreSqlOrchestrationPersistence(runtime);
}
else if (args.Length != 0) throw new ArgumentException("Unexpected fixture invocation.");
await using var database = runtime;

var root = Directory.CreateTempSubdirectory("installation-incidents-");
var deployment = Guid.NewGuid();
var principal = Guid.NewGuid();
var workspace = Guid.NewGuid();
var tenant = Guid.NewGuid();
var manifest = Path.Combine(root.FullName, "grants.json");
var activation = InstallationGrantActivation.First;
var route = InstallationManagementApi.IncidentsPath;
var count = 0;
var activeProfile = true;
var epoch = true;
var identity = new Actor(principal);
var journal = new Journal(raw);
try
{
    Grant(InstallationManagementApi.IncidentsRead);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", manifest);
    using var telemetry = new RuntimeTelemetry(new(1, 1, 8, 16, 1, 1, deployment, null) { OperationsWorkspace = workspace },
        root.FullName, 0, null, null, () => [], currentExport: () => activeProfile);
    if (raw != null)
        await raw.TransactAsync(tx =>
        {
            tx.BootstrapWorkspace(workspace, principal);
            tx.BootstrapWorkspace(tenant, principal);
            return true;
        }, ct);

    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
    await using var app = builder.Build();
    app.Use(async (context, next) =>
    {
        context.Response.OnStarting(() => { journal.BeforeWrite?.Invoke(); return Task.CompletedTask; });
        await next(context);
    });
    var auth = new ManagementIdentity(new ScopedApiIdentity(identity,
        new ApiTokenPolicy(TimeSpan.FromMinutes(2), CryptoRequirement.Classical, CryptoRequirement.Classical),
        TimeProvider.System), [identity], "management");
    var config = ManagementOperationalConfiguration.Read(name => name.EndsWith("DEPLOYMENT_ID", StringComparison.Ordinal)
        ? deployment.ToString("D") : null);
    InstallationManagementApi.MapWithInfrastructure(app, auth, journal, config, telemetry, _ => Task.FromResult(true),
        _ => CryptoEvidence.VerifiedClassical, null, _ => null, null, null, null, null, currentEpoch: () => epoch);
    await app.StartAsync(ct);
    var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(url) };

    var installationRule = new OperationalRule(Guid.NewGuid(), 1, OperationalMetric.WorkerUnavailable, true, 600, 1, 1, true, 1, 120);
    var unrelatedRule = installationRule with { Rule = Guid.NewGuid() };
    var workspaceQuality = installationRule with { Rule = Guid.NewGuid(), Metric = OperationalMetric.FailureRate };

    if (raw != null)
    {
        await SetRule(tenant, unrelatedRule);
        await Evaluate(tenant, unrelatedRule, 1, DateTimeOffset.UtcNow.AddSeconds(-20));
        await SetRule(workspace, workspaceQuality);
        await Evaluate(workspace, workspaceQuality, 1, DateTimeOffset.UtcNow.AddSeconds(-20));
    }
    var absent = await Fetch();
    Check(absent.Status == 200 && Text(absent.Data, "coverage") == "awaiting-evaluation" &&
        Value(absent.Data).ValueKind == JsonValueKind.Null, "absence and unrelated incident policies never produce zero");

    if (raw != null)
    {
        await SetRule(workspace, installationRule);
        await Evaluate(workspace, installationRule, 0, DateTimeOffset.UtcNow.AddSeconds(-15));
    }
    else journal.Aggregate = Evidence(InstallationIncidentCoverage.Current, 0);
    var zero = await Fetch();
    Check(zero.Status == 200 && Value(zero.Data).GetInt32() == 0 &&
        Text(zero.Data, "suppression") == "none", "a healthy persisted installation evaluation supplies an explicit zero");

    if (raw != null) await Evaluate(workspace, installationRule, 1, DateTimeOffset.UtcNow.AddSeconds(-10));
    else journal.Aggregate = Evidence(InstallationIncidentCoverage.Current, 1);
    var positive = await Fetch();
    var rawText = System.Text.Encoding.UTF8.GetString(positive.Bytes);
    Check(positive.Status == 200 && positive.NoStore && positive.Bytes.Length < 512 &&
        Text(positive.Data, "scope") == "installation" && Text(positive.Data, "unit") == "incidents" &&
        Value(positive.Data).GetInt32() == 1 && positive.Data.GetProperty("evidenceLinks").GetArrayLength() == 0 &&
        new[] { workspace,tenant,principal,installationRule.Rule,unrelatedRule.Rule,workspaceQuality.Rule }.All(id =>
            !rawText.Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase)),
        "only the bounded installation active count and coarse coverage are disclosed");
    var digest = Convert.ToHexStringLower(SHA256.HashData(positive.Bytes));
    for (var attempt = 0; attempt < 25 && !journal.Records.Any(row =>
            row.ArtifactDigest == digest && row.Outcome == GovernanceOutcome.Resolved); attempt++)
        await Task.Delay(10, ct);
    var receipts = journal.Records.Where(row => row.ArtifactDigest == digest).ToArray();
    Check(receipts.Select(row => row.Outcome).SequenceEqual([GovernanceOutcome.Unconfirmed, GovernanceOutcome.Resolved]) &&
        receipts.Select(row => row.Request).Distinct().Count() == 1 &&
        receipts.All(row => row.Actor == principal && row.Recipient == principal && row.Deployment == deployment && row.Workspace == null),
        "journal binds exact bytes and recipient without retaining tenant scope");
    Console.WriteLine("FIXTURE_RESPONSE_SHA256 " + digest);

    Check((await Fetch("scope-only")).Status == 403 && (await Fetch("workspace-admin")).Status == 401,
        "generic observability and workspace administration cannot substitute for a dedicated grant and scope");
    Check((await Fetch(path: route + "?workspace=" + tenant)).Status == 400 &&
        (await Fetch(content: new StringContent("denied"))).Status == 400 &&
        (await Fetch(method: HttpMethod.Post)).Status == 405, "tenant selectors, bodies and incident mutations are refused");

    var output = new StringWriter();
    using var cliTransport = new HttpClient(new CliPeer(http));
    var cli = new EngineerClient(cliTransport, new Uri("https://management.invalid/"), output);
    cli.SignIn("operator");
    Check(await cli.ExecuteAsync(["platform", "incidents"], true, true) == 0 &&
        Value(JsonSerializer.Deserialize<JsonElement>(output.ToString()).GetProperty("data")).GetInt32() == 1,
        "headless CLI reads the same bounded projection without workspace selection");

    var pendingRule = installationRule with { Rule = Guid.NewGuid(), Metric = OperationalMetric.DatabaseUnavailable };
    journal.OnIntent = async () =>
    {
        if (raw != null) await SetRule(workspace, pendingRule);
        else journal.Aggregate = Evidence(InstallationIncidentCoverage.Stale, null);
    };
    Check((await Fetch()).Status == 409, "a source change after intent withholds the previously sealed aggregate");
    if (raw != null)
        await Evaluate(workspace, pendingRule, 1, DateTimeOffset.UtcNow.AddSeconds(-150));
    var stale = await Fetch();
    Check(stale.Status == 200 && Text(stale.Data, "coverage") == "stale" && Value(stale.Data).ValueKind == JsonValueKind.Null,
        "stale source evaluations suppress the aggregate count");
    if (raw != null) await Evaluate(workspace, pendingRule, null, DateTimeOffset.UtcNow.AddSeconds(-2));
    else journal.Aggregate = Evidence(InstallationIncidentCoverage.InsufficientEvidence, null);
    var lowEvidence = await Fetch();
    Check(lowEvidence.Status == 200 && Text(lowEvidence.Data, "coverage") == "insufficient-evidence" &&
        Value(lowEvidence.Data).ValueKind == JsonValueKind.Null, "inadequate measurements are withheld");

    if (raw != null)
    {
        var row = (await raw.ReadIncidentsAsync(workspace, ct)).Single(item => item.Rule == installationRule.Rule);
        if (!await raw.AcknowledgeIncidentAsync(workspace, installationRule.Rule, row.Revision, principal, ct))
            throw new InvalidDataException("Fixture could not acknowledge the active incident.");
    }
    else journal.Aggregate = Evidence(InstallationIncidentCoverage.AwaitingEvaluation, null);
    var acknowledgement = await Fetch();
    Check(acknowledgement.Status == 200 && Text(acknowledgement.Data, "coverage") == "awaiting-evaluation" &&
        Value(acknowledgement.Data).ValueKind == JsonValueKind.Null, "acknowledgement cannot refresh stale measurement evidence");

    journal.OnIntent = () => { Grant("installation.observability.read"); return Task.CompletedTask; };
    Check((await Fetch()).Status == 403, "grant withdrawal after intent blocks disclosure");
    Grant(InstallationManagementApi.IncidentsRead);

    journal.BeforeWrite = () => epoch = false;
    try { Check((await Fetch()).Bytes.Length == 0, "late credential epoch withdrawal returns no incident bytes"); }
    catch (HttpRequestException) { Check(true, "late credential epoch withdrawal aborts incident handoff"); }
    epoch = true;
    journal.BeforeWrite = null;

    activeProfile = false;
    Check((await Fetch()).Status == 403, "withdrawn installed operations profile disallows reading its former source");

    async Task<(int Status, JsonElement Data, byte[] Bytes, bool NoStore)> Fetch(string credential = "operator", string? path = null,
        HttpMethod? method = null, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path ?? route) { Content = content };
        request.Headers.Authorization = new("Bearer", credential);
        using var response = await http.SendAsync(request, ct);
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        return ((int)response.StatusCode, bytes.Length > 0 ? JsonSerializer.Deserialize<JsonElement>(bytes) : default,
            bytes, response.Headers.CacheControl?.NoStore == true);
    }

    async Task SetRule(Guid ws, OperationalRule rule)
    {
        if (!await raw!.AddIncidentPolicyAsync(ws, principal, rule, ct))
            throw new InvalidDataException("Native fixture could not persist its rule.");
    }

    async Task Evaluate(Guid ws, OperationalRule rule, decimal? value, DateTimeOffset time)
    {
        if (!await raw!.EvaluateIncidentAsync(ws, rule, new(value, 2, time), time, ct))
            throw new InvalidDataException("Native fixture could not persist its evaluation.");
    }
}
finally
{
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    root.Delete(recursive: true);
}
Console.WriteLine($"Installation incident checks: {count} passed, 0 failed, 0 skipped.");

void Grant(string operation)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment, grants = new[] { new { principal, operation } } });
    File.WriteAllBytes(manifest + ".new", bytes);
    File.Move(manifest + ".new", manifest, overwrite: true);
    activation = InstallationGrantActivation.Activate(manifest, deployment, activation,
        Convert.ToHexStringLower(SHA256.HashData(bytes))).ToString("D");
}

void Check(bool accepted, string name)
{
    if (!accepted) throw new InvalidDataException(name);
    count++;
    Console.WriteLine("PASS " + name);
}

static string? Text(JsonElement data, string name) => data.GetProperty(name).GetString();
static JsonElement Value(JsonElement data) => data.GetProperty("series")[0].GetProperty("value");
static InstallationIncidentAggregate Evidence(InstallationIncidentCoverage state, int? active) =>
    new(DateTimeOffset.UtcNow, state, active, Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddMinutes(1));

sealed class Actor(Guid principal) : IApiIdentityLinks, IApiIssuerAdapter
{
    private readonly Guid outsider = Guid.NewGuid();
    public string Issuer => "incident-fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == Issuer
        ? new(subject == "scope-only" ? outsider : principal, ApiIdentityKind.User) : null;
    public VerifiedApiToken? VerifyAccessToken(string token)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return token switch
        {
            "operator" or "scope-only" => new(Issuer, token, "management", ["identity:read", InstallationManagementApi.IncidentsScope],
                now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical),
            "workspace-admin" => new(Issuer, token, "management", ["identity:read", "workspace:admin", "platform:observe"],
                now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical),
            _ => null
        };
    }
}

sealed class Journal(PostgreSqlOrchestrationPersistence? native) : IGovernanceDecisionJournal, IInstallationIncidentReader
{
    public ConcurrentQueue<GovernanceAttribution> Records { get; } = new();
    public Action? BeforeWrite { get; set; }
    public Func<Task>? OnIntent { get; set; }
    public InstallationIncidentAggregate Aggregate { get; set; } =
        new(DateTimeOffset.UtcNow, InstallationIncidentCoverage.AwaitingEvaluation, null, "synthetic", null);

    public async Task RecordGovernanceDecisionAsync(GovernanceAttribution row, SecurityDecision classification, CancellationToken token)
    {
        if (native != null) await native.RecordGovernanceDecisionAsync(row, classification, token);
        Records.Enqueue(row);
        if (row.Outcome == GovernanceOutcome.Unconfirmed)
        {
            var callback = OnIntent;
            OnIntent = null;
            if (callback != null) await callback();
        }
    }

    public Task<InstallationIncidentAggregate> ReadInstallationIncidentsAsync(Guid scope, CancellationToken token) =>
        native != null ? native.ReadInstallationIncidentsAsync(scope, token) : Task.FromResult(Aggregate);

    public async Task<bool> DeliverInstallationIncidentsAsync(Guid scope, InstallationIncidentAggregate expected,
        Func<Func<bool>, CancellationToken, Task> deliver, CancellationToken token)
    {
        if (native != null) return await native.DeliverInstallationIncidentsAsync(scope, expected, deliver, token);
        if (Aggregate != expected) return false;
        await deliver(() => Aggregate == expected, token);
        return true;
    }
}

sealed class CliPeer(HttpClient local) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var forward = new HttpRequestMessage(request.Method, new Uri(local.BaseAddress!, request.RequestUri!.PathAndQuery));
        forward.Headers.Authorization = request.Headers.Authorization;
        return await local.SendAsync(forward, token);
    }
}
