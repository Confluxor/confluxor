using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var root = Directory.CreateTempSubdirectory("installation-queue-");
var deployment = Guid.NewGuid();
var actor = Guid.NewGuid();
var anotherActor = Guid.NewGuid();
var firstCheck = Guid.NewGuid();
var secondCheck = Guid.NewGuid();
var grantFile = Path.Combine(root.FullName, "grants.json");
var activation = InstallationGrantActivation.First;
const string operation = "installation.queue.read";
const string route = "/api/v1/platform/queue";
var assertions = 0;

void Check(bool condition, string name)
{
    if (!condition) throw new InvalidDataException(name);
    assertions++;
    Console.WriteLine("PASS " + name);
}

void Grant(params string[] operations)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment,
        grants = operations.Select(grant => new { principal = actor, operation = grant }) });
    File.WriteAllBytes(grantFile + ".new", bytes);
    File.Move(grantFile + ".new", grantFile, overwrite: true);
    activation = InstallationGrantActivation.Activate(grantFile, deployment, activation,
        Convert.ToHexStringLower(SHA256.HashData(bytes))).ToString("D");
}

try
{
    // Exercise real snapshot persistence before any HTTP or CLI assertions.
    using (var saved = new QueueState(root.FullName, 2))
    {
        saved.Start();
        Check(saved.Submit(firstCheck) == 202 && saved.Submit(secondCheck) == 202, "queue retains two checks");
        saved.ProcessOne(timeout.Token);
    }
    using var queue = new QueueState(root.FullName, 2);
    Check(queue.Find(firstCheck)?.State == "completed" && queue.Find(secondCheck)?.State == "queued",
        "reopened queue retains one completed and one queued diagnostic");
    Grant(operation);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", grantFile);
    var issuer = new Observer(actor, anotherActor);
    var identity = new ManagementIdentity(new(issuer,
        new(TimeSpan.FromMinutes(2), CryptoRequirement.Classical, CryptoRequirement.Classical), TimeProvider.System),
        [issuer], "management");
    var config = ManagementOperationalConfiguration.Read(key => key.EndsWith("DEPLOYMENT_ID", StringComparison.Ordinal)
        ? deployment.ToString("D") : null);
    var journal = new Journal();
    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
    await using var app = builder.Build();
    Action? atStart = null;
    app.Use(async (context, next) =>
    {
        context.Response.OnStarting(() => { atStart?.Invoke(); return Task.CompletedTask; });
        await next(context);
    });
    InstallationManagementApi.MapWithInfrastructure(app, identity, journal, config, null, _ => Task.FromResult(false),
        _ => CryptoEvidence.VerifiedClassical, null, _ => null, null, null, null, null, queue);
    await app.StartAsync(timeout.Token);
    var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = address };
    async Task<(HttpStatusCode Status, byte[] Bytes, bool NoStore)> Fetch(string token = "operator", string path = route,
        HttpMethod? method = null, HttpContent? body = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, path) { Content = body };
        request.Headers.Authorization = new("Bearer", token);
        using var response = await http.SendAsync(request, timeout.Token);
        return (response.StatusCode, await response.Content.ReadAsByteArrayAsync(timeout.Token),
            response.Headers.CacheControl?.NoStore == true);
    }

    var stopped = await Fetch();
    using var stoppedBody = JsonDocument.Parse(stopped.Bytes);
    Check(stopped.Status == HttpStatusCode.OK && !stoppedBody.RootElement.GetProperty("ready").GetBoolean() &&
        stoppedBody.RootElement.GetProperty("queuedChecks").GetInt32() == 1,
        "stopped queue exposes retained counts and its own readiness");
    queue.Start();
    var result = await Fetch();
    using var document = JsonDocument.Parse(result.Bytes);
    var page = document.RootElement;
    string[] keys = ["capacity", "completedChecks", "observedAtUtc", "queuedChecks", "ready", "version"];
    Check(result.Status == HttpStatusCode.OK && result.NoStore && result.Bytes.Length <= 256 &&
        page.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).SequenceEqual(keys) &&
        page.GetProperty("version").GetInt32() == 1 && page.GetProperty("ready").GetBoolean() &&
        page.GetProperty("capacity").GetInt32() == 2 && page.GetProperty("queuedChecks").GetInt32() == 1 &&
        page.GetProperty("completedChecks").GetInt32() == 1 && page.GetProperty("observedAtUtc").GetDateTimeOffset().Offset == TimeSpan.Zero,
        "exact bounded wire shape, private no-store response, and retained synthetic counts");
    var digest = Convert.ToHexStringLower(SHA256.HashData(result.Bytes));
    // The client can receive the bytes before the server has journaled the completed handoff.
    for (var attempt = 0; attempt < 25 && !journal.Rows.Any(row =>
        row.ArtifactDigest == digest && row.Outcome == GovernanceOutcome.Resolved); attempt++)
        await Task.Delay(10, timeout.Token);
    var handoff = journal.Rows.Where(row => row.ArtifactDigest == digest).ToArray();
    Check(handoff.Length == 2 && handoff[0].Outcome == GovernanceOutcome.Unconfirmed &&
        handoff[1].Outcome == GovernanceOutcome.Resolved && handoff[0].Request == handoff[1].Request &&
        handoff.All(row => row.Rule == GovernanceRule.OperationalMonitoring && row.Actor == actor && row.Deployment == deployment),
        "journal records exact response digest, canonical recipient and ordered disclosure outcomes");
    var capabilities = await Fetch(path: "/api/v1/session/capabilities");
    using var grants = JsonDocument.Parse(capabilities.Bytes);
    Check(grants.RootElement.GetProperty("installationGrants").EnumerateArray().Single().GetProperty("operation").GetString() == operation,
        "installation grant is advertised to the canonical authorized human without workspace selection");
    Check((await Fetch("observer")).Status == HttpStatusCode.Unauthorized &&
        (await Fetch("workspace-admin")).Status == HttpStatusCode.Forbidden &&
        (await Fetch(new string('a', 64))).Status == HttpStatusCode.Unauthorized,
        "generic observation scope, unrelated workspace administrator, and machine token cannot read");
    Check((await Fetch(path: route + "?receipt=" + firstCheck)).Status == HttpStatusCode.BadRequest &&
        (await Fetch(body: new StringContent("unexpected"))).Status == HttpStatusCode.BadRequest &&
        (await Fetch(method: HttpMethod.Put)).Status == HttpStatusCode.MethodNotAllowed,
        "query selectors, request body and mutation are refused");
    Check((await Fetch(path: route + "/" + secondCheck)).Status == HttpStatusCode.NotFound &&
        queue.Submit(Guid.NewGuid()) == 429, "diagnostic lookups stay absent and completed entries retain their capacity slots");

    using var relay = new HttpClient(new LocalTransport(address));
    var output = new StringWriter();
    var client = new EngineerClient(relay, new Uri("https://management.invalid/"), output);
    client.SignIn("operator");
    var cliExit = await client.ExecuteAsync(["platform", "queue"], true, true);
    using var rendered = JsonDocument.Parse(output.ToString());
    Check(cliExit == 0 && rendered.RootElement.GetProperty("data").GetProperty("queuedChecks").GetInt32() == 1,
        "unscoped CLI uses the same canonical queue observation");

    journal.OnIntent = () => Grant();
    Check((await Fetch()).Status == HttpStatusCode.Forbidden, "grant withdrawn after recording intent prevents disclosure");
    Grant(operation);
    atStart = () => issuer.Revoked = true;
    try
    {
        var late = await Fetch();
        Check(late.Status != HttpStatusCode.OK || late.Bytes.Length == 0, "late identity withdrawal suppresses the response");
    }
    catch (HttpRequestException)
    {
        Check(true, "late identity withdrawal aborts the response");
    }
    atStart = null;
    issuer.Revoked = false;
    journal.Offline = true;
    Check((await Fetch()).Status == HttpStatusCode.ServiceUnavailable, "unavailable governance evidence fails closed");
    await app.StopAsync(timeout.Token);
}
finally
{
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    root.Delete(recursive: true);
}
Console.WriteLine($"Installation queue checks: {assertions} passed, 0 failed, 0 skipped.");

