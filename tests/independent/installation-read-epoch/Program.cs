using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

const string TrustRoute = "/api/v1/platform/trust";
const string ConfigurationRoute = "/api/v1/platform/configuration";
const string CapabilitiesRoute = "/api/v1/session/capabilities";
const string GrantVariable = "ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE";
var root = Directory.CreateTempSubdirectory("installation-read-epoch-");
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
var fixture = new FixtureIdentity(Guid.NewGuid());
var identity = new ManagementIdentity(new ScopedApiIdentity(fixture,
    new(TimeSpan.FromMinutes(2), CryptoRequirement.Classical, CryptoRequirement.Classical),
    TimeProvider.System), [fixture], FixtureIdentity.Resource);
var deployment = Guid.NewGuid();
var config = ManagementOperationalConfiguration.Read(name => name.EndsWith("DEPLOYMENT_ID", StringComparison.Ordinal)
    ? deployment.ToString("D") : null);
var marker = Path.Combine(root.FullName, "credential-epoch.json");

try
{
    var grantPath = Path.Combine(root.FullName, "grants.json");
    var declared = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment,
        grants = new[] { "installation.trust.read", "installation.configuration.read" }
            .Select(operation => new { principal = fixture.Principal, operation }) });
    File.WriteAllBytes(grantPath, declared);
    InstallationGrantActivation.Activate(grantPath, deployment, InstallationGrantActivation.First, Digest(declared));
    Environment.SetEnvironmentVariable(GrantVariable, grantPath);

    foreach (var (route, property) in new[] { (TrustRoute, "transport"), (ConfigurationRoute, "admissionEnabled") })
    {
        var epoch = OpenEpoch();
        var journal = new FixtureJournal();
        await using var app = await Start(epoch, journal);
        var response = await Request(app, route);
        using var body = JsonDocument.Parse(response.Body);
        Require(response.Status == HttpStatusCode.OK && body.RootElement.TryGetProperty(property, out _),
            "Current TLS epoch did not admit the valid projection.");
        var resolved = await journal.Resolved.Task.WaitAsync(deadline.Token);
        Require(resolved.Actor == fixture.Principal && resolved.Deployment == deployment &&
            resolved.ArtifactDigest == Digest(response.Body) &&
            journal.Phases(resolved.Request).SequenceEqual(new[] { GovernanceOutcome.Allowed,
                GovernanceOutcome.Unconfirmed, GovernanceOutcome.Resolved }),
            "The acknowledged records did not bind the actual current projection.");
        Console.WriteLine($"PASS current TLS-only epoch admits and records {route}");
    }

    foreach (var route in new[] { TrustRoute, ConfigurationRoute })
    {
        var epoch = OpenEpoch();
        var journal = new FixtureJournal(blockReceipt: true);
        await using var app = await Start(epoch, journal);
        var pending = Request(app, route);
        var receipt = await journal.Receipt.Task.WaitAsync(deadline.Token);
        Require(!pending.IsCompleted && epoch.Current(), "Read did not await its pre-write receipt.");
        ReplaceEpoch(generation: 2);
        var scope = route == TrustRoute ? "platform:trust:read" : "platform:configuration:read";
        Require(identity.Authorize("Bearer operator", scope, ApiIdentityKind.User, CryptoEvidence.VerifiedClassical)
            is not null, "The withdrawal also changed token authority.");
        journal.Acknowledge.TrySetResult();
        var response = await pending;
        Require(response.Status == HttpStatusCode.Forbidden && response.Body.Length == 0 &&
            journal.Phases(receipt.Request).SequenceEqual(new[] { GovernanceOutcome.Allowed,
                GovernanceOutcome.Unconfirmed, GovernanceOutcome.Denied }),
            "A withdrawn TLS-only epoch disclosed or resolved an already-admitted read.");
        Require(!epoch.Current() && (await Request(app, route)).Status == HttpStatusCode.Unauthorized,
            "A withdrawn running epoch accepted another read.");
        Console.WriteLine($"PASS awaiting journal acknowledgment isolates withdrawn TLS-only epoch for {route}");
    }

    Environment.SetEnvironmentVariable(GrantVariable, null);
    await using (var standalone = await Start(null, null))
    {
        var response = await Request(standalone, CapabilitiesRoute);
        Require(response.Status == HttpStatusCode.OK && IsStandalone(response.Body), "The standalone wire response changed.");
    }
    var standaloneEpoch = OpenEpoch();
    await using (var standalone = await Start(standaloneEpoch, null, () => ReplaceEpoch(generation: 2)))
    {
        var response = await Request(standalone, CapabilitiesRoute);
        Require(response.Status == HttpStatusCode.OK && IsStandalone(response.Body),
            "The configured current TLS epoch did not preserve standalone capabilities.");
        var wire = await WithdrawAtResponseStart(standalone);
        var endOfHeaders = wire.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        Require(!standaloneEpoch.Current() && (endOfHeaders < 0 || wire.Length == endOfHeaders + 4),
            "A standalone response handed over body bytes after TLS epoch withdrawal.");
    }
    Console.WriteLine("PASS standalone capabilities retain their wire schema and fence withdrawal at body handoff");
    Console.WriteLine("Installation read epoch checks: 5 passed, 0 failed, 0 skipped.");
}
finally
{
    Environment.SetEnvironmentVariable(GrantVariable, null);
    root.Delete(recursive: true);
}

