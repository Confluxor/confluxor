using System.Collections.Immutable;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

var directory = Directory.CreateTempSubdirectory("purpose-observation-");
try { await VerifyAsync(directory.FullName); }
finally
{
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    Environment.SetEnvironmentVariable("ORCHESTRIX_OBSERVABILITY_EXPORT_TOKEN", null);
    directory.Delete(recursive: true);
}

static async Task VerifyAsync(string folder)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
    var ct = timeout.Token;
    var actor = Guid.NewGuid();
    var deployment = Guid.NewGuid();
    var operations = Guid.NewGuid();
    var target = Guid.NewGuid();
    var store = new Store(operations, target);
    var issuer = new FixtureIssuer(actor);
    var identity = new ManagementIdentity(new(issuer, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical,
        CryptoRequirement.Classical), TimeProvider.System), [issuer], "management");
    var path = Path.Combine(folder, "grants.json");
    var operationsAllowed = new[] { InstallationManagementApi.DeliveryRead, InstallationManagementApi.ExceptionsRead, "installation.governance.read" };
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment, grants = operationsAllowed.Select(operation => new { principal = actor, operation }) });
    File.WriteAllBytes(path, bytes);
    InstallationGrantActivation.Activate(path, deployment, InstallationGrantActivation.First, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", path);
    Environment.SetEnvironmentVariable("ORCHESTRIX_OBSERVABILITY_EXPORT_TOKEN", "synthetic-no-network-fixture");
    var config = ManagementOperationalConfiguration.Read(name => name.EndsWith("DEPLOYMENT_ID", StringComparison.Ordinal) ? deployment.ToString("D") : null);
    var epoch = true;
    var bound = new RuntimeTelemetryConfiguration(1, 1, 2, 16, 1, 1, deployment, new(operations, target, new("https://fixture.invalid/")))
        { OperationsWorkspace = operations };
    using var telemetry = new RuntimeTelemetry(bound, folder, 1, null, store, () => [], new UnusedTransport(), () => epoch);
    using var foreign = new RuntimeTelemetry(bound with { Export = bound.Export! with { Workspace = Guid.NewGuid() } },
        folder, 1, null, store, () => [], new UnusedTransport());

    async Task<WebApplication> Start(RuntimeTelemetry source, OperationExceptionRegistry? registry = null)
    {
        var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        InstallationManagementApi.MapWithInfrastructure(app, identity, store, config, source, _ => Task.FromResult(true),
            _ => CryptoEvidence.VerifiedClassical, null, _ => null, null, null, null, null, exceptionRegistry: registry);
        await app.StartAsync(ct);
        return app;
    }
    static HttpClient Client(WebApplication app) => new(new SocketsHttpHandler { UseProxy = false })
    {
        BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
    };
    async Task<(HttpStatusCode Status, string Body)> Get(HttpClient http, string route, string credentials = "operator")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, route);
        request.Headers.Authorization = new("Bearer", credentials);
        using var response = await http.SendAsync(request, ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }
    var passed = 0;
    void Check(bool result, string label)
    {
        if (!result) throw new InvalidDataException(label);
        Console.WriteLine($"PASS {label}");
        passed++;
    }

    await using var app = await Start(telemetry);
    using var http = Client(app);
    const string route = "/api/v1/platform/observability/deliveries";
    Check((await Get(http, route, "governance-only")).Status == HttpStatusCode.Unauthorized &&
        (await Get(http, route + "?workspace=other")).Status == HttpStatusCode.BadRequest,
        "delivery purpose is separate and cannot select another workspace");
    var awaiting = JsonSerializer.Deserialize<JsonElement>((await Get(http, route)).Body);
    Check(awaiting.GetProperty("coverage").GetString() == "awaiting-consumer" &&
        awaiting.GetProperty("expiredUndelivered").ValueKind == JsonValueKind.Null,
        "absence of a consumer is withheld, without inventing zero");
    store.Evidence = new(DateTimeOffset.UtcNow, 11, true);
    using var cliTransport = new HttpClient(new Relay(http));
    var console = new StringWriter();
    var cli = new EngineerClient(cliTransport, new Uri("https://management.invalid/"), console);
    cli.SignIn("operator");
    Check(await cli.ExecuteAsync(["platform", "telemetry-deliveries"], true, true, cancellationToken: ct) == 0,
        "CLI can read the purpose-bound delivery information");
    var evidence = JsonSerializer.Deserialize<JsonElement>(console.ToString()).GetProperty("data");
    Check(evidence.GetProperty("expiredUndelivered").GetInt64() == 11 && evidence.GetProperty("retainedPending").GetBoolean() &&
        !evidence.GetRawText().Contains(operations.ToString("D")) && !evidence.GetRawText().Contains(target.ToString("D")),
        "actual durable count and pending state omit workspace, destination, and store cursor");
    await using var otherApp = await Start(foreign);
    using var otherHttp = Client(otherApp);
    var before = store.Reads;
    var disabled = JsonSerializer.Deserialize<JsonElement>((await Get(otherHttp, route)).Body);
    Check(disabled.GetProperty("coverage").GetString() == "not-eligible" && store.Reads == before,
        "tenant export is suppressed before touching its stream");
    store.AfterRead = () => epoch = false;
    var withheld = await Get(http, route);
    Check(withheld == (HttpStatusCode.Forbidden, ""), "withdrawn telemetry policy refuses the prepared payload");
    var eligibility = JsonSerializer.Deserialize<JsonElement>((await Get(http, "/api/v1/platform/governance/exceptions")).Body);
    Check(eligibility.GetProperty("eligibleOperations").GetInt32() == 0 &&
        (await Get(http, "/api/v1/platform/governance/exceptions", "governance-only")).Status == HttpStatusCode.Unauthorized,
        "stock exception registry is empty and separately authorized");
    var decisions = await Get(http, "/api/v1/platform/governance/decisions", "governance-only");
    Check(decisions.Status == HttpStatusCode.OK && JsonSerializer.Deserialize<JsonElement>(decisions.Body)
        .GetProperty("decisions").GetArrayLength() == 1, "canonical governance decisions map to the installation audit");
    var registryPath = Path.Combine(folder, "exceptions.json");
    var stock = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, epoch = 1, operations = Array.Empty<object>() });
    File.WriteAllBytes(registryPath, stock);
    var registry = new OperationExceptionRegistry(registryPath, Convert.ToHexStringLower(SHA256.HashData(stock)), []);
    await using var pinnedApp = await Start(telemetry, registry);
    using var pinnedHttp = Client(pinnedApp);
    var pinned = await Get(pinnedHttp, "/api/v1/platform/governance/exceptions");
    Check(pinned.Status == HttpStatusCode.OK && JsonSerializer.Deserialize<JsonElement>(pinned.Body).GetProperty("registry").GetString() == "pinned-stock",
        "inspection binds stock eligibility to the real pinned registry");
    File.WriteAllBytes(registryPath, []);
    Check((await Get(pinnedHttp, "/api/v1/platform/governance/exceptions")).Status == HttpStatusCode.Forbidden,
        "changed registry provenance withdraws the exception read");
    Console.WriteLine($"Purpose-bound observation checks: {passed} passed, 0 failed, 0 skipped.");
}

