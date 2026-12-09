using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

var scratch = Directory.CreateTempSubdirectory("telemetry-profile-selection-");
try { await VerifyAsync(scratch.FullName); }
finally
{
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    scratch.Delete(recursive: true);
}

static async Task VerifyAsync(string root)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    var ct = timeout.Token;
    var deployment = Guid.NewGuid();
    var actor = Guid.NewGuid();
    var second = Guid.NewGuid();
    var baseline = Guid.NewGuid();
    var alternate = Guid.NewGuid();
    var forbidden = Guid.NewGuid();
    var manifest = Path.Combine(root, "profiles.json");
    var settings = new RuntimeTelemetryConfiguration(1, 10, 2, 16, 7, 1, deployment, null);
    var variant = settings with { SampleSeconds = 20, TraceSamplePercent = 0 };
    var store = new ProfileStore();
    string FileFor(Guid target) => Path.Combine(root, target.ToString("N") + ".json");
    string Write(string path, object value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, RuntimeTelemetryConfiguration.Json);
        File.WriteAllBytes(path, bytes);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
    var original = new EngineeringGeneration(baseline, Write(FileFor(baseline), settings));
    var replacement = new EngineeringGeneration(alternate, Write(FileFor(alternate), variant));
    var expanded = new EngineeringGeneration(forbidden, Write(FileFor(forbidden), variant with
    {
        RetentionDays = 6,
        Export = new(Guid.NewGuid(), Guid.NewGuid(), new("https://not-enrolled.invalid/"))
    }));
    string Enroll(params EngineeringGeneration[] profiles) => Write(manifest, new { version = 1, deployment, @default = baseline, profiles });
    var count = 0;
    void Check(bool accepted, string label)
    {
        if (!accepted) throw new InvalidDataException(label);
        count++;
        Console.WriteLine($"PASS {label}");
    }

    var invalid = Enroll(original, expanded);
    try
    {
        await TelemetryProfiles.LoadAsync(manifest, invalid, deployment, FileFor(baseline), store, ct);
        throw new InvalidOperationException("Changed retention and destination were accepted.");
    }
    catch (InvalidDataException) { Check(true, "approved inventory cannot authorize changed retention or destination through sampling"); }

    var inventory = Enroll(original, replacement);
    Task<TelemetryProfiles> Boot() => TelemetryProfiles.LoadAsync(manifest, inventory, deployment, FileFor(baseline), store, ct);
    var loaded = await Boot();
    using var runtime = new RuntimeTelemetry(loaded.Running, root, 1, null, null, () => [], currentExport: loaded.Current);
    using (EngineTrace.Start(EngineOperation.Recovery)) { }
    Check(runtime.History().Spans.Length == 1, "default runtime captures an eligible engineering trace");
    Check(runtime.ObservationFreshness == TimeSpan.FromSeconds(20) && runtime.CurrentSampling().TraceSamplePercent == 100,
        "stock runtime starts with default sampling");
    var grantPath = Path.Combine(root, "grants.json");
    var grants = new[] { actor, second }.SelectMany(principal =>
        new[] { InstallationManagementApi.TelemetryProfileRead, InstallationManagementApi.TelemetryProfileManage }
        .Select(operation => new { principal, operation }));
    var seal = Write(grantPath, new { version = 1, deployment, grants });
    var activation = InstallationGrantActivation.Activate(grantPath, deployment, InstallationGrantActivation.First, seal);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", grantPath);
    var issuer = new FixtureIdentity(actor, second);
    var identity = new ManagementIdentity(new(issuer, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical,
        CryptoRequirement.Classical), TimeProvider.System), [issuer], "management");
    var config = ManagementOperationalConfiguration.Read(key => key.EndsWith("DEPLOYMENT_ID", StringComparison.Ordinal)
        ? deployment.ToString("D") : null);
    async Task<WebApplication> Start(TelemetryProfiles? selected)
    {
        var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options => { options.Limits.MaxRequestBodySize = 0; options.Listen(IPAddress.Loopback, 0); });
        var app = builder.Build();
        InstallationManagementApi.MapWithInfrastructure(app, identity, store, config, selected == null ? null : runtime,
            _ => Task.FromResult(true), _ => CryptoEvidence.VerifiedClassical, null, _ => null, null, null, null, null,
            telemetryProfiles: selected);
        await app.StartAsync(ct);
        return app;
    }
    static HttpClient Client(WebApplication app) => new(new SocketsHttpHandler { UseProxy = false })
    { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
    const string route = "/api/v1/configuration/installation/telemetry/operations";
    async Task<(int Status, JsonElement Data)> Call(HttpClient http, string suffix = "", object? body = null, string bearer = "operator")
    {
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, route + suffix);
        request.Headers.Authorization = new("Bearer", bearer);
        if (body != null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        if (request.Content != null)
        {
            var bytes = await request.Content.ReadAsByteArrayAsync(ct);
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new("application/json");
        }
        using var response = await http.SendAsync(request, ct);
        var bytesOut = await response.Content.ReadAsByteArrayAsync(ct);
        return ((int)response.StatusCode, bytesOut.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(bytesOut));
    }
    object Request(Guid operation, long expected, long source, Guid? generation) =>
        new { version = 1, operation, expectedVersion = expected, expectedInventory = inventory, sourceVersion = source, generation };

    await using var external = await Start(null);
    using var externalHttp = Client(external);
    Check((await Call(externalHttp)).Data.GetProperty("owner").GetString() == "deployment" &&
        (await Call(externalHttp, "/stage", Request(Guid.NewGuid(), 0, 0, alternate))).Status == 403,
        "external startup ownership exposes no managed write");

    await using var app = await Start(loaded);
    using var http = Client(app);
    Check((await Call(http, bearer: "read-only")).Status == 200 &&
        (await Call(http, "/stage", Request(Guid.NewGuid(), 0, 0, alternate), "read-only")).Status == 401,
        "read and management authority are separate");
    Check((await Call(http, "/stage", Request(Guid.NewGuid(), 0, 0, forbidden))).Status == 422,
        "only exact pinned variants may be staged");
    var stage = Request(Guid.NewGuid(), 0, 0, alternate);
    Check((await Call(http, "/stage", stage)).Status == 201 && (await Call(http, "/stage", stage)).Status == 200 &&
        (await Call(http, "/stage", Request(Guid.NewGuid(), 0, 0, alternate))).Status == 409,
        "stage persists once and rejects a stale distinct operation");
    Check((await Call(http, "/activate", Request(Guid.NewGuid(), 1, 1, null), "second")).Status == 409,
        "another operator cannot consume the exact stage");
    using var relay = new HttpClient(new Relay(http));
    var output = new StringWriter();
    var cli = new EngineerClient(relay, new Uri("https://management.invalid/"), output);
    cli.SignIn("operator");
    Check(await cli.ExecuteAsync(["platform", "telemetry-profile", "activate", Guid.NewGuid().ToString("D"),
        "1", inventory, "1"], true, true, cancellationToken: ct) == 0 &&
        (await Call(http)).Data.GetProperty("selectedGeneration").GetGuid() == alternate,
        "CLI consumes the API stage through the canonical selected ledger");
    Check(runtime.ObservationFreshness == TimeSpan.FromSeconds(20) &&
        (await Call(http)).Data.GetProperty("runningGeneration").GetGuid() == baseline,
        "activation leaves the running sampling unchanged until restart");
    var restarted = await Boot();
    using var nextRuntime = new RuntimeTelemetry(restarted.Running, root, 1, null, null, () => [], currentExport: restarted.Current);
    Check(nextRuntime.ObservationFreshness == TimeSpan.FromSeconds(40) &&
        nextRuntime.CurrentSampling().TraceSamplePercent == 0 && restarted.Running.RetentionDays == settings.RetentionDays,
        "restart changes actual sampling and preserves retention");
    using (EngineTrace.Start(EngineOperation.Recovery)) { }
    Check(nextRuntime.History().Spans.Length == 0, "selected zero-percent profile suppresses actual trace capture after restart");
    Check((await Call(http, "/rollback", Request(Guid.NewGuid(), 2, 0, null))).Status == 201 &&
        (await Boot()).Running == settings, "rollback restores the exact default after restart");
    var changedGrant = Write(grantPath, new { version = 1, deployment, grants = Array.Empty<object>() });
    InstallationGrantActivation.Activate(grantPath, deployment, activation.ToString("D"), changedGrant);
    Check((await Call(http)).Status == 403, "withdrawn installation grants prevent profile disclosure");
    Write(FileFor(alternate), variant with { TraceSamplePercent = 10 });
    Check(!loaded.Current(), "changed profile bytes retire the original inventory");
    Write(FileFor(alternate), variant);
    Check(!loaded.Current() && (await Boot()).Running == settings, "restoring bytes permits only fresh approved startup");
    Console.WriteLine($"Telemetry profile checks: {count} passed, 0 failed, 0 skipped.");
}

