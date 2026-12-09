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

const string provider = "qualification-fixture/signed";
const string model = "model-v1";
const string revision = "reviewed-v1";
const string readPath = "/api/v1/platform/providers/model-qualification";
const string endpoint = "https://127.0.0.1:28443/v1/dispatch";
var requestPath = readPath + "?provider=" + Uri.EscapeDataString(provider);
var root = Directory.CreateTempSubdirectory("provider-qualification-read");
var now = DateTimeOffset.UtcNow;
var deployment = Guid.NewGuid();
var actor = Guid.NewGuid();
var grantPath = Path.Combine(root.FullName, "grants.json");
var approvalPath = Path.Combine(root.FullName, "approval.json");
var activation = InstallationGrantActivation.First;
var count = 0;
try
{
    Grant(InstallationManagementApi.Providers);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", grantPath);
    var gateway = Route();
    var proof = JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 1, deployment, qualifications = new[]
        {
            new { provider, model, modelRevision = revision, gatewayQualificationSha256 = gateway.EvidenceDigest.ToLowerInvariant(),
                reviewSha256 = new string('b', 64), qualifiedAtUtc = now, expiresAtUtc = now.AddMinutes(2) }
        }
    });
    File.WriteAllBytes(approvalPath, proof);
    var approval = new ProviderModelQualifications(new(approvalPath, Hash(proof)), deployment);
    gateway.RequireModelQualification(approval.Bind(gateway));

    await using var registry = new ProviderRegistry();
    gateway.Register(registry);
    var journal = new Observer();
    var identity = new ManagementIdentity(new(new Links(actor), new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical,
        CryptoRequirement.Classical), TimeProvider.System), [new Issuer()], "management");
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.Logging.ClearProviders();
    builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
    await using var app = builder.Build();
    var config = ManagementOperationalConfiguration.Read(name =>
        name == "ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID" ? deployment.ToString("D") : null);
    InstallationManagementApi.MapWithInfrastructure(app, identity, journal, config, null, _ => Task.FromResult(true),
        _ => CryptoEvidence.VerifiedClassical, registry, id => id == provider ? model : null, null, null, null, null,
        qualifiedRoute: id => id == provider ? gateway : null);
    await app.StartAsync();
    var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(10) };

    var listing = await Send("/api/v1/platform/providers");
    using (var json = JsonDocument.Parse(listing.Body))
    {
        var row = json.RootElement.GetProperty("providers")[0];
        Check(listing.Code == 200 && row.GetProperty("modelQualificationAvailable").GetBoolean() &&
            !row.TryGetProperty("discoveryReceiptVersion", out _), "Registry capability advertises independent read without granting discovery");
    }
    Check(await Send(requestPath, "wrong-scope") == (401, ""), "Qualification read requires existing provider visibility scope");
    Check(await Send(readPath + "?provider=unknown") == (404, "") && await Send(readPath) == (400, "") &&
        await Send(requestPath + "&provider=other") == (400, "") &&
        await Send(requestPath + "&extra=1") == (400, ""), "Qualification rejects unknown providers and additional selectors");
    Grant();
    Check(await Send(requestPath) == (403, ""), "Current provider visibility grant is required");
    Grant(InstallationManagementApi.Providers);

    var fetched = await Send(requestPath);
    using (var json = JsonDocument.Parse(fetched.Body))
    {
        var observation = json.RootElement;
        Check(fetched.Code == 200 && observation.GetProperty("version").GetInt32() == 1 &&
            observation.GetProperty("provider").GetString() == provider && observation.GetProperty("model").GetString() == model &&
            observation.GetProperty("modelRevision").GetString() == revision && observation.GetProperty("status").GetString() == "current" &&
            observation.GetProperty("requirement").GetString() == "independent-review" &&
            observation.GetProperty("observedAtUtc").GetDateTimeOffset() == now, "Redacted read reports the actual independent gate and exact current model");
    }
    Check(!new[] { endpoint, approvalPath, gateway.EvidenceDigest, new string('b', 64) }.Any(fetched.Body.Contains) &&
        journal.Latest is {Actor:var caller, Outcome:GovernanceOutcome.Resolved} && caller == actor &&
        journal.Latest.ArtifactDigest == Hash(Encoding.UTF8.GetBytes(fetched.Body)), "Journal seals the delivered projection without forwarding provider-private evidence");

    using var relay = new HttpClient(new Local(address));
    var output = new StringWriter();
    var cli = new EngineerClient(relay, new Uri("https://fixture.invalid/"), output);
    cli.SignIn("provider-reader");
    Check(await cli.ExecuteAsync(["platform", "model-qualification", provider], true, true) == 0 &&
        output.ToString().Contains("independent-review"), "Engineer CLI reads the same encoded qualification resource");

    journal.OnRecord = decision =>
    {
        if (decision.Outcome == GovernanceOutcome.Unconfirmed &&
            decision.ArtifactDigest == Hash(Encoding.UTF8.GetBytes(fetched.Body)))
            File.Move(approvalPath, approvalPath + ".withdrawn");
    };
    Check(await Send(requestPath) == (403, ""), "Qualification withdrawal during journal wait suppresses a previously current projection");
    journal.OnRecord = null;
    var withdrawn = await Send(requestPath);
    Check(withdrawn.Code == 200 && withdrawn.Body.Contains("\"status\":\"unavailable\""),
        "Fresh read accurately reports the installed model when independent proof is unavailable");
    await app.StopAsync();
    Console.WriteLine($"Provider qualification disclosure: {count} passed, 0 failed, 0 skipped.");

    async Task<(int Code, string Body)> Send(string path, string token = "provider-reader")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
