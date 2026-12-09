using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Connections.Features;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var root = Directory.CreateTempSubdirectory("installation-trust-");
var deployment = Guid.NewGuid();
var principal = Guid.NewGuid();
var grantFile = Path.Combine(root.FullName, "grants.json");
var activation = InstallationGrantActivation.First;
const string operation = "installation.trust.read";
const string route = "/api/v1/platform/trust";
var count = 0;

void Check(bool accepted, string name)
{
    if (!accepted) throw new InvalidDataException(name);
    count++;
    Console.WriteLine("PASS " + name);
}

void Grant(params string[] grants)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment,
        grants = grants.Select(op => new { principal, operation = op }) });
    File.WriteAllBytes(grantFile + ".new", bytes);
    File.Move(grantFile + ".new", grantFile, overwrite: true);
    activation = InstallationGrantActivation.Activate(grantFile, deployment, activation,
        Convert.ToHexStringLower(SHA256.HashData(bytes))).ToString("D");
}

try
{
    Grant(operation);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", grantFile);
    var actor = new Identity(principal, Guid.NewGuid());
    var policy = new ApiTokenPolicy(TimeSpan.FromMinutes(2), CryptoRequirement.Classical, CryptoRequirement.Classical);
    ManagementIdentity IdentityWith(ApiTokenPolicy selected) =>
        new(new ScopedApiIdentity(actor, selected, TimeProvider.System), [actor], "management");
    var config = ManagementOperationalConfiguration.Read(name => name.EndsWith("DEPLOYMENT_ID", StringComparison.Ordinal)
        ? deployment.ToString("D") : null);
    var journal = new Journal();
    Action? beforeWrite = null;

    async Task<(WebApplication App, HttpClient Http)> Serve(ManagementIdentity identity, RuntimeTelemetry? telemetry,
        SslProtocols protocol = SslProtocols.Tls12)
    {
        var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            // Native TLS certificate custody and negotiation belong to the installed fixture.
            context.Features.Set<ITlsHandshakeFeature>(new Handshake(protocol));
            context.Response.OnStarting(() => { beforeWrite?.Invoke(); return Task.CompletedTask; });
            await next(context);
            telemetry?.ObserveAccess(context.Response.StatusCode);
        });
        InstallationManagementApi.Map(app, identity, journal, config, telemetry, _ => Task.FromResult(true),
            ManagementHost.Transport, null, _ => null);
        await app.StartAsync(timeout.Token);
        var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(url) };
        return (app, client);
    }

    async Task<(int Status, byte[] Bytes, bool NoStore)> Fetch(HttpClient http, string token = "operator", string path = route,
        HttpMethod? method = null, HttpContent? content = null)
    {
        using var outbound = new HttpRequestMessage(method ?? HttpMethod.Get, path) { Content = content };
        outbound.Headers.Authorization = new("Bearer", token);
        using var response = await http.SendAsync(outbound, timeout.Token);
        return ((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync(timeout.Token),
            response.Headers.CacheControl?.NoStore == true);
    }

    static string? Text(JsonElement data, string group, string leaf) => data.GetProperty(group).GetProperty(leaf).GetString();
    static JsonElement Body(byte[] bytes) => JsonSerializer.Deserialize<JsonElement>(bytes);
    var direct = await Serve(IdentityWith(policy), null);
    await using (direct.App)
    using (direct.Http)
    {
        var result = await Fetch(direct.Http);
        var page = Body(result.Bytes);
        Check(result.Status == 200 && result.NoStore && result.Bytes.Length <= 512 && page.GetProperty("version").GetInt32() == 1 &&
            page.GetProperty("policy").GetProperty("version").GetInt32() == 1 &&
            Text(page, "policy", "transportRequirement") == "Classical" && Text(page, "policy", "signatureRequirement") == "Classical",
            "read reflects the actual effective policy and has a bounded no-store response");
        Check(Text(page, "transport", "source") == "worker-listener" && Text(page, "transport", "workerTlsVersion") == "TLS 1.2" &&
            Text(page, "transport", "keyEstablishmentEvidence") == "VerifiedClassical" &&
            Text(page, "transport", "policyAssessment") == "MeetsPolicy" &&
            page.GetProperty("requestTokenSignatureAssessment").GetString() == "MeetsPolicy",
            "identity transport projection uses the trusted handshake feature for TLS 1.2");
        Check(Text(page, "access", "state") == "unavailable" && Text(page, "access", "http401") == null &&
            Text(page, "access", "http403") == null && Text(page, "access", "observedAtUtc") == null,
            "unavailable sampler leaves counters and time unknown");
        Check(page.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).SequenceEqual(
                new[] { "access", "policy", "requestTokenSignatureAssessment", "transport", "version" }) &&
            page.GetProperty("transport").EnumerateObject().Count() == 4 &&
            !System.Text.Encoding.UTF8.GetString(result.Bytes).Contains("private-fixture"),
            "response excludes peers, certificate names, identities and unbound handshake details");

        var digest = Convert.ToHexStringLower(SHA256.HashData(result.Bytes));
        for (var attempt = 0; attempt < 25 && !journal.Records.Any(row =>
            row.ArtifactDigest == digest && row.Outcome == GovernanceOutcome.Resolved); attempt++)
            await Task.Delay(10, timeout.Token);
        var matching = journal.Records.Where(row => row.ArtifactDigest == digest).Select(row => row.Outcome).ToArray();
        Check(matching.SequenceEqual(new[] { GovernanceOutcome.Unconfirmed, GovernanceOutcome.Resolved }) &&
            journal.Records.Where(row => row.ArtifactDigest == digest).All(row => row.Actor == principal && row.Deployment == deployment),
            "journal binds exact payload and canonical recipient to intent and handoff");
        Check((await Fetch(direct.Http, "scope-only")).Status == 403 && (await Fetch(direct.Http, "workspace-admin")).Status == 401 &&
            (await Fetch(direct.Http, new string('a', 64))).Status == 401,
            "grant and scope gate independently from workspace administration and machine credentials");
        Check((await Fetch(direct.Http, path: route + "?detail=peer")).Status == 400 &&
            (await Fetch(direct.Http, content: new StringContent("unexpected"))).Status == 400 &&
            (await Fetch(direct.Http, method: HttpMethod.Put)).Status == 405, "selectors, request bodies and mutations are refused");
        var capabilities = Body((await Fetch(direct.Http, path: "/api/v1/session/capabilities")).Bytes);
        Check(capabilities.GetProperty("installationGrants").EnumerateArray().Single().GetProperty("operation").GetString() == operation,
            "current trust read is advertised without workspace selection");

        journal.OnIntent = () => Grant("installation.observability.read");
        Check((await Fetch(direct.Http)).Status == 403, "grant changes between intent and handoff deny disclosure");
        Grant(operation);
        beforeWrite = () => actor.Revoked = true;
        try { Check((await Fetch(direct.Http)).Bytes.Length == 0, "late token withdrawal suppresses data"); }
        catch (HttpRequestException) { Check(true, "late token withdrawal aborts data handoff"); }
        beforeWrite = null;
        actor.Revoked = false;
        journal.Offline = true;
        Check((await Fetch(direct.Http)).Status == 503, "journal outage prevents returning trust data");
        journal.Offline = false;
    }

    using var sampler = new RuntimeTelemetry(new(1, 1, 8, 16, 1, 1, deployment, null), root.FullName, 0, null, null, () => []);
    var sampled = await Serve(IdentityWith(policy), sampler, SslProtocols.Tls13);
    await using (sampled.App)
    using (sampled.Http)
    {
        var awaiting = Body((await Fetch(sampled.Http)).Bytes);
        Check(Text(awaiting, "access", "state") == "awaiting-sample" && Text(awaiting, "access", "http401") == null &&
            Text(awaiting, "access", "http403") == null && Text(awaiting, "access", "observedAtUtc") == null,
            "an enabled sampler before its first observation does not fabricate zeros");
        Check(Text(awaiting, "transport", "workerTlsVersion") == "TLS 1.3" &&
            Text(awaiting, "transport", "keyEstablishmentEvidence") == "VerifiedClassical",
            "TLS 1.3 does not imply a hybrid key establishment claim");
        await sampler.StartAsync(timeout.Token);
        for (var attempt = 0; attempt < 40 && sampler.Read() == null; attempt++) await Task.Delay(25, timeout.Token);
        var zero = Body((await Fetch(sampled.Http)).Bytes);
        Check(Text(zero, "access", "state") == "current" && Text(zero, "access", "http401") == "0" &&
            Text(zero, "access", "http403") == "0", "sampled zeros remain distinguishable from unknown");

        Check((await Fetch(sampled.Http, "unknown")).Status == 401 &&
            (await Fetch(sampled.Http, "workspace-admin")).Status == 401 &&
            (await Fetch(sampled.Http, "scope-only")).Status == 403 &&
            (await Fetch(sampled.Http, path: route + "?unsupported")).Status == 400, "fixture produces the exact independent HTTP statuses");
        for (var attempt = 0; attempt < 80 && sampler.Read() is not { AuthenticationDenials: 2, AuthorizationDenials: 1 }; attempt++)
            await Task.Delay(25, timeout.Token);
        var retained = Body((await Fetch(sampled.Http)).Bytes);
        Check(Text(retained, "access", "state") == "current" && Text(retained, "access", "http401") == "2" &&
            Text(retained, "access", "http403") == "1" &&
            DateTimeOffset.Parse(Text(retained, "access", "observedAtUtc")!).Offset == TimeSpan.Zero,
            "actual runtime sampler supplies only the two counted HTTP status values");

        var output = new StringWriter();
        using var cliTransport = new HttpClient(new LocalTransport(sampled.Http));
        var cli = new EngineerClient(cliTransport, new Uri("https://management.invalid/"), output);
        cli.SignIn("operator");
        var code = await cli.ExecuteAsync(["platform", "trust"], true, true);
        var cliData = JsonSerializer.Deserialize<JsonElement>(output.ToString()).GetProperty("data");
        Check(code == 0 && Text(cliData, "access", "http401") == "2" && Text(cliData, "access", "http403") == "1" &&
            Text(cliData, "transport", "workerTlsVersion") == "TLS 1.3",
            "CLI uses the same unscoped route and retains authoritative counters");

        await sampler.StopAsync(timeout.Token);
        await Task.Delay(sampler.ObservationFreshness + TimeSpan.FromMilliseconds(50), timeout.Token);
        var stale = Body((await Fetch(sampled.Http)).Bytes);
        Check(Text(stale, "access", "state") == "stale" && Text(stale, "access", "http401") == "2" &&
            Text(stale, "access", "http403") == "1", "stale sample remains explicit and preserves its original values");
    }

    var strict = await Serve(IdentityWith(policy with { Transport = CryptoRequirement.HybridRequired }), null);
    await using (strict.App)
    using (strict.Http)
    {
        Check((await Fetch(strict.Http)).Status == 401, "classical direct transport fails the stronger installed transport policy");
    }
}
finally
{
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    root.Delete(recursive: true);
}
Console.WriteLine($"Installation trust checks: {count} passed, 0 failed, 0 skipped.");