sealed class FixtureIdentity(Guid actor, Guid second) : IApiIdentityLinks, IApiIssuerAdapter
{
    public string Issuer => "telemetry-profiles-fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer != Issuer ? null : subject switch
    {
        "operator" or "read-only" => new(actor, ApiIdentityKind.User),
        "second" => new(second, ApiIdentityKind.User),
        _ => null
    };
    public VerifiedApiToken? VerifyAccessToken(string token)
    {
        if (FindVerified(Issuer, token) == null) return null;
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return new(Issuer, token, "management", token == "read-only" ? [InstallationManagementApi.TelemetryProfileReadScope] :
            [InstallationManagementApi.TelemetryProfileReadScope, InstallationManagementApi.TelemetryProfileManageScope],
            now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}

sealed class ProfileStore : ITelemetryProfileStore, IGovernanceDecisionJournal
{
    private readonly List<EngineeringGenerationEvent> events = [];
    private readonly Dictionary<Guid, string> digests = [];
    private readonly object gate = new();
    private EngineeringGenerationState State() => new(events.Count,
        events.LastOrDefault(e => e.Action != InstallationControlAction.Stage), events.LastOrDefault(),
        events.Where(e => e.Action != InstallationControlAction.Stage).Reverse().Skip(1).ToArray());

    public Task<EngineeringGenerationState> ReadTelemetryProfilesAsync(Guid deployment, CancellationToken token)
    {
        lock (gate) return Task.FromResult(State());
    }

    public Task<(int Status, EngineeringGenerationEvent? Event)> ChangeTelemetryProfileAsync(Guid deployment, Guid actor,
        string grant, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command, string requestDigest,
        Func<bool> current, CancellationToken token)
    {
        lock (gate)
        {
            if (!current()) return Task.FromResult<(int, EngineeringGenerationEvent?)>((403, null));
            var prior = events.SingleOrDefault(e => e.Operation == command.Operation);
            if (prior != null && digests[prior.Operation] != requestDigest)
                return Task.FromResult<(int, EngineeringGenerationEvent?)>((409, null));
            var result = inventory.Decide(State(), prior, events.SingleOrDefault(e => e.Version == command.SourceVersion), actor, command);
            if (result is { Status: 201, Event: { } accepted })
            {
                events.Add(accepted);
                digests.Add(accepted.Operation, requestDigest);
            }
            return Task.FromResult(result);
        }
    }

    public Task RecordGovernanceDecisionAsync(GovernanceAttribution entry, SecurityDecision decision, CancellationToken token) =>
        Task.CompletedTask;
}
