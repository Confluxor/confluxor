using System.Collections.Immutable;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
var ct = timeout.Token;
var root = Directory.CreateTempSubdirectory("installation-evaluation-");
var deployment = Guid.NewGuid();
var workspace = Guid.NewGuid();
var principal = Guid.NewGuid();
var policy = Guid.NewGuid();
var grants = Path.Combine(root.FullName, "grants.json");
var enrollment = Path.Combine(root.FullName, "evaluation.json");
var activation = InstallationGrantActivation.First;
var pin = new string('a', 64);
var journal = new Journal(workspace, principal, policy, pin);
var epoch = true;
var count = 0;
const string quality = "/api/v1/platform/observability/quality";
const string drift = "/api/v1/platform/observability/drift";
string Write(string path, object value)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    File.WriteAllBytes(path + ".new", bytes);
    File.Move(path + ".new", path, overwrite:true);
    return Convert.ToHexStringLower(SHA256.HashData(bytes));
}
void Grant(params string[] rules) => activation = InstallationGrantActivation.Activate(grants, deployment, activation,
    Write(grants, new { version = 1, deployment, grants = rules.Select(operation => new { principal, operation }) })).ToString("D");
void Check(bool result, string message)
{
    if (!result) throw new InvalidDataException(message);
    count++;
    Console.WriteLine("PASS " + message);
}
try
{
    Grant(InstallationManagementApi.QualityRead, InstallationManagementApi.DriftRead);
    var approved = Write(enrollment, new { version = 1, deployment, workspace, rules = new[] {
        new InstallationEvaluationRule(policy, 1, pin, false), new InstallationEvaluationRule(policy, 1, pin, true)
    } });
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE", grants);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_EVALUATION_FILE", enrollment);
    Environment.SetEnvironmentVariable("ORCHESTRIX_MANAGEMENT_INSTALLATION_EVALUATION_SHA256", approved);
    var config = ManagementOperationalConfiguration.Read(name => name.EndsWith("DEPLOYMENT_ID", StringComparison.Ordinal)
        ? deployment.ToString("D") : null);
    using var telemetry = new RuntimeTelemetry(new(1, 1, 8, 16, 1, 1, deployment, null) { OperationsWorkspace = workspace },
        root.FullName, 0, null, null, () => []);
    var issuer = new Actor(principal);
    var auth = new ManagementIdentity(new ScopedApiIdentity(issuer, new(TimeSpan.FromMinutes(2), CryptoRequirement.Classical,
        CryptoRequirement.Classical), TimeProvider.System), [issuer], "management");
    var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
    await using var app = builder.Build();
    app.Use(async (context, next) =>
    {
        context.Response.OnStarting(() => {
            journal.OnStart?.Invoke();
            if (context.Response.StatusCode == 200 && context.Response.ContentLength > 0) journal.OnPayloadStart?.Invoke();
            return Task.CompletedTask;
        });
        await next(context);
    });
    InstallationManagementApi.MapWithInfrastructure(app, auth, journal, config, telemetry, _ => Task.FromResult(true),
        _ => CryptoEvidence.VerifiedClassical, null, _ => null, null, null, null, null, currentEpoch: () => epoch);
    await app.StartAsync(ct);
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
    { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
    async Task<(int Status, byte[] Body)> Call(string route = quality, string token = "all")
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, route);
        req.Headers.Authorization = new("Bearer", token);
        using var result = await http.SendAsync(req, ct);
        return ((int)result.StatusCode, await result.Content.ReadAsByteArrayAsync(ct));
    }
    static JsonElement Parse(byte[] body) => JsonSerializer.Deserialize<JsonElement>(body);
    (int status, byte[] body) = await Call();
    var page = Parse(body);
    Check(status == 200 && page.GetProperty("scope").GetString() == "installation-purpose" &&
        page.GetProperty("series")[0].GetProperty("value").GetDecimal() == .8m &&
        new[] { deployment, workspace, principal, policy }.All(id => !System.Text.Encoding.UTF8.GetString(body).Contains(id.ToString())),
        "quality reports a bounded installation-purpose measurement without workspace or policy identifiers");
    var digest = Convert.ToHexStringLower(SHA256.HashData(body));
    for (var retries = 0; retries < 20 && !journal.Records.Any(row => row.ArtifactDigest == digest && row.Outcome == GovernanceOutcome.Resolved); retries++)
        await Task.Delay(10, ct);
    var receipts = journal.Records.Where(row => row.ArtifactDigest == digest).ToArray();
    Check(receipts.Length == 2 && receipts[0].Outcome == GovernanceOutcome.Unconfirmed && receipts[1].Outcome == GovernanceOutcome.Resolved &&
          receipts.All(row => row.Recipient == principal && row.Workspace == null), "journal receipts bind delivered bytes and exact recipient");
    Check((await Call(quality, "workspace")).Status == 401 && (await Call(drift, "quality")).Status == 401 &&
        (await Call(quality, "outsider")).Status == 403, "dedicated read scope and separately activated user grants are mandatory");
    Check((await Call(quality + "?workspace=" + Guid.NewGuid())).Status == 400, "caller-supplied cohort selectors are refused");
    journal.Member = false;
    Check((await Call()).Status == 403, "installation grant alone cannot read the specific operations cohort");
    journal.Member = true;
    var driftSample = Parse((await Call(drift)).Body).GetProperty("series")[0];
    Check(driftSample.GetProperty("classification").GetString() == "PossibleDrift" &&
        driftSample.GetProperty("value").ValueKind == JsonValueKind.Null, "drift returns classification and withholds baseline and observed values");
    journal.Available = false;
    Check(Parse((await Call()).Body).GetProperty("series").GetArrayLength() == 0, "missing or superseded policy does not imply zero");
    journal.Available = true;
    journal.OnIntent = () => journal.Member = false;
    Check((await Call()).Status == 403, "scope membership withdrawn between audit intent and handoff prevents bytes");
    journal.Member = true;
    journal.OnIntent = () => Grant(InstallationManagementApi.DriftRead);
    Check((await Call()).Status == 403, "grant withdrawal between intent and handoff prevents bytes");
    Grant(InstallationManagementApi.QualityRead, InstallationManagementApi.DriftRead);
    var output = new StringWriter();
    using var relay = new HttpClient(new CliPeer(http));
    var cli = new EngineerClient(relay, new Uri("https://management.invalid/"), output);
    cli.SignIn("fixture-operator-bearer");
    Check(await cli.ExecuteAsync(["platform", "drift"], true, true, cancellationToken:ct) == 0 &&
        output.ToString().Contains("PossibleDrift", StringComparison.Ordinal), "headless CLI reads the same drift projection");
    var existingRequests = journal.Records.Select(row => row.Request).ToHashSet();
    var responseStarts = 0;
    journal.BeforeDeliver = () => epoch = false;
    journal.OnPayloadStart = () => responseStarts++;
    var rejectedBeforeStart = await Call();
    Check(rejectedBeforeStart.Status == 403 && rejectedBeforeStart.Body.Length == 0, "pre-start withdrawal returns empty 403");
    journal.BeforeDeliver = null;
    journal.OnPayloadStart = null;
    epoch = true;
    var preStart = journal.Records.Where(row => !existingRequests.Contains(row.Request)).ToArray();
    Check(responseStarts == 0 && preStart.Length == 3 &&
          preStart[0].Request == preStart[1].Request && preStart[0].Outcome == GovernanceOutcome.Allowed &&
          preStart[1].Outcome == GovernanceOutcome.Unconfirmed && preStart[1].Recipient == principal &&
          preStart[2] == (preStart[1] with { Outcome = GovernanceOutcome.Denied }),
          "pre-start authority withdrawal writes exact terminal denial without a payload start");
    var beforeUncertain = journal.Records.Select(row => row.Request).ToHashSet();
    journal.OnStart = () => epoch = false;
    try { Check((await Call()).Body.Length == 0, "credential epoch withdrawal during handoff prevents bytes"); }
    catch (HttpRequestException) { Check(true, "credential epoch withdrawal aborts handoff"); }
    journal.OnStart = null;
    epoch = true;
    var uncertain = journal.Records.Where(row => !beforeUncertain.Contains(row.Request)).ToArray();
    Check(uncertain.Length == 2 && uncertain[0].Request == uncertain[1].Request &&
          uncertain[1].Outcome == GovernanceOutcome.Unconfirmed,
          "withdrawal after response start retains a potentially partial disclosure");
    Write(enrollment, new { version = 1, workspace = Guid.NewGuid() });
    Check((await Call()).Status == 403, "changing approved enrollment bytes withdraws disclosure");
}
finally
{
    foreach (var name in new[] { "ORCHESTRIX_MANAGEMENT_INSTALLATION_GRANTS_FILE",
        "ORCHESTRIX_MANAGEMENT_INSTALLATION_EVALUATION_FILE", "ORCHESTRIX_MANAGEMENT_INSTALLATION_EVALUATION_SHA256" })
        Environment.SetEnvironmentVariable(name, null);
    root.Delete(recursive:true);
}
Console.WriteLine($"Installation evaluation checks: {count} passed, 0 failed, 0 skipped.");