sealed class Identity(Guid principal, Guid outsider) : IApiIdentityLinks, IApiIssuerAdapter
{
    public string Issuer => "trust-fixture";
    public bool Revoked { get; set; }

    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == Issuer && !Revoked
        ? new(subject == "scope-only" ? outsider : principal, ApiIdentityKind.User) : null;

    public VerifiedApiToken? VerifyAccessToken(string token)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return token switch
        {
            "operator" or "scope-only" => new(Issuer, token, "management", ["identity:read", "platform:trust:read"],
                now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical),
            "workspace-admin" => new(Issuer, token, "management", ["identity:read", "workspace:admin", "platform:observe"],
                now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical),
            _ => null
        };
    }
}

sealed class Journal : IGovernanceDecisionJournal
{
    public System.Collections.Concurrent.ConcurrentQueue<GovernanceAttribution> Records { get; } = new();
    public Action? OnIntent { get; set; }
    public bool Offline { get; set; }

    public Task RecordGovernanceDecisionAsync(GovernanceAttribution row, SecurityDecision classification, CancellationToken token)
    {
        if (Offline) throw new IOException("Synthetic journal outage");
        Records.Enqueue(row);
        if (row.Outcome == GovernanceOutcome.Unconfirmed)
        {
            var action = OnIntent;
            OnIntent = null;
            action?.Invoke();
        }
        return Task.CompletedTask;
    }
}

sealed record Handshake(SslProtocols Protocol) : ITlsHandshakeFeature
{
    public string HostName => "private-fixture";
    [Obsolete("Required by the handshake feature interface.")]
    public CipherAlgorithmType CipherAlgorithm => CipherAlgorithmType.None;
    public int CipherStrength => 0;
    [Obsolete("Required by the handshake feature interface.")]
    public HashAlgorithmType HashAlgorithm => HashAlgorithmType.None;
    public int HashStrength => 0;
    [Obsolete("Required by the handshake feature interface.")]
    public ExchangeAlgorithmType KeyExchangeAlgorithm => ExchangeAlgorithmType.None;
    public int KeyExchangeStrength => 0;
}

sealed class LocalTransport(HttpClient local) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var forwarded = new HttpRequestMessage(request.Method, new Uri(local.BaseAddress!, request.RequestUri!.PathAndQuery));
        forwarded.Headers.Authorization = request.Headers.Authorization;
        return await local.SendAsync(forwarded, token);
    }
}
