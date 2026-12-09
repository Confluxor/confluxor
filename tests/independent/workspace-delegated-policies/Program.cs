using System.Collections.Immutable;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Cli;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

var now = DateTimeOffset.UtcNow;
var workspace = Guid.NewGuid();
var issuer = new Identities();
var deployment = Guid.NewGuid();
var stock = "approved";
var versionRef = new string('a', 64);
var replacement = new string('b', 64);
var rule = Guid.NewGuid();
var binding = new WorkspaceGovernanceBinding(rule, 3, new string('c', 64), now.AddHours(1));
var checks = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
    checks++;
    Console.WriteLine("PASS " + name);
}

var work = new ScheduledWork(Guid.NewGuid(), stock, Guid.NewGuid().ToString("D"), null, "synthetic", "v1",
    ExecutionFunding.Local, [new(new(ResourceKind.OutputTokens), 10)], now);
var scope = new StepInputScope(workspace.ToString("D"), work.TaskId, "v1");
var route = new RouteIdentity(stock, "qualified-model");
var decision = new RoutingDecision(work.TaskId, "fixture", "fixture", "fixture", now,
    RoutingRationale.OnlyComparableRoute, route, null, [new(route, versionRef.ToUpperInvariant(), RouteGate.Eligible)]);
var inputs = new ScheduledStepInputs(new(1, "synthetic", "analyze", WorkflowMode.Analyze,
    [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch],
    [new("ready", "Ready?", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "synthetic")], ["yes"])]),
    new(scope, issuer.Recipient, issuer.Recipient, []), "synthetic",
    [new(scope, "ready", "yes", new(ContextOrigin.Repository, "synthetic", now, "v1"))])
{ RoutingEvidence = decision };
var policy = new WorkspaceProviderPolicy(workspace, 1, Guid.NewGuid(), [stock], versionRef)
{ RoutingLimit = new([versionRef], 0, ["Local"]) };
var scheduler = new SchedulingTransaction(SchedulingSnapshot.Empty, now);
scheduler.BootstrapWorkspace(workspace, issuer.Admin);
scheduler.ChangeMembership(workspace, issuer.Admin, issuer.Recipient, 0, MembershipChange.Invite);
scheduler.ChangeMembership(workspace, issuer.Recipient, issuer.Recipient, 1, MembershipChange.Accept);
foreach (var level in new[] { CapacityScope.Global, CapacityScope.Provider })
foreach (var resource in work.Resources.Select(q => q.Resource).Append(new(ResourceKind.ConcurrentExecutions)))
    scheduler.Configure(new(Guid.NewGuid(), level, level == CapacityScope.Global ? null : stock, resource, 10));
var storage = new SnapshotStore(new SchedulingTransaction(scheduler.Snapshot with { ProviderPolicies = [policy] }, now));
var scheduling = new DurableScheduling(storage);
SchedulingResult Enqueue(ScheduledWork selected, ScheduledStepInputs input) =>
    scheduling.EnqueueWorkspaceAsync(selected, input).GetAwaiter().GetResult();
var tx = storage.Transaction;
Check(Enqueue(work, inputs with { FallbackFrom = Guid.NewGuid() }).Status == SchedulingStatus.Denied, "forbidden fallback is rejected before admission");
Check(Enqueue(work with { Funding = ExecutionFunding.Subscription }, inputs).Status == SchedulingStatus.Denied, "funding restriction denies before admission without a financial effect");
Check(Enqueue(work, inputs with { RoutingEvidence = decision with { Assessments = [new(route, replacement, RouteGate.Eligible)] } }).Status ==
    SchedulingStatus.Denied, "replacement model revision cannot reuse the previous selection");
