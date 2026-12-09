using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Inference;
using Orchestrix.Worker.Management;

if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This fixture uses the supported POSIX provider epoch.");
const string provider = "synthetic-gateway", model = "selected-model", modelRevision = "reviewed-v1";
const string endpoint = "https://127.0.0.1:28443/v1/dispatch", secret = "synthetic-bearer-private";
var certificate = new string('A', 64);
var deployment = Guid.NewGuid();
var actor = Guid.NewGuid();
var credentialVersion = Guid.NewGuid();
var clock = new FixtureClock(DateTimeOffset.UtcNow);
var folder = Directory.CreateTempSubdirectory("provider-model-lifecycle");
var qualificationPath = Path.Combine(folder.FullName, "model-review.json");
var cataloguePath = Path.Combine(folder.FullName, "catalogue.json");
var grantPath = Path.Combine(folder.FullName, "grants.json");
var secretPath = Path.Combine(folder.FullName, credentialVersion.ToString("N") + ".cred");
var count = 0;

try
{
    var gateway = Gateway();
    var pageAt = clock.Now.AddMinutes(-1);
    var pageExpiry = clock.Now.AddMinutes(5);
    var revision = Guid.NewGuid();
    var catalogueEncoding = JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 1, deployment, revision, observedAtUtc = pageAt, expiresAtUtc = pageExpiry,
        catalogues = new[] { new { provider, models = new[] { new { id = "visible", model }, new { id = "future", model = "unqualified-model" } } } }
    });
    File.WriteAllBytes(cataloguePath, catalogueEncoding);
    var cataloguePin = new PinnedProviderEvidence(cataloguePath, Hash(catalogueEncoding));
    var catalogue = new InstalledModelCatalogue(cataloguePin, deployment, id => id == provider, clock);
    ExpectInvalid(() => new InstalledModelCatalogue(cataloguePin, Guid.NewGuid(), _ => true, clock),
        "Approved catalogue is bound to the installation");
    ExpectInvalid(() => new InstalledModelCatalogue(cataloguePin, deployment, _ => false, clock),
        "Approved catalogue cannot name an unregistered adapter");

    var approved = Qualification(gateway, modelRevision, clock.Now.AddMinutes(3));
    gateway.RequireModelQualification(approved.Bind(gateway));
    var absent = Gateway();
    var mismatched = Qualification(absent, "other-review", clock.Now.AddMinutes(3));
    absent.RequireModelQualification(mismatched.Bind(absent));
    Check(!absent.Current, "Current signed route cannot replace an independent exact model revision");
    var stale = Gateway();
    var expired = Qualification(stale, modelRevision, clock.Now.AddSeconds(-1));
    stale.RequireModelQualification(expired.Bind(stale));
    Check(!stale.Current, "Expired independent model proof refuses an otherwise current gateway");
    var mismatchHash = Qualification(gateway, modelRevision, clock.Now.AddMinutes(3), new string('a', 64));
    Check(!mismatchHash.Bind(gateway)(), "Independent proof requires the exact signed gateway payload hash");
    _ = Qualification(gateway, modelRevision, clock.Now.AddMinutes(3));

    var markerPath = Path.Combine(folder.FullName, "credential-epoch.json");
    var versionsPath = Path.Combine(folder.FullName, "versions.json");
    using (PosixPrivateStorage.OpenLockFile(folder.FullName, "rotation.lock")) { }
    var privateEncoding = JsonSerializer.SerializeToUtf8Bytes(new { provider, endpoint, certificateSha256 = certificate, token = secret });
    string commitment;
    using (var stream = new MemoryStream(privateEncoding))
        commitment = ProviderCredentialVersion.Stage(folder.FullName, credentialVersion, stream);
    var versions = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, routes = new[]
    {
        new { provider, model, binding = gateway.CredentialVariable, credentialVersion, commitment }
    } });
    File.WriteAllBytes(versionsPath, versions);
    var marker = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, generation = 1, phase = "active", artifacts = new { provider = Hash(versions) } });
    File.WriteAllBytes(markerPath, marker);
    var custody = new ProviderEpochCredentials(new(markerPath, Hash(marker)), versionsPath, folder.FullName);
    var references = new InstalledCredentialReferences(deployment, custody, id => id == provider ? gateway : null);
    var selected = references.List().References.Single();

    var activation = InstallationGrantActivation.First;
    var operations = new[] { InstallationManagementApi.Providers, InstallationManagementApi.DiscoverModels,
        InstallationManagementApi.ReadCredentials, InstallationManagementApi.ValidateCredentials, InstallationManagementApi.VerifyCredentialCustody };
    Grants(operations);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", grantPath);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_MODEL_DISCOVERY", provider + ",synthetic-adapter");
    var journal = new Journal();
    var identity = new ManagementIdentity(new(new Links(actor), new(TimeSpan.FromMinutes(5),
        CryptoRequirement.Classical, CryptoRequirement.Classical), TimeProvider.System), [new FixtureIssuer()], "management");
    var config = ManagementOperationalConfiguration.Read(key => key == "ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID" ?
        deployment.ToString("D") : null);
    await using var registry = new ProviderRegistry();
    gateway.Register(registry, custody);
    registry.Register(Orchestrix.Providers.Codex.CodexProvider.Descriptor with { ProviderId = "synthetic-adapter" }, false,
        _ => throw new InvalidOperationException("Metadata must never acquire execution."));
    registry.RegisterModelDiscovery("synthetic-adapter", (_, _, _) =>
        Task.FromResult(new PublicModelPage([new("adapter", "adapter-model")], true)));

    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.Logging.ClearProviders();
    builder.WebHost.UseKestrel(options => { options.Limits.MaxRequestBodySize = 0; options.Listen(IPAddress.Loopback, 0); });
    await using var app = builder.Build();
    InstallationManagementApi.MapWithInfrastructure(app, identity, journal, config, null, _ => Task.FromResult(true),
        _ => CryptoEvidence.VerifiedClassical, registry, _ => model, null, references, null, null, modelCatalogue: catalogue);
    await app.StartAsync();
    var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(15) };

    var credentialRoute = "/api/v1/platform/credential-references/" + selected.Reference;
    var custodyRoute = credentialRoute + "/custody-verification";
    var selectionRoute = credentialRoute + "/operations";
    var operation = Guid.NewGuid();
    string Command(string action, string? receipt = null, Guid? version = null) =>
        JsonSerializer.Serialize(new { operation, action, expectedVersion = version ?? credentialVersion, expectedReceipt = receipt ?? selected.Receipt });
    File.Move(secretPath, secretPath + ".held");
    Check((await Send(selectionRoute, request: Command("validate-selection"))).Body.Contains("selection-validated"),
        "Legacy selection validation does not require private custody");
    Check(await Send(custodyRoute, request: Command("validate-custody")) == (503, ""),
        "Absent private custody produces no affirmative receipt");
    File.Move(secretPath + ".held", secretPath);
    var verified = await Send(custodyRoute, request: Command("validate-custody"));
    using (var document = JsonDocument.Parse(verified.Body))
    {
        var result = document.RootElement;
        Check(verified.Code == 200 && result.GetProperty("state").GetString() == "custody-verified" &&
            result.GetProperty("operation").GetGuid() == operation && result.GetProperty("version").GetGuid() == credentialVersion &&
            result.GetProperty("upstreamValidity").GetString() == "unknown", "Scoped custody proof confirms the selected version and explicitly keeps upstream validity unknown");
    }
    Check(!new[] { secret, gateway.CredentialVariable, folder.FullName, commitment, endpoint, modelRevision }.Any(verified.Body.Contains) &&
        journal.Rows.Any(row => row.Request == operation && row.Actor == actor && row.Adapter == GovernanceAdapter.Credentials &&
            row.Outcome == GovernanceOutcome.Resolved && row.ArtifactDigest == Hash(Encoding.UTF8.GetBytes(verified.Body))),
        "Custody response stays redacted and the journal seals the exact public response");
    Check(await Send(custodyRoute, request: Command("validate-custody", new string('1', 64))) == (409, "") &&
        await Send(custodyRoute, request: Command("validate-custody", version: Guid.NewGuid())) == (409, ""),
        "Custody proof is bound to both expected receipt and version");
    Check((await Send(custodyRoute, "selection-only", Command("validate-custody"))).Code == 401 &&
        await Send(selectionRoute, request: Command("validate-custody")) == (400, ""),
        "Selection validation authority and route cannot verify private custody");
    Grants(operations.Where(value => value != InstallationManagementApi.VerifyCredentialCustody).ToArray());
    Check(await Send(custodyRoute, request: Command("validate-custody")) == (403, ""),
        "Private custody validation requires its independently granted installation purpose");
    Grants(operations);

    var path = "/api/v1/platform/providers/" + provider + "/models";
    var plain = await Send(path);
    var receipt = await Send(path + "/receipt");
    using (var document = JsonDocument.Parse(receipt.Body))
    {
        var result = document.RootElement;
        Check(plain.Code == 200 && receipt.Code == 200 && result.GetProperty("version").GetInt32() == 1 &&
            result.GetProperty("source").GetString() == "approved-catalogue" &&
            result.GetProperty("sourceRevision").GetGuid() == revision && result.GetProperty("models").GetArrayLength() == 2 &&
            result.GetProperty("observedAtUtc").GetDateTimeOffset() == pageAt && result.GetProperty("expiresAtUtc").GetDateTimeOffset() == pageExpiry,
            "Gateway discovery has an independent versioned source and exposes only approved metadata");
        var pageDigest = Hash(Encoding.UTF8.GetBytes(plain.Body));
        var digest = Hash(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"model-discovery-v1\n{deployment:D}\napproved-catalogue\n{revision:D}\n{pageAt:O}\n{pageExpiry:O}\n{pageDigest}")));
        Check(result.GetProperty("pageSha256").GetString() == pageDigest && result.GetProperty("receipt").GetString() == digest &&
            await Send(path + "/receipt") == receipt, "Versioned receipt binds exact legacy projection and remains stable for the same approved snapshot");
    }
    Check((await Send("/api/v1/platform/providers/synthetic-adapter/models/receipt")).Body.Contains("registered-adapter"),
        "Typed discovery adapters can produce versioned receipts without an installed metadata artifact");
    Check((await Send(path + "/receipt", "reader")).Code == 401 &&
        (await Send(path + "/receipt", "discoverer")).Code == 403, "Versioned disclosure requires both independent client scopes");
    Grants([InstallationManagementApi.DiscoverModels]);
    Check(await Send(path + "/receipt") == (403, ""), "Versioned disclosure requires the separate current installation read grant");
    Grants(operations);
    Check(await Send(path + "/receipt", request: "{}") == (400, ""), "Versioned discovery rejects caller-supplied parameters");

    using var relay = new HttpClient(new Loopback(address));
    var output = new StringWriter();
    var cli = new EngineerClient(relay, new Uri("https://install.invalid/"), output);
    cli.SignIn("operator");
    Check(await cli.ExecuteAsync(["platform", "models-receipt", provider], true, true) == 0 &&
        await cli.ExecuteAsync(["platform", "verify-credential-custody", operation.ToString("D"), selected.Reference,
            credentialVersion.ToString("D"), selected.Receipt], true, true) == 0 &&
        output.ToString().Contains("approved-catalogue") && output.ToString().Contains("custody-verified"),
        "Engineer CLI obtains both exact new receipts through the authorized Kestrel endpoints");

    var calls = 0;
    var capabilities = registry.ListRegistered().Single(item => item.Capabilities.ProviderId == provider).Capabilities;
    var adapter = new GatewayInferenceProvider(gateway, capabilities,
        () => new SyntheticGateway(() => calls++)) { EpochCredentials = custody };
    var providerScope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), actor, Guid.NewGuid(), "task", "version");
    var request = ExecutionRequest.ForPureInference("synthetic input", model, TimeSpan.FromSeconds(1)) with
    {
        AuthorityExpiresAt = clock.Now.AddMinutes(1)
    };
    // Match the synthetic scheduler binding used in the existing isolated provider-epoch check.
    typeof(ExecutionRequest).GetProperty(nameof(ExecutionRequest.ScheduledScope))!.SetValue(request, providerScope);
    var requirements = new TaskExecutionRequirements(ExecutionMode.PureInference);
    Check((await adapter.ExecuteAsync(request with { Model = "unqualified-model" }, requirements, null)).Status == ExecutionStatus.PolicyUnavailable &&
        calls == 0, "A metadata-only model cannot be used in the execution adapter");
    _ = await adapter.ExecuteAsync(request, requirements, null);
    Check(calls == 1, "Current exact independently qualified model reaches the synthetic installed gateway");
    var withdrawAtLaunch = new GatewayInferenceProvider(gateway, capabilities, () =>
    {
        File.Move(qualificationPath, qualificationPath + ".withdrawn");
        return new SyntheticGateway(() => calls++);
    }) { EpochCredentials = custody };
    Check((await withdrawAtLaunch.ExecuteAsync(request, requirements, null)).Status == ExecutionStatus.PolicyUnavailable &&
        calls == 1, "Withdrawal during transport construction refuses the gateway launch");
    File.Move(qualificationPath + ".withdrawn", qualificationPath);
    Check(!gateway.Current, "Restoring withdrawn bytes cannot reopen a running model admission");
    Check(await Send(custodyRoute, request: Command("validate-custody")) == (503, "") &&
        await Send(path + "/receipt") == receipt, "Independent qualification withdrawal blocks custody validation without granting or editing discovery");
    var restarted = Gateway();
    var refreshed = Qualification(restarted, modelRevision, clock.Now.AddMinutes(4));
    restarted.RequireModelQualification(refreshed.Bind(restarted));
    Check(restarted.Current && restarted.EvidenceDigest == gateway.EvidenceDigest, "Independent qualification can be renewed without replacing the selected gateway evidence");
    clock.Now = clock.Now.AddMinutes(4);
    Check(!restarted.Current && catalogue.Current(), "Qualification expiration is independent of catalogue expiration");

    journal.BeforeAppend = decision =>
    {
        if (decision.Outcome == GovernanceOutcome.Unconfirmed && decision.ArtifactDigest == Hash(Encoding.UTF8.GetBytes(receipt.Body)))
            File.Move(cataloguePath, cataloguePath + ".withdrawn");
    };
    Check(await Send(path + "/receipt") == (403, ""), "Catalogue withdrawal after evidence append suppresses disclosure");
    File.Move(cataloguePath + ".withdrawn", cataloguePath);
    journal.BeforeAppend = null;
    Check(await Send(path + "/receipt") == (503, "") && await Send(path) == (503, ""),
        "A withdrawn catalogue remains unavailable for both routes despite restoration of old bytes");
    await app.StopAsync();
    Console.WriteLine($"Provider model lifecycle checks: {count} passed, 0 failed, 0 skipped.");

    void Grants(string[] granted)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment,
            grants = granted.Select(operation => new { principal = actor, operation }) });
        File.WriteAllBytes(grantPath, bytes);
        activation = InstallationGrantActivation.Activate(grantPath, deployment, activation, Hash(bytes)).ToString("D");
    }
    async Task<(int Code, string Body)> Send(string path, string token = "operator", string? request = null)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, path);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (request != null) message.Content = new StringContent(request, Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(message);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
finally
{
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_MODEL_DISCOVERY", null);
    folder.Delete(true);
}

void Check(bool expected, string description)
{
    if (!expected) throw new InvalidOperationException(description);
    Console.WriteLine("PASS " + description);
    count++;
}
void ExpectInvalid(Action action, string description)
{
    try { action(); }
    catch (InvalidDataException) { Check(true, description); return; }
    Check(false, description);
}
static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
ProviderModelQualifications Qualification(QualifiedGateway gateway, string reviewedModel, DateTimeOffset expires, string? digest = null)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment, qualifications = new[]
    {
        new { provider, model, modelRevision = reviewedModel, gatewayQualificationSha256 = digest ?? gateway.EvidenceDigest.ToLowerInvariant(),
            reviewSha256 = new string('b', 64), qualifiedAtUtc = clock.Now.AddMinutes(-1), expiresAtUtc = expires }
    } });
    File.WriteAllBytes(qualificationPath, bytes);
    return new(new(qualificationPath, Hash(bytes)), deployment);
}
QualifiedGateway Gateway()
{
    // Both simulated process starts use the same signed route and reviewed revision.
    var path = Path.Combine(folder.FullName, "signed-route.json");
    var anchor = Path.Combine(folder.FullName, "route-authority.der");
    if (!File.Exists(path))
    {
        var now = clock.Now;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        File.WriteAllBytes(anchor, key.ExportSubjectPublicKeyInfo());
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1, contract = "orchestrix-inference-v1", provider, model, modelRevision,
            funding = "local", endpoint, certificateSha256 = certificate, recipient = "synthetic-recipient",
            location = "inside", enforcement = "contained-offline-v1", healthy = true, modelReady = true,
            assessmentSha256 = new string('C', 64), localMemoryMiB = 256, maximumConcurrent = 1, priceVersion = "test-v1",
            currency = "USD", maximumUsd = 0, prepaidBalanceUsd = (decimal?)null, inputBytes = 4096, inputTokens = 4096,
            outputTokens = 128, outputBytes = 512, verifiedAt = now, statusExpiresAt = now.AddMinutes(8), expiresAt = now.AddMinutes(10),
            observations = new[] { "one", "two" }.Select(fixture => new { fixture, reviewVersion = "v1", reviewedAt = now, latencyMs = 1, totalTokens = 2, passed = true })
        });
        var signature = key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(new { version = 1, algorithm = "ES256", payload, signature }));
    }
    return QualifiedGateway.Load(path, anchor, clock);
}

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    internal DateTimeOffset Now = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