CredentialEpochFence OpenEpoch()
{
    var bytes = ReplaceEpoch(generation: 1);
    var epoch = new CredentialEpochFence(marker, Digest(bytes));
    Require(epoch.Selects("management-tls") && !epoch.Selects("oidc"), "The fixture epoch must control only TLS.");
    return epoch;
}

byte[] ReplaceEpoch(int generation)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, generation, phase = "active",
        artifacts = new Dictionary<string, string> { ["management-tls"] = Digest(Encoding.UTF8.GetBytes($"fixture TLS {generation}")) } });
    File.WriteAllBytes(marker + ".next", bytes);
    File.Move(marker + ".next", marker, overwrite: true);
    return bytes;
}

bool IsStandalone(byte[] bytes)
{
    using var body = JsonDocument.Parse(bytes);
    var page = body.RootElement;
    return page.GetProperty("principal").GetGuid() == fixture.Principal &&
        page.GetProperty("identityKind").GetString() == "user" && page.GetProperty("authorizationVersion").GetInt32() == 1 &&
        page.GetProperty("installationGrants").GetArrayLength() == 0;
}

async Task<WebApplication> Start(CredentialEpochFence? epoch, FixtureJournal? journal, Action? withdrawAtStart = null)
{
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
    var app = builder.Build();
    app.Use(async (context, next) =>
    {
        context.Features.Set<ITlsHandshakeFeature>(new FixtureHandshake());
        if (withdrawAtStart is not null && context.Request.Headers.ContainsKey("Fixture-Withdraw-At-Start"))
            context.Response.OnStarting(() =>
            {
                withdrawAtStart();
                return Task.CompletedTask;
            });
        await next(context);
    });
    InstallationManagementApi.MapWithInfrastructure(app, identity, journal, config, null, _ => Task.FromResult(true),
        ManagementHost.Transport, null, _ => null, null, null, null, null, currentEpoch: epoch is null ? null : epoch.Current);
    await app.StartAsync(deadline.Token);
    return app;
}

async Task<(HttpStatusCode Status, byte[] Body)> Request(WebApplication app, string route)
{
    using var message = new HttpRequestMessage(HttpMethod.Get, Address(app) + route);
    message.Headers.Authorization = new("Bearer", "operator");
    using var response = await http.SendAsync(message, deadline.Token);
    return (response.StatusCode, await response.Content.ReadAsByteArrayAsync(deadline.Token));
}

async Task<string> WithdrawAtResponseStart(WebApplication app)
{
    var address = new Uri(Address(app));
    using var socket = new TcpClient();
    await socket.ConnectAsync(IPAddress.Loopback, address.Port, deadline.Token);
    await using var stream = socket.GetStream();
    var request = $"GET {CapabilitiesRoute} HTTP/1.1\r\nHost: {address.Authority}\r\nAuthorization: Bearer operator\r\n" +
        "Fixture-Withdraw-At-Start: yes\r\nConnection: close\r\n\r\n";
    await stream.WriteAsync(Encoding.ASCII.GetBytes(request), deadline.Token);
    using var bytes = new MemoryStream();
    try { await stream.CopyToAsync(bytes, deadline.Token); }
    catch (IOException error) when (error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset }) { }
    return Encoding.ASCII.GetString(bytes.ToArray());
}

static string Address(WebApplication app) =>
    app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidDataException(message);
}

sealed class FixtureJournal(bool blockReceipt = false) : IGovernanceDecisionJournal
{
    private readonly ConcurrentQueue<GovernanceAttribution> records = new();
    internal TaskCompletionSource<GovernanceAttribution> Receipt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource<GovernanceAttribution> Resolved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Acknowledge { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token)
    {
        records.Enqueue(decision);
        if (decision.Outcome == GovernanceOutcome.Resolved) Resolved.TrySetResult(decision);
        if (decision.Outcome == GovernanceOutcome.Unconfirmed)
        {
            Receipt.TrySetResult(decision);
            if (blockReceipt) await Acknowledge.Task.WaitAsync(token);
        }
    }

    internal IEnumerable<GovernanceOutcome> Phases(Guid request) =>
        records.Where(row => row.Request == request).Select(row => row.Outcome);
}

sealed class FixtureIdentity(Guid principal) : IApiIdentityLinks, IApiIssuerAdapter
{
    internal const string Resource = "fixture-installation";
    internal Guid Principal => principal;
    public string Issuer => "fixture-issuer";

    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuer == Issuer && subject == "operator" ? new(principal, ApiIdentityKind.User) : null;

    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return bearer == "operator" ? new(Issuer, bearer, Resource,
            ["platform:trust:read", "platform:configuration:read", "identity:read"],
            now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical) : null;
    }
}

sealed class FixtureHandshake : ITlsHandshakeFeature
{
    public SslProtocols Protocol => SslProtocols.Tls12;
    [Obsolete] public CipherAlgorithmType CipherAlgorithm => CipherAlgorithmType.None;
    public int CipherStrength => 0;
    [Obsolete] public HashAlgorithmType HashAlgorithm => HashAlgorithmType.None;
    public int HashStrength => 0;
    [Obsolete] public ExchangeAlgorithmType KeyExchangeAlgorithm => ExchangeAlgorithmType.None;
    public int KeyExchangeStrength => 0;
}
