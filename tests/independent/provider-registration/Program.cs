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
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;
using Orchestrix.Worker.Inference;
using Orchestrix.Worker.Management;
using Orchestrix.Worker.Workflows;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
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

var root = Directory.CreateTempSubdirectory("provider-registration-");
var deployment = Guid.NewGuid();
var actor = Guid.NewGuid();
var primary = Guid.NewGuid();
var alternate = Guid.NewGuid();
var changedPolicy = Guid.NewGuid();
var manifest = Path.Combine(root.FullName, "inventory.json");
var grantFile = Path.Combine(root.FullName, "grants.json");
var approval = InstallationGrantActivation.First;
var evidenceStore = new FixtureStore(raw);
var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
const string route = "/api/v1/platform/provider-registrations";
const string targetProvider = "fixture:new/qualified";
var passed = 0;
var epoch = true;
var leaseCount = 0;
var rotationBusy = false;
evidenceStore.EpochHeld = () => Volatile.Read(ref leaseCount) > 0;
IDisposable HoldEpoch()
{
    if (rotationBusy) throw new IOException("Synthetic rotation in progress.");
    Interlocked.Increment(ref leaseCount);
    return new FixtureLease(() => Interlocked.Decrement(ref leaseCount));
}
try
{
    using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var stable = QualifiedGatewayFixture.Write(Path.Combine(root.FullName, "retained"), DateTimeOffset.UtcNow,
        funding: "local", provider: "fixture-stable", signer: signer);
    var target = QualifiedGatewayFixture.Write(Path.Combine(root.FullName, "target"), DateTimeOffset.UtcNow,
        funding: "local", provider: targetProvider, signer: signer);
    var retained = QualifiedGateway.Load(stable.Evidence, stable.PublicKey);
    var qualified = QualifiedGateway.Load(target.Evidence, stable.PublicKey);
    EngineeringRunGrant Run(QualifiedGateway gateway) => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "fixture-revision",
        "Analyze", gateway.Route.ProviderId, gateway.Route.Model, gateway.Funding.ToString(), gateway.Recipient,
        gateway.EvidenceDigest, gateway.MaximumUsd, gateway.ExpiresAt);
    var preserved = Run(retained);
    var candidate = Run(qualified);
    var baseCatalog = new StockEngineeringSettings(2, StockEngineeringCatalog.QualifiedProfile, Guid.NewGuid(), Guid.NewGuid(),
        "fixture-container", "fixture-repository", root.CreateSubdirectory("mirror").FullName, Environment.ProcessPath!,
        new string('b', 40), ["src/a.cs"], [], [], root.CreateSubdirectory("output").FullName,
        Gateways: new([stable.Evidence], [preserved]));
    var more = baseCatalog with { Gateways = new([stable.Evidence, target.Evidence], [preserved, candidate]) };
    var forbidden = more with { Gateways = more.Gateways! with
        { Runs = [preserved with { MinimumInputTokens = 101 }, candidate] } };
    var first = Write(Catalog(primary), baseCatalog);
    var second = Write(Catalog(alternate), more);
    var third = Write(Catalog(changedPolicy), forbidden);
    var inventory = Write(manifest, new { version = 1, deployment, @default = primary,
        generations = new[] { new { id = primary, revision = first }, new { id = alternate, revision = second },
            new { id = changedPolicy, revision = third } } });
    Task<EngineeringGenerations> Load() => EngineeringGenerations.Load(manifest, inventory, deployment, Catalog(primary),
        new NoScheduling(), evidenceStore, false, stable.PublicKey, null, () => epoch, ct);

    var boot = await Load();
    await using var original = new ProviderRegistry();
    boot.Running.Register(original);
    Check(original.ListEnabled().Select(item => item.Capabilities.ProviderId).SequenceEqual(["fixture-stable"]),
        "initial registry contains the retained provider and withholds the unenrolled selection");
    ActivateGrants("installation.providers.registration.read", "installation.providers.registration.manage",
        "installation.engineering.read", "installation.engineering.activate");
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", grantFile);
    var issuer = new FixtureIdentity(actor);
    var identity = new ManagementIdentity(new(issuer, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical),
        TimeProvider.System), [issuer], "management");
    var config = ManagementOperationalConfiguration.Read(name => name.EndsWith("DEPLOYMENT_ID", StringComparison.Ordinal)
        ? deployment.ToString("D") : null);
    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(options => { options.Limits.MaxRequestBodySize = 0; options.Listen(IPAddress.Loopback, 0); });
    await using var app = builder.Build();
    InstallationManagementApi.MapWithInfrastructure(app, identity, evidenceStore, config, null, _ => Task.FromResult(true),
        _ => CryptoEvidence.VerifiedClassical, original, boot.Running.ConfiguredModel, boot, null, null, null, currentEpoch: () => epoch, holdRegistrationEpoch: HoldEpoch);
    await app.StartAsync(ct);
    var local = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = local };
    using var cliTransport = new HttpClient(new Relay(http));
    var output = new StringWriter();
    var cli = new EngineerClient(cliTransport, new Uri("https://management.invalid/"), output);
    cli.SignIn("operator");

    async Task<(int Status, JsonElement Page)> Call(string endpoint = "", object? input = null, string bearer = "operator")
    {
        using var request = new HttpRequestMessage(input == null ? HttpMethod.Get : HttpMethod.Post, route + endpoint);
        request.Headers.Authorization = new("Bearer", bearer);
        if (input != null)
        {
            request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(input));
            request.Content.Headers.ContentType = new("application/json");
        }
        using var response = await http.SendAsync(request, ct);
        var raw = await response.Content.ReadAsByteArrayAsync(ct);
        return ((int)response.StatusCode, raw.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(raw));
    }

    object Request(Guid id, long expectedVersion, Guid expectedBase, string action, Guid generation, Guid? declaration = null,
        long? source = null, string provider = targetProvider) =>
        new { version = 1, operation = id, expectedVersion, expectedInventory = inventory, expectedBase, provider, action,
            target = generation, declaration, sourceVersion = source };

    var choices = (await Call()).Page.GetProperty("choices").EnumerateArray().ToArray();
    Check(choices.Length == 1 && choices[0].GetProperty("action").GetString() == "register" &&
        choices[0].GetProperty("provider").GetString() == targetProvider &&
        choices[0].GetProperty("generation").GetGuid() == alternate &&
        !choices[0].GetRawText().Contains(qualified.Endpoint.AbsoluteUri, StringComparison.Ordinal),
        "offers only the exact single-provider signed variant and withholds recipient and credential details");
    var id = Guid.NewGuid();
    var declaration = Request(id, 0, primary, "register", alternate);
    Check((await Call(bearer: "ordinary")).Status == 401 &&
        (await Call("/declare", declaration, "read-only")).Status == 401,
        "ordinary provider access and registration-read scope confer no management effect");
    ActivateGrants("installation.providers.registration.read");
    Check((await Call("/declare", declaration)).Status == 403, "management token scope also needs the dedicated activated grant");
    ActivateGrants("installation.providers.registration.read", "installation.providers.registration.manage",
        "installation.engineering.read", "installation.engineering.activate");
    Check((await Call("/declare", Request(Guid.NewGuid(), 0, primary, "register", changedPolicy))).Status == 409 &&
        (await Call("/declare", Request(Guid.NewGuid(), 0, primary, "register", Guid.NewGuid()))).Status == 422 &&
        (await Call("/declare", new { version = 1, endpoint = "unapproved" })).Status == 400,
        "cannot alter another provider's run policy, choose an unenrolled generation or supply an origin");
    rotationBusy = true;
    Check((await Call("/declare", declaration)).Status == 403 && Volatile.Read(ref leaseCount) == 0,
        "a busy configured credential epoch withholds canonical registration changes");
    rotationBusy = false;
    var staged = await Call("/declare", declaration);
    Check(staged.Status == 201 && staged.Page.GetProperty("generationVersion").GetInt64() == 1 &&
        !staged.Page.GetProperty("restartRequired").GetBoolean() &&
        (await Call("/declare", declaration)).Status == 200, "declaration stages one receipt and exact replay is idempotent");
    Check((await Call("/declare", Request(id, 0, primary, "re-enable", alternate))).Status == 409 &&
        (await Call("/activate", Request(Guid.NewGuid(), 1, primary, "register", alternate, Guid.NewGuid(), 1))).Status == 409 &&
        (await Call("/activate", Request(Guid.NewGuid(), 0, primary, "register", alternate, id, 1))).Status == 409,
        "different input with the same operation, substituted consent and stale activation are refused");
    using (var generic = new HttpRequestMessage(HttpMethod.Post, "/api/v1/platform/engineering/activate"))
    {
        generic.Headers.Authorization = new("Bearer", "engineering");
        generic.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new { version = 1,
            operation = Guid.NewGuid(), expectedVersion = 1, expectedInventory = inventory, sourceVersion = 1, generation = (Guid?)null }));
        generic.Content.Headers.ContentType = new("application/json");
        using var result = await http.SendAsync(generic, ct);
        Check((int)result.StatusCode == 409, "general engineering activation cannot consume a provider-specific declaration");
    }
    var qualificationBytes = File.ReadAllBytes(target.Evidence);
    File.WriteAllText(target.Evidence, "{}");
    Check((await Call("/activate", Request(Guid.NewGuid(), 1, primary, "register", alternate, id, 1))).Status == 409,
        "a signed envelope withdrawn after declaration prevents new activation");
    File.WriteAllBytes(target.Evidence, qualificationBytes);
    var activeOperation = Guid.NewGuid();
    Check(await cli.ExecuteAsync(["platform", "provider-registration", "activate", activeOperation.ToString("D"), "1", inventory,
        primary.ToString("D"), targetProvider, "register", alternate.ToString("D"), id.ToString("D"), "1"], true, true) == 0 &&
        JsonSerializer.Deserialize<JsonElement>(output.ToString()).GetProperty("data").GetProperty("generationVersion").GetInt64() == 2,
        "headless CLI activates the exact provider declaration");
    var before = (await Call()).Page;
    Check(before.GetProperty("runningGeneration").GetGuid() == primary &&
        before.GetProperty("selectedGeneration").GetGuid() == alternate && before.GetProperty("loadedVersion").GetInt64() == 0,
        "activation leaves the running registry unchanged until restart");
    var running = await Load();
    await using var registered = new ProviderRegistry();
    running.Running.Register(registered);
    Check(running.LoadedVersion == 2 && registered.ListEnabled().Count == 2 &&
        registered.GetCapabilities(targetProvider).SupportsExecutionMode(ExecutionMode.PureInference) &&
        running.Running.ConfiguredModel(targetProvider) == qualified.Route.Model,
        "stock restart registers exactly the enrolled signed provider and model");

    var disable = Guid.NewGuid();
    Check((await Call("/declare", Request(disable, 2, alternate, "disable", primary))).Status == 201,
        "disable declares the exact approved single-provider removal");
    var racing = await Task.WhenAll(
        Call("/activate", Request(Guid.NewGuid(), 3, alternate, "disable", primary, disable, 3)),
        Call("/activate", Request(Guid.NewGuid(), 3, alternate, "disable", primary, disable, 3)));
    Check(racing.Select(item => item.Status).Order().SequenceEqual([201, 409]),
        "concurrent activation of one removal admits only one exact expected ledger version");
    var without = await Load();
    await using var disabled = new ProviderRegistry();
    without.Running.Register(disabled);
    var denied = await new ExecutionCoordinator(disabled, TimeProvider.System).ExecuteAsync(
        new(targetProvider, "synthetic-task", ExecutionRequest.ForPureInference("offline fixture", qualified.Route.Model, TimeSpan.FromSeconds(1)),
            new(ExecutionMode.PureInference), new() { AllowedModes = [ExecutionMode.PureInference] },
            new(), new(), new(), TimeSpan.FromSeconds(2)), ct);
    Check(without.LoadedVersion == 4 && disabled.ListEnabled().Count == 1 &&
        denied.Reason == CoordinationReason.ProviderUnknown, "restart removes the provider and actual dispatch denies before acquiring an adapter");
    var reenable = Guid.NewGuid();
    var choicesAfter = (await Call()).Page.GetProperty("choices").EnumerateArray().ToArray();
    Check(choicesAfter.Length == 1 && choicesAfter.Single().GetProperty("action").GetString() == "re-enable",
        "only the exact retained signed enrollment becomes a re-enable candidate");
    Check((await Call("/declare", Request(reenable, 4, primary, "re-enable", alternate))).Status == 201 &&
        (await Call("/activate", Request(Guid.NewGuid(), 5, primary, "re-enable", alternate, reenable, 5))).Status == 201,
        "re-enable selects the prior enrollment using new exact consent");
    var returned = await Load();
    await using var restored = new ProviderRegistry();
    returned.Running.Register(restored);
    Check(returned.LoadedVersion == 6 && restored.ListEnabled().Any(item => item.Capabilities.ProviderId == targetProvider),
        "the re-enabled provider returns to the authoritative startup registry");
    epoch = false;
    Check((await Call()).Status == 401, "withdrawn credential epoch prevents further provider administration");
    await app.StopAsync(ct);
}
finally
{
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    root.Delete(recursive: true);
}
Console.WriteLine($"Provider registration checks: {passed} passed, 0 failed, 0 skipped.");