Check(Enqueue(work, inputs).Status == SchedulingStatus.Applied, "qualified model and funding reach admission");
var acquired = new SchedulingMutation.Acquire(work.Id, "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(30)).Apply(tx);
Check(acquired.Status == SchedulingStatus.Applied, "current conjunction allows a normal lease");
var lease = acquired.Job!.Lease!;
var dispatch = Guid.NewGuid();
var receipt = new ExecutionContextReceipt(1, "synthetic", versionRef, route.Model, stock, "analyze", new(100, 100, 100, 0), [], versionRef)
{ ModelRevision = "v1", ModelRevisionReference = versionRef };
Check(new SchedulingMutation.GovernedDispatch(acquired.Job, dispatch, inputs with { ContextReceipt = receipt }).Apply(tx).Status ==
    SchedulingStatus.Applied, "prepared request binds the signed model evidence");
var snapshot = tx.Snapshot;
Check(tx.MayBeginProviderHandoff(lease, dispatch), "current route reaches the actual provider handoff predicate");
var tightened = new SchedulingTransaction(snapshot with { ProviderPolicies = [policy with { RoutingLimit = new([replacement], 0, ["Local"]) }] }, now);
Check(!tightened.MayBeginProviderHandoff(lease, dispatch), "new workspace revision withdraws the same already-dispatched route before invocation");
var latest = snapshot.Clarifications.Last();
var changed = new SchedulingTransaction(snapshot with { Clarifications = snapshot.Clarifications.SetItem(snapshot.Clarifications.Length - 1,
    latest with { Inputs = latest.Inputs with { ContextReceipt = receipt with { ModelRevisionReference = replacement } } }) }, now);
Check(!changed.MayBeginProviderHandoff(lease, dispatch), "prepared model substitution is refused even with approved admission evidence");

var directory = Directory.CreateTempSubdirectory("delegated-workspace-");
try
{
    var grants = Path.Combine(directory.FullName, "grants.json");
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment, grants = new[]
    {
        new { principal=issuer.Admin, operation=WorkspaceProviderPolicyApi.Grant, workspace },
        new { principal=issuer.Admin, operation=WorkspaceGovernanceDelegationApi.Grant, workspace }
    }});
    File.WriteAllBytes(grants, bytes);
    InstallationGrantActivation.Activate(grants, deployment, InstallationGrantActivation.First, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    var identity = new ManagementIdentity(new ScopedApiIdentity(issuer,
        new(TimeSpan.FromMinutes(2), CryptoRequirement.Classical, CryptoRequirement.Classical), TimeProvider.System), [issuer], "fixture");
    var store = new Repository(workspace, issuer.Admin, issuer.Recipient, binding);
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
    await using var app = builder.Build();
    var baseline = new WorkspaceProviderPolicyApi.Baseline(replacement, [stock])
    { Models = [new(stock, route.Model, "v1", versionRef, "Local")] };
    CryptoEvidence Transport(HttpContext _) => store.Live ? CryptoEvidence.VerifiedClassical : CryptoEvidence.Unverified;
    WorkspaceProviderPolicyApi.Map(app, identity, store, grants, deployment, () => baseline, Transport);
    WorkspaceGovernanceDelegationApi.Map(app, store, identity, grants, deployment, Transport);
    app.MapGet("/api/v1/workspaces/{selected:guid}/membership", (Guid selected) =>
        Results.Json(new { workspace = selected, principal = issuer.Recipient, revision = 2, role = "Engineer", status = "Active" }));
    await app.StartAsync();
    var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    using var network = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new(address) };
    var routing = $"/api/v1/configuration/workspaces/{workspace:D}/providers/routing";
    var admin = $"/api/v1/workspaces/{workspace:D}/governance/delegations/{issuer.Recipient:D}/{rule:D}";
    var evidence = $"/api/v1/workspaces/{workspace:D}/governance/evidence/{rule:D}/3";
    async Task<(int Code, string Body)> Fetch(string path, string actor, object? body = null)
    {
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, path);
        request.Headers.Authorization = new("Bearer", actor);
        if (body is not null) request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
        if (request.Content is not null) request.Content.Headers.ContentType = new("application/json");
        using var response = await network.SendAsync(request);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    Check((await Fetch(routing, "member")).Code == 404 && (await Fetch(routing, "provider-admin")).Code == 404,
        "workspace and provider-admin scopes do not implicitly grant routing management");
    var change = new { version = 2, operation = Guid.NewGuid(), expectedRevision = 0,
        expectedInstallationRevision = baseline.RoutingRevision, allowedProviderRefs = new[] { stock },
        routingLimit = new { modelRevisionRefs = new[] { versionRef }, maximumFallbacks = 0, fundingClasses = new[] { "Local" } } };
    Check((await Fetch(routing, "admin", change)).Code == 200 &&
        (await Fetch(routing, "admin", change)).Code == 200 && store.RoutingChanges == 1, "routing endpoint verifies exact current command and replays one selection");
    Check((await Fetch(routing, "admin", change with { operation = Guid.NewGuid() })).Code == 409, "routing rejects stale CAS");
    Check((await Fetch(evidence, "member")).Code == 404 && (await Fetch(evidence, "provider-admin")).Code == 404,
        "both recipient and provider authority start without a governance grant");
    Check((await Fetch(admin, "provider-admin")).Code == 404, "delegated governance administration requires its own outer grant and scope");
    using var view = JsonDocument.Parse((await Fetch(admin, "admin")).Body);
    var command = new { version = 1, operation = Guid.NewGuid(), expectedRevision = 0,
        expectedGrantRevision = view.RootElement.GetProperty("grantRevision").GetString(), policyVersion = 3,
        policyDigest = binding.PolicyDigest, state = "active", expiresAtUtc = (DateTimeOffset?)DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds()+1800) };
    var applied = await Fetch(admin, "admin", command);
    Check(applied.Code == 201 && (await Fetch(admin, "admin", command)) == (200, applied.Body), "governance grant replays exactly without additional authority");
    Check((await Fetch(evidence, "member")) is { Code: 200 } admitted && admitted.Body.Contains("Opened", StringComparison.Ordinal) &&
        (await Fetch(evidence[..^1] + "2", "member")).Code == 404, "only exact rule revision exposes bounded existing evidence");
    Check((await Fetch(evidence.Replace(workspace.ToString("D"), Guid.NewGuid().ToString("D")), "member")).Code == 404 &&
        (await Fetch(evidence, "outsider")).Code == 404, "wrong workspace and recipient are concealed");
    store.WithdrawDuringHandoff = true;
    Check((await Fetch(evidence, "member")) is { Code: 404, Body: "" }, "withdrawal after evidence selection prevents response bytes");
    store.Live = true;
    store.WithdrawDuringHandoff = false;
    using var relay = new HttpClient(new Relay(network));
    using var output = new StringWriter();
    var cli = new EngineerClient(relay, new Uri("https://workspace.fixture/"), output);
    cli.SignIn("member");
    Check(await cli.SelectWorkspaceAsync(workspace) &&
        await cli.ExecuteAsync(["workspace", "governance-evidence", rule.ToString("D"), "3"], true, true) == 0 &&
        output.ToString().Contains("Opened", StringComparison.Ordinal), "headless client uses the same scoped governance endpoint");
    cli.SignIn("admin");
    Check(await cli.SelectWorkspaceAsync(workspace) &&
        await cli.ExecuteAsync(["workspace", "restrict-routing", Guid.NewGuid().ToString("D"), "1", baseline.RoutingRevision,
            "0", stock, "Local", versionRef], true, true) == 0 && store.RoutingChanges == 2,
        "headless routing mutation verifies the exact stored policy receipt");
    Check(await cli.ExecuteAsync(["workspace", "set-governance-delegation", issuer.Recipient.ToString("D"), rule.ToString("D"),
        command.operation.ToString("D"), "0", command.expectedGrantRevision!, "3", command.policyDigest, "active",
        command.expiresAtUtc!.Value.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture)],
        true, true) == 0, "headless mutation reconciles the exact original governance operation");
    Check((await Fetch(admin, "admin", command with { operation = Guid.NewGuid(), expectedRevision = 1,
        state = "withdrawn", expiresAtUtc = null })).Code == 201 && (await Fetch(evidence, "member")).Code == 404,
        "current recipient loses the exact governed evidence after durable withdrawal");
    await app.StopAsync();
}
finally { directory.Delete(recursive: true); }
Console.WriteLine($"Delegated workspace policies: {checks} passed, 0 failed, 0 skipped.");

