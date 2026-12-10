using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Providers.Codex;
using Orchestrix.Worker.Management;
using Orchestrix.Worker.Workflows;

var root = Directory.CreateTempSubdirectory("orchestrix-catalogue-");
var deployment = Guid.NewGuid();
var actor = Guid.NewGuid();
var checks = 0;
var requests = 0;
void Check(bool value, string check)
{
    if (!value) throw new InvalidDataException(check);
    Console.WriteLine("PASS " + check);
    checks++;
}

var file = Path.Combine(root.FullName, "grants.json");
var activation = InstallationGrantActivation.First;
void Grants(params string[] actions)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment,
        grants = actions.Select(operation => new { principal = actor, operation }) });
    File.WriteAllBytes(file + ".new", bytes);
    File.Move(file + ".new", file, true);
    activation = InstallationGrantActivation.Activate(file, deployment, activation,
        Convert.ToHexStringLower(SHA256.HashData(bytes))).ToString("D");
}
const string discover = "installation.providers.discover", read = "installation.providers.read";
var evidence = new Journal();
var issuer = new FixtureIssuer();
var identity = new ManagementIdentity(new(new Links(actor), new(TimeSpan.FromMinutes(3),
    CryptoRequirement.Classical, CryptoRequirement.Classical), TimeProvider.System), [issuer], "management");
await using var registry = new ProviderRegistry();
var descriptor = CodexProvider.Descriptor with { ProviderId = "fixture" };
registry.Register(descriptor, false, _ => throw new InvalidOperationException("Execution factory must never run."));
var mode = "valid";
var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
registry.RegisterModelDiscovery("fixture", async (limit, current, token) =>
{
    token.ThrowIfCancellationRequested();
    if (!current() || limit != 64) throw new InvalidOperationException("Wrong adapter bounds.");
    requests++;
    if (mode == "hold")
    {
        entered.TrySetResult();
        await release.Task.WaitAsync(token);
    }
    if (mode == "withdraw") issuer.Revoked = true;
    return mode switch
    {
        "invalid" => new PublicModelPage([new("unsafe model", "v1")], false),
        "duplicate" => new PublicModelPage([new("p", "1"), new("p", "2")], false),
        "oversize" => new PublicModelPage(Enumerable.Range(0,65).Select(i => new PublicModelIdentifier("m" + i, "v")).ToArray(), false),
        _ => new PublicModelPage([new("p.1", "vendor/v1")], true)
    };
});
var source = new DirectoryInfo(AppContext.BaseDirectory);
while (source is not null && !File.Exists(Path.Combine(source.FullName, "Orchestrix.slnx"))) source = source.Parent;
if (source is null) throw new DirectoryNotFoundException("Missing integration source root.");
var binary = Path.GetFullPath(Path.Combine(source.FullName, "tests", "Orchestrix.Providers.Codex.Tests", "bin",
#if DEBUG
    "Debug",
#else
    "Release",
#endif
    "net10.0", OperatingSystem.IsWindows() ? "Orchestrix.Providers.Codex.Tests.exe" : "Orchestrix.Providers.Codex.Tests"));