sealed class FixtureIssuer(Guid actor) : IApiIdentityLinks, IApiIssuerAdapter
{
    public string Issuer => "purpose-fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuer == Issuer && subject == "user" ? new(actor, ApiIdentityKind.User) : null;
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var scopes = bearer switch
        {
            "operator" => new[] { "platform:governance:read", InstallationManagementApi.DeliveryScope, InstallationManagementApi.ExceptionsScope },
            "governance-only" => ["platform:governance:read"],
            _ => null
        };
        if (scopes == null) return null;
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return new(Issuer, "user", "management", [..scopes], now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}

sealed class Store(Guid workspace, Guid destination) : IOperationalEventDeliveryStore, IOperationalDeliveryObservationReader,
    IGovernanceDecisionJournal, IInstallationAuditReader
{
    public OperationalDeliveryObservation? Evidence { get; set; }
    public int Reads { get; private set; }
    public Action? AfterRead { get; set; }
    public Task<OperationalDeliveryObservation?> ReadDeliveryObservationAsync(Guid selected, Guid target, CancellationToken token)
    {
        if (selected != workspace || target != destination) throw new InvalidOperationException("Foreign stream selected.");
        Reads++;
        AfterRead?.Invoke();
        return Task.FromResult(Evidence);
    }
    public Task<IReadOnlyList<InstallationAuditEvent>> ReadInstallationAuditAsync(Guid deployment, int limit, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<InstallationAuditEvent>>([new(Guid.NewGuid(), GovernanceRule.OperationalMonitoring,
            GovernanceOutcome.Allowed, DateTimeOffset.UtcNow, null, null)]);
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token) =>
        Task.CompletedTask;
    public Task<OperationalDeliveryBatch> ReadDeliveryAsync(Guid workspace, Guid destination, int limit, CancellationToken token) =>
        throw new InvalidOperationException("An observation cannot offer records.");
    public Task<bool> AcknowledgeDeliveryAsync(Guid workspace, Guid destination, long expectedCursor, long nextCursor, CancellationToken token) =>
        throw new InvalidOperationException("An observation cannot acknowledge records.");
    public Task<int> PruneEventsAsync(DateTimeOffset cutoff, int limit, CancellationToken token) =>
        throw new InvalidOperationException("An observation cannot prune records.");
}

sealed class UnusedTransport : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Network is outside this fixture.");
}