sealed class Actor(Guid principal) : IApiIdentityLinks, IApiIssuerAdapter
{
    private readonly Guid outsider = Guid.NewGuid();
    public string Issuer => "evaluation-fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == Issuer
        ? new(subject == "outsider" ? outsider : principal, ApiIdentityKind.User) : null;
    public VerifiedApiToken VerifyAccessToken(string token)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        string[] scopes = token switch
        {
            "workspace" => ["workspace:admin", "platform:observe"],
            "quality" => ["workspace:admin", InstallationManagementApi.QualityScope],
            _ => ["workspace:admin", InstallationManagementApi.QualityScope, InstallationManagementApi.DriftScope]
        };
        return new(Issuer, token, "management", scopes.ToImmutableArray(), now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}

sealed class Journal(Guid workspace, Guid actor, Guid policy, string pin) : IGovernanceDecisionJournal, IInstallationEvaluationReader
{
    public ConcurrentQueue<GovernanceAttribution> Records { get; } = new();
    public bool Member { get; set; } = true;
    public bool Available { get; set; } = true;
    public Action? OnIntent { get; set; }
    public Action? OnStart { get; set; }
    public Action? BeforeDeliver { get; set; }
    public Action? OnPayloadStart { get; set; }
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution row, SecurityDecision decision, CancellationToken token)
    {
        Records.Enqueue(row);
        if (row.Outcome == GovernanceOutcome.Unconfirmed)
        {
            var callback = OnIntent;
            OnIntent = null;
            callback?.Invoke();
        }
        return Task.CompletedTask;
    }
    public Task<InstallationEvaluationPage?> ReadInstallationEvaluationAsync(Guid scope, Guid requester,
        InstallationEvaluationRule[] rules, CancellationToken token)
    {
        if (!Member || scope != workspace || requester != actor || rules is not [{ Version: 1 } rule] ||
            rule.Rule != policy || rule.PolicySha256 != pin) return Task.FromResult<InstallationEvaluationPage?>(null);
        var now = DateTimeOffset.UtcNow;
        return Task.FromResult<InstallationEvaluationPage?>(new(now, Available ? [new("VerificationPassRate", "current",
            now.AddSeconds(-1), rule.Drift ? null : .8m, 5, rule.Drift ? "PossibleDrift" : null)] : [], "fixture", null));
    }
    public async Task<bool> DeliverInstallationEvaluationAsync(Guid scope, Guid requester, InstallationEvaluationRule[] rules,
        InstallationEvaluationPage expected, Func<Func<bool>, CancellationToken, Task> deliver, CancellationToken token)
    {
        if (!Member) return false;
        BeforeDeliver?.Invoke();
        await deliver(() => Member, token);
        return true;
    }
}

sealed class CliPeer(HttpClient local) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var next = new HttpRequestMessage(request.Method, new Uri(local.BaseAddress!, request.RequestUri!.PathAndQuery));
        next.Headers.Authorization = request.Headers.Authorization;
        return await local.SendAsync(next, token);
    }
}