string Catalog(Guid generation) => Path.Combine(root.FullName, generation.ToString("N") + ".json");
string Write(string path, object data)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(data, web);
    File.WriteAllBytes(path, bytes);
    return Convert.ToHexStringLower(SHA256.HashData(bytes));
}
void ActivateGrants(params string[] operations)
{
    var digest = Write(grantFile + ".new", new { version = 1, deployment, grants = operations.Select(operation =>
        new { principal = actor, operation }) });
    File.Move(grantFile + ".new", grantFile, overwrite: true);
    approval = InstallationGrantActivation.Activate(grantFile, deployment, approval, digest).ToString("D");
}
void Check(bool accepted, string name)
{
    if (!accepted) throw new InvalidDataException(name);
    passed++;
    Console.WriteLine("PASS " + name);
}

sealed class FixtureIdentity(Guid actor) : IApiIdentityLinks, IApiIssuerAdapter
{
    public string Issuer => "registration-fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuer == Issuer && subject == "user" ? new(actor, ApiIdentityKind.User) : null;
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        var scopes = bearer switch
        {
            "operator" => new[] { "identity:read", "platform:providers:registration:read", "platform:providers:registration:manage" },
            "read-only" => ["platform:providers:registration:read"],
            "engineering" => ["platform:engineering:read", "platform:engineering:activate"],
            "ordinary" => ["platform:providers:read", "platform:providers:configure"],
            _ => null
        };
        return scopes == null ? null : new(Issuer, "user", "management", [.. scopes],
            now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}

sealed class FixtureLease(Action release) : IDisposable
{
    public void Dispose() => release();
}

sealed class FixtureStore(PostgreSqlOrchestrationPersistence? native) : IGovernanceDecisionJournal, IProviderRegistrationChangeStore
{
    private readonly List<EngineeringGenerationEvent> events = [];
    private readonly Dictionary<Guid, string> seals = [];
    private readonly object gate = new();
    public Func<bool>? EpochHeld { get; set; }