finally
{
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    root.Delete(true);
}
void Check(bool predicate, string label)
{
    if (!predicate) throw new InvalidOperationException(label);
    count++;
    Console.WriteLine("PASS " + label);
}
string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
void Grant(params string[] operations)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment,
        grants = operations.Select(operation => new { principal = actor, operation }) });
    File.WriteAllBytes(grantPath, bytes);
    activation = InstallationGrantActivation.Activate(grantPath, deployment, activation, Hash(bytes)).ToString("D");
}
QualifiedGateway Route()
{
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var trust = Path.Combine(root.FullName, "authority.der");
    File.WriteAllBytes(trust, key.ExportSubjectPublicKeyInfo());
    var payload = JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 1, contract = "orchestrix-inference-v1", provider, model, modelRevision = revision,
        funding = "local", endpoint, certificateSha256 = new string('A', 64), recipient = "fixture",
        location = "inside", enforcement = "contained-offline-v1", healthy = true, modelReady = true,
        assessmentSha256 = new string('B', 64), localMemoryMiB = 256, maximumConcurrent = 1, priceVersion = "fixture-v1",
        currency = "USD", maximumUsd = 0, prepaidBalanceUsd = (decimal?)null, inputBytes = 4096, inputTokens = 4096,
        outputTokens = 128, outputBytes = 512, verifiedAt = now, statusExpiresAt = now.AddMinutes(3), expiresAt = now.AddMinutes(5),
        observations = new[] { "first", "second" }.Select(fixture => new { fixture, reviewVersion = "v1", reviewedAt = now,
            latencyMs = 1, totalTokens = 3, passed = true })
    });
    var path = Path.Combine(root.FullName, "signed-route.json");
    var signature = key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(new { version = 1, algorithm = "ES256", payload, signature }));
    return QualifiedGateway.Load(path, trust, new FixedClock(now));
}
sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
sealed class Links(Guid actor) : IApiIdentityLinks
{
    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuer == "fixture" && subject == "operator" ? new(actor, ApiIdentityKind.User) : null;
}
sealed class Issuer : IApiIssuerAdapter
{
    string IApiIssuerAdapter.Issuer => "fixture";
    public VerifiedApiToken? VerifyAccessToken(string token)
    {
        var at = DateTimeOffset.UtcNow.AddSeconds(-1);
        var scope = token is "provider-reader" ? "platform:providers:read" : "platform:providers:discover";
        return new("fixture", "operator", "management", ImmutableArray.Create(scope), at, at, at.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}
sealed class Observer : IGovernanceDecisionJournal
{
    internal Action<GovernanceAttribution>? OnRecord;
    internal GovernanceAttribution? Latest;
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution entry, SecurityDecision classification, CancellationToken token)
    {
        OnRecord?.Invoke(entry);
        Latest = entry;
        return Task.CompletedTask;
    }
}
sealed class Local(Uri address) : HttpMessageHandler
{
    private readonly HttpClient client = new(new SocketsHttpHandler { UseProxy = false });
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var send = new HttpRequestMessage(request.Method, new Uri(address, request.RequestUri!.PathAndQuery));
        send.Headers.Authorization = request.Headers.Authorization;
        return await client.SendAsync(send, token);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) client.Dispose();
        base.Dispose(disposing);
    }
}