sealed class Observer(Guid actor, Guid outsider) : IApiIdentityLinks, IApiIssuerAdapter
{
    public string Issuer => "queue-fixture";
    public bool Revoked { get; set; }

    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == Issuer && !Revoked
        ? new(subject == "workspace-admin" ? outsider : actor, ApiIdentityKind.User) : null;

    public VerifiedApiToken? VerifyAccessToken(string token)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return token switch
        {
            "operator" or "workspace-admin" => new(Issuer, token, "management", ["identity:read", "platform:queue:read"],
                now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical),
            "observer" => new(Issuer, token, "management", ["identity:read", "platform:observe"],
                now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical),
            _ => null
        };
    }
}

sealed class Journal : IGovernanceDecisionJournal
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<GovernanceAttribution> rows = new();
    public GovernanceAttribution[] Rows => rows.ToArray();
    public Action? OnIntent { get; set; }
    public bool Offline { get; set; }

    public Task RecordGovernanceDecisionAsync(GovernanceAttribution row, SecurityDecision classification, CancellationToken token)
    {
        if (Offline) throw new IOException("Synthetic journal outage");
        rows.Enqueue(row);
        if (row.Outcome == GovernanceOutcome.Unconfirmed)
        {
            var action = OnIntent;
            OnIntent = null;
            action?.Invoke();
        }
        return Task.CompletedTask;
    }
}

sealed class LocalTransport(Uri address) : HttpMessageHandler
{
    private readonly HttpClient local = new(new SocketsHttpHandler { UseProxy = false });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var forwarded = new HttpRequestMessage(request.Method, new Uri(address, request.RequestUri!.PathAndQuery));
        forwarded.Headers.Authorization = request.Headers.Authorization;
        return await local.SendAsync(forwarded, token);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) local.Dispose();
        base.Dispose(disposing);
    }
}