    private EngineeringGenerationState State()
    {
        var selected = events.LastOrDefault(item => item.Action != InstallationControlAction.Stage);
        return new(events.Count, selected, events.LastOrDefault(), selected == null ? [] :
            [.. events.Where(item => item.Action != InstallationControlAction.Stage && item.Version < selected.Version)]);
    }

    public Task<EngineeringGenerationState> ReadEngineeringGenerationsAsync(Guid deployment, CancellationToken token)
    {
        if (native != null) return native.ReadEngineeringGenerationsAsync(deployment, token);
        lock (gate) return Task.FromResult(State());
    }

    public Task<(int Status, EngineeringGenerationEvent? Event)> ChangeEngineeringGenerationAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command, Func<bool> current,
        CancellationToken token)
    {
        if (native != null) return native.ChangeEngineeringGenerationAsync(deployment, actor, grantRevision, inventory, command, current, token);
        lock (gate)
        {
            var source = events.SingleOrDefault(entry => entry.Version == command.SourceVersion);
            if (!current()) return Task.FromResult<(int, EngineeringGenerationEvent?)>((403, null));
            if (command.Action == InstallationControlAction.Activate && source != null && seals.ContainsKey(source.Operation))
                return Task.FromResult<(int, EngineeringGenerationEvent?)>((409, null));
            throw new InvalidOperationException("General engineering unexpectedly supplied an independent stage.");
        }
    }