sealed class Relay(HttpClient network) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var forward = new HttpRequestMessage(request.Method, request.RequestUri!.PathAndQuery);
        forward.Headers.Authorization = request.Headers.Authorization;
        forward.Content = request.Content;
        return await network.SendAsync(forward, token);
    }
}

sealed class Identities : IApiIdentityLinks, IApiIssuerAdapter
{
    public Guid Admin { get; } = Guid.NewGuid();
    public Guid Recipient { get; } = Guid.NewGuid();
    private readonly Guid outsider = Guid.NewGuid();
    public string Issuer => "fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == Issuer ? subject switch
    {
        "admin" or "provider-admin" => new(Admin, ApiIdentityKind.User),
        "member" => new(Recipient, ApiIdentityKind.User),
        "outsider" => new(outsider, ApiIdentityKind.User),
        _ => null
    } : null;
    public bool IsVerifiedUser(Guid principal) => principal == Admin || principal == Recipient;
    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var issued = DateTimeOffset.UtcNow.AddSeconds(-5);
        string[] scopes = bearer switch
        {
            "admin" => ["workspace:read", "workspace:admin", "workspace:routing:manage", WorkspaceProviderPolicyApi.Scope, WorkspaceGovernanceDelegationApi.Scope],
            "provider-admin" => ["workspace:read", "workspace:admin", WorkspaceProviderPolicyApi.Scope],
            "member" or "outsider" => ["workspace:read", "workspace:governance:read"],
            _ => []
        };
        return scopes.Length == 0 ? null : new(Issuer, bearer, "fixture", scopes.ToImmutableArray(),
            issued, issued, issued.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}