if (!File.Exists(binary)) throw new FileNotFoundException("Missing compiled synthetic test adapter.", binary);
CodexProvider.Register(registry, enabled:false, options:new() { ExecutablePath = binary });
OfflineEngineeringProvider.Register(registry);
try
{
    Grants(read, discover);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", file);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_MODEL_DISCOVERY", "fixture,codex,offline-rehearsal");
    var config = ManagementOperationalConfiguration.Read(name => name.EndsWith("DEPLOYMENT_ID", StringComparison.Ordinal)
        ? deployment.ToString("D") : null);
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions {Args=[]});
    builder.Services.AddRouting();
    builder.Logging.ClearProviders();
    builder.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback,0));
    await using var app = builder.Build();
    InstallationManagementApi.Map(app, identity, evidence, config, null, _ => Task.FromResult(true),
        _ => CryptoEvidence.VerifiedClassical, registry, _ => null);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await app.StartAsync(timeout.Token);
    using var client = new HttpClient(new SocketsHttpHandler { UseProxy=false, AllowAutoRedirect=false })
    { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
    async Task<(string Body,int Status)> Send(string provider="fixture", string auth="admin", string? body=null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/platform/providers/" + provider + "/models");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth);
        if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request,timeout.Token);
        return (await response.Content.ReadAsStringAsync(timeout.Token), (int)response.StatusCode);
    }
    var visible = await Send();
    Check(visible == ("""{"provider":"fixture","models":[{"id":"p.1","model":"vendor/v1"}],"hasMore":true}""", 200),
        "Exact public metadata from a separately enrolled adapter with inference disabled");
    Check(evidence.Records.Count == 5 && evidence.Records.All(d => d.Actor == actor && d.Deployment == deployment) &&
        evidence.Records.Select(d => d.Request).Distinct().Count() == 1 && evidence.Records[^1].ArtifactDigest ==
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(visible.Body))), "Exact request, caller, outcome and independently sealed response");
    Check((await Send("codex")).Body == """{"provider":"codex","models":[{"id":"entry-next","model":"fixture-next"}],"hasMore":false}""",
        "Real Codex model/list adapter reads a single synthetic app-server page");
    Check((await Send("offline-rehearsal")).Body.Contains("deterministic-rehearsal-v1",StringComparison.Ordinal),
        "Local installed rehearsal publishes its actual model");
    Check((await Send(auth:"readonly")).Status == 401, "Separate discovery scope required");
    Check((await Send(auth:"discoveronly")).Status == 403, "Separate disclosure scope required");
    Check((await Send("missing")).Status == 403, "Unenrolled provider denied");
    Check((await Send(body:"{}")).Status == 400, "Client cannot pass arbitrary provider parameters");
    Check((await Send("invalid:name")).Status == 400, "Only canonical provider identifiers accepted");
    Grants(read);
    Check((await Send()).Status == 403, "Current installation discovery grant required");
    Grants(discover);
    Check((await Send()).Status == 403, "Current installation read grant required");
    Grants(read,discover);
    evidence.Unavailable = true;
    Check((await Send()).Status == 503 && requests == 1, "Journal outage prevents model discovery");
    evidence.Unavailable = false;
    foreach (var invalid in new[] { "invalid", "duplicate", "oversize" })
    {
        mode = invalid;
        Check(await Send() == ("",503) && evidence.Records[^1].Outcome == GovernanceOutcome.Unconfirmed,
            "Reject malformed catalogue and retain interrupted intent: " + invalid);
    }
    mode = "hold";
    var first = Send();
    await entered.Task.WaitAsync(timeout.Token);
    try
    {
        Check(await Send() == ("",409), "Concurrent discovery cannot open a second provider session");
        try
        {
            using var writer = InstallationGrantActivation.Hold(file, writer:true);
            throw new InvalidDataException("Writer acquired during a metadata operation.");
        }
        catch (IOException) { Check(true, "Operator withdrawal waits through the enrolled provider operation"); }
    }
    finally { release.TrySetResult(); }
    Check((await first).Status == 200, "Original catalogue request completes after the competing refusal");
    var beforeDenial = evidence.Records.Count;
    var beforeRequests = requests;
    evidence.AfterAppend = logged =>
    {
        if (logged.Outcome == GovernanceOutcome.Unconfirmed) issuer.Revoked = true;
    };
    var deniedBeforeEffect = await Send();
    evidence.AfterAppend = null;
    issuer.Revoked = false;
    var recorded = evidence.Records.Skip(beforeDenial).ToArray();
    Check(deniedBeforeEffect == ("",403) && requests == beforeRequests &&
        recorded.Length >= 2 && recorded[^2].Outcome == GovernanceOutcome.Unconfirmed &&
        recorded[^1].Outcome == GovernanceOutcome.Denied && recorded[^2].Request == recorded[^1].Request &&
        recorded[^1].Actor == actor && recorded[^1].Deployment == deployment &&
        recorded[^1] == (recorded[^2] with { Outcome = GovernanceOutcome.Denied }),
        "A withdrawal during the intent append records an exact pre-dispatch denial and sends no adapter request");
    mode = "withdraw";
    Check(await Send() == ("",403) && evidence.Records[^1].Outcome == GovernanceOutcome.Denied,
        "Withdrawal during metadata fetch withholds all response bytes");
    await app.StopAsync(timeout.Token);
}
finally
{
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", null);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_MODEL_DISCOVERY", null);
    root.Delete(true);
}
Console.WriteLine($"Model discovery checks: {checks} passed, 0 failed, 0 skipped.");

sealed class Links(Guid actor) : IApiIdentityLinks
{
    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuer == "fixture" ? new(actor,ApiIdentityKind.User) : null;
}
sealed class FixtureIssuer : IApiIssuerAdapter
{
    public string Issuer => "fixture";
    public bool Revoked { get; set; }
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        if (Revoked) return null;
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return new(Issuer,bearer,"management",bearer switch {
            "readonly" => ["platform:providers:read"], "discoveronly" => ["platform:providers:discover"],
            _ => ["platform:providers:read","platform:providers:discover"] },now,now,now.AddMinutes(2),CryptoEvidence.VerifiedClassical);
    }
}
sealed class Journal : IGovernanceDecisionJournal
{
    public Action<GovernanceAttribution>? AfterAppend { get; set; }
    public bool Unavailable { get; set; }
    public List<GovernanceAttribution> Records { get; } = [];
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision,SecurityDecision classification,CancellationToken token)
    {
        if (Unavailable) throw new IOException("Synthetic journal outage.");
        Records.Add(decision);
        AfterAppend?.Invoke(decision);
        return Task.CompletedTask;
    }
}