    public Task<(int Status, EngineeringGenerationEvent? Event)> ChangeProviderRegistrationAsync(Guid deployment, Guid actor,
        string grantRevision, EngineeringGenerationInventory inventory, EngineeringGenerationCommand command,
        ProviderRegistrationEvidence evidence, Func<bool> current, CancellationToken token)
    {
        if (EpochHeld?.Invoke() != true) throw new InvalidOperationException("The credential epoch must be held during registration.");
        if (native != null) return native.ChangeProviderRegistrationAsync(deployment, actor, grantRevision, inventory, command, evidence,
            () => current() && EpochHeld?.Invoke() == true, token);
        lock (gate)
        {
            if (!current()) return Task.FromResult<(int, EngineeringGenerationEvent?)>((403, null));
            var prior = events.SingleOrDefault(entry => entry.Operation == command.Operation);
            var source = events.SingleOrDefault(entry => entry.Version == command.SourceVersion);
            if (prior != null && seals.GetValueOrDefault(prior.Operation) != evidence.RequestDigest ||
                prior == null && evidence.DeclarationDigest != null &&
                (source == null || seals.GetValueOrDefault(source.Operation) != evidence.DeclarationDigest))
                return Task.FromResult<(int, EngineeringGenerationEvent?)>((409, null));
            var result = inventory.Decide(State(), prior, source, actor, command);
            if (result is { Status: 201, Event: { } accepted })
            {
                events.Add(accepted);
                seals.Add(accepted.Operation, evidence.RequestDigest);
            }
            return Task.FromResult(result);
        }
    }

    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token) =>
        native?.RecordGovernanceDecisionAsync(decision, classification, token) ?? Task.CompletedTask;
}