sealed class Links(Guid actor) : IApiIdentityLinks
{
    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuer == "fixture" && subject == "reviewer" ? new(actor, ApiIdentityKind.User) : null;
}

sealed class FixtureIssuer : IApiIssuerAdapter
{
    public string Issuer => "fixture";
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        string[] scopes = bearer switch
        {
            "operator" => ["platform:providers:read", "platform:providers:discover", "platform:credentials:read", "platform:credentials:validate", "platform:credentials:verify-custody"],
            "selection-only" => ["platform:providers:read", "platform:credentials:read", "platform:credentials:validate"],
            "reader" => ["platform:providers:read", "platform:credentials:read"],
            "discoverer" => ["platform:providers:discover"],
            _ => []
        };
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return scopes.Length == 0 ? null :
            new(Issuer, "reviewer", "management", scopes.ToImmutableArray(), now, now, now.AddMinutes(2), CryptoEvidence.VerifiedClassical);
    }
}

sealed class Journal : IGovernanceDecisionJournal
{
    internal Action<GovernanceAttribution>? BeforeAppend;
    internal ConcurrentQueue<GovernanceAttribution> Rows { get; } = new();
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution entry, SecurityDecision classification, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        BeforeAppend?.Invoke(entry);
        Rows.Enqueue(entry);
        return Task.CompletedTask;
    }
}

sealed class SyntheticGateway(Action begin) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        begin();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }
}

sealed class Loopback(Uri address) : HttpMessageHandler
{
    private readonly HttpClient local = new(new SocketsHttpHandler { UseProxy = false });
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var forwarded = new HttpRequestMessage(request.Method, new Uri(address, request.RequestUri!.PathAndQuery));
        forwarded.Headers.Authorization = request.Headers.Authorization;
        if (request.Content != null)
        {
            forwarded.Content = new ByteArrayContent(await request.Content.ReadAsByteArrayAsync(token));
            forwarded.Content.Headers.ContentType = request.Content.Headers.ContentType;
        }
        return await local.SendAsync(forwarded, token);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) local.Dispose();
        base.Dispose(disposing);
    }
}
