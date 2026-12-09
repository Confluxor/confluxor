using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

const string UserRoute = "/api/v1/identity";
const string ServiceRoute = "/api/v1/service-identity";
const string UserBody = """{"principalId":"afbaee04-cc46-4292-804b-d5056941a097","kind":0}""";
const string ServiceBody = """{"principalId":"b75448d9-33c8-4c50-9ca3-be94f323ab39","kind":1}""";
var links = new FixtureLinks();
var trust = new FixtureTrust();
var clock = new FixtureClock();
var issuer = new FixtureIssuer(clock.GetUtcNow());
var identity = new ManagementIdentity(new ScopedApiIdentity(links,
    new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical),
    clock, trust.Current), [issuer], FixtureIssuer.Resource);
var deployment = Guid.Parse("afb42769-5e43-48f0-b377-ba91833d104c");
var journal = new FixtureJournal();
var allowedEnds = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
await using var governed = await Start(new(journal, journalRequired: true, deployment), context =>
{
    if (context.Response.StatusCode == 200 && context.Request.Path == UserRoute &&
        context.Request.Headers.TryGetValue("Fixture-Withdraw-At-Start", out _))
        trust.Withdraw(FixtureLinks.User);
});
await using var standalone = await Start(null);
await using var unavailable = await Start(new(null, journalRequired: true, deployment));

await CheckGoverned(UserRoute, "user", UserBody, FixtureLinks.User, "identity:read", "User");
await CheckGoverned(ServiceRoute, "service", ServiceBody, FixtureLinks.Service, "service:identify", "Service");

foreach (var (route, credential, authenticationDenied) in new[]
{
    (UserRoute, "service", false), (ServiceRoute, "user", false),
    (UserRoute, "user-other-scope", false), (ServiceRoute, "service-other-scope", false),
    (UserRoute, "unknown", true)
})
{
    var before = journal.Count;
    var response = await Request(governed, route, credential);
    Require(response is { Status: HttpStatusCode.Unauthorized, Body: "" }, "Wrong credential received identity data.");
    var decision = journal.After(before).Single();
    Require(decision.Decision is { Rule: GovernanceRule.RouteScope, Outcome: GovernanceOutcome.Denied,
        Recipient: null, ArtifactDigest: null, After: 401 } && (decision.Decision.Actor is null) == authenticationDenied &&
        decision.Classification == (authenticationDenied ? SecurityDecision.AuthenticationDenied : SecurityDecision.AuthorizationDenied),
        "Refusal evidence did not match the authentication and route-scope boundary.");
}
Console.WriteLine("PASS wrong identity class, wrong grant and unknown credential disclose no identity");

foreach (var phase in new[] { GovernanceOutcome.Allowed, GovernanceOutcome.Unconfirmed })
{
    var before = journal.Count;
    journal.Fault = evidence => evidence.Outcome == phase;
    var response = await Request(governed, UserRoute, "user");
    Require(response is { Status: HttpStatusCode.ServiceUnavailable, Body: "" }, "Unacknowledged journal write released identity.");
    Require(journal.After(before).Select(row => row.Decision.Outcome).SequenceEqual(
        phase == GovernanceOutcome.Allowed ? [] : [GovernanceOutcome.Allowed]), "Unexpected receipt after failed persistence.");
}
journal.Fault = null;
var beforeLostReceipt = journal.Count;
journal.Observe = evidence => evidence.Outcome == GovernanceOutcome.Unconfirmed
    ? Task.FromException(new IOException("Synthetic lost receipt acknowledgment.")) : Task.CompletedTask;
Require(await Request(governed, UserRoute, "user") is { Status: HttpStatusCode.ServiceUnavailable, Body: "" } &&
    journal.After(beforeLostReceipt).Select(row => row.Decision.Outcome).SequenceEqual(
        new[] { GovernanceOutcome.Allowed, GovernanceOutcome.Unconfirmed }),
    "An uncertain commit acknowledgment released identity or discarded its pending evidence.");
journal.Observe = null;
Console.WriteLine("PASS journal faults and lost pre-write acknowledgments prevent first response byte");

var withdrawn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
journal.Observe = async evidence =>
{
    if (evidence.Outcome != GovernanceOutcome.Unconfirmed) return;
    withdrawn.TrySetResult();
    await allowedEnds.Task.WaitAsync(deadline.Token);
};
var beforeWithdrawal = journal.Count;
var pending = Request(governed, ServiceRoute, "service");
await withdrawn.Task.WaitAsync(deadline.Token);
Require(!pending.IsCompleted, "Response escaped while its receipt lacked acknowledgment.");
trust.Withdraw(FixtureLinks.Service);
allowedEnds.TrySetResult();
Require(await pending is { Status: HttpStatusCode.Unauthorized, Body: "" }, "Withdrawn service received its identity.");
Require(journal.After(beforeWithdrawal).Select(row => row.Decision.Outcome).SequenceEqual(
    new[] { GovernanceOutcome.Allowed, GovernanceOutcome.Unconfirmed, GovernanceOutcome.Denied }),
    "Withdrawal after durable receipt did not close with a denial.");
trust.Restore();
journal.Observe = null;
Console.WriteLine("PASS service-token withdrawal during journal acknowledgment denies release");

var beforeExpiry = journal.Count;
journal.Observe = evidence =>
{
    if (evidence.Outcome == GovernanceOutcome.Unconfirmed) clock.Advance(60);
    return Task.CompletedTask;
};
Require(await Request(governed, UserRoute, "user") is { Status: HttpStatusCode.Unauthorized, Body: "" } &&
    journal.After(beforeExpiry).Select(row => row.Decision.Outcome).SequenceEqual(
        new[] { GovernanceOutcome.Allowed, GovernanceOutcome.Unconfirmed, GovernanceOutcome.Denied }),
    "A bearer expiring at the durable receipt boundary received identity data.");
clock.Advance(-60);
journal.Observe = null;
Console.WriteLine("PASS strict token expiry after initial acceptance denies release");

var beforeTransport = journal.Count;
var transportBytes = await CaptureWithdrawnTransport(governed);
var headerEnd = transportBytes.IndexOf("\r\n\r\n", StringComparison.Ordinal);
Require(headerEnd < 0 || transportBytes.Length == headerEnd + 4,
    "Withdrawal at HTTP response start disclosed payload bytes.");
Require(journal.After(beforeTransport).First().Decision.Outcome == GovernanceOutcome.Allowed &&
    journal.After(beforeTransport).Any(row => row.Decision.Outcome == GovernanceOutcome.Unconfirmed) &&
    journal.After(beforeTransport).All(row => row.Decision.Outcome != GovernanceOutcome.Resolved),
    "A failed actual handoff was incorrectly resolved.");
trust.Restore();
Console.WriteLine("PASS user-token withdrawal at Kestrel header start releases no identity bytes and retains unknown handoff evidence");

var beforeCompletionLoss = journal.Count;
var outcomeAttempted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
journal.Fault = evidence =>
{
    if (evidence.Outcome != GovernanceOutcome.Resolved) return false;
    outcomeAttempted.SetResult();
    return true;
};
try
{
    var response = await Request(governed, ServiceRoute, "service");
    Require(response.Body == ServiceBody, "Post-write failure returned a different response body.");
}
catch (HttpRequestException) { }
await outcomeAttempted.Task.WaitAsync(deadline.Token);
Require(journal.After(beforeCompletionLoss).Select(row => row.Decision.Outcome)
    .SequenceEqual(new[] { GovernanceOutcome.Allowed, GovernanceOutcome.Unconfirmed }),
    "Local completion failure cleared the earlier unconfirmed evidence.");
journal.Fault = null;
Console.WriteLine("PASS missing post-handoff outcome leaves prior exact receipt unconfirmed");

Require(await Request(standalone, UserRoute, "user") is { Status: HttpStatusCode.OK, Body: UserBody } &&
    await Request(standalone, ServiceRoute, "service") is { Status: HttpStatusCode.OK, Body: ServiceBody } &&
    await Request(standalone, UserRoute, "service") is { Status: HttpStatusCode.Unauthorized, Body: "" },
    "The optional-journal identity-only profile changed its contract.");
Require(await Request(unavailable, UserRoute, "user") is { Status: HttpStatusCode.ServiceUnavailable, Body: "" } &&
    await Request(unavailable, ServiceRoute, "service") is { Status: HttpStatusCode.ServiceUnavailable, Body: "" },
    "A composed profile missing its journal fell back to standalone authentication.");
Console.WriteLine("PASS standalone identity remains available and governed hosting cannot silently omit its journal");
Console.WriteLine("Verification result: 9 passed, 0 failed, 0 skipped");

async Task CheckGoverned(string route, string bearer, string body, Guid principal, string scope, string kind)
{
    var before = journal.Count;
    var resolved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    journal.Observe = evidence =>
    {
        if (evidence.Outcome == GovernanceOutcome.Resolved) resolved.TrySetResult();
        return Task.CompletedTask;
    };
    var response = await Request(governed, route, bearer);
    await resolved.Task.WaitAsync(deadline.Token);
    journal.Observe = null;
    Require(response.Status == HttpStatusCode.OK && response.Body == body, "The public actor wire schema changed.");
    var receipts = journal.After(before);
    Require(receipts.Select(row => row.Decision.Outcome)
        .SequenceEqual(new[] { GovernanceOutcome.Allowed, GovernanceOutcome.Unconfirmed, GovernanceOutcome.Resolved }),
        "Identity handoff lacks an ordered intent, pre-write receipt and result.");
    var evidence = receipts[0].Decision;
    var policy = Digest($"orchestrix-self-identity-v1\n1\nGET\n{route}\n{scope}\n{kind}");
    Require(evidence.Request != Guid.Empty && receipts.All(receipt =>
        receipt.Decision is { Rule: GovernanceRule.RouteScope, Version: 1, Workspace: null } &&
        receipt.Decision.Request == evidence.Request && receipt.Decision.Actor == principal &&
        receipt.Decision.Recipient == principal && receipt.Decision.ArtifactDigest == Digest(response.Body) &&
        receipt.Decision.PolicyDigest == policy && receipt.Decision.Deployment == deployment),
        "Identity receipt did not bind the exact policy, request, caller, and payload.");
    Require(receipts.Select(receipt => receipt.Classification).SequenceEqual(new[] { SecurityDecision.AuthorityAllowed,
        SecurityDecision.ReconciliationRequired, SecurityDecision.AuthorityAllowed }),
        "The receipt did not distinguish uncertain from resolved delivery.");
    Console.WriteLine($"PASS {kind} self-disclosure preserves exact wire bytes and durable boundary evidence");
}

async Task<(HttpStatusCode Status, string Body)> Request(WebApplication app, string route, string bearer)
{
    using var request = new HttpRequestMessage(HttpMethod.Get, Address(app) + route);
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
    using var response = await http.SendAsync(request, deadline.Token);
    return (response.StatusCode, await response.Content.ReadAsStringAsync(deadline.Token));
}

async Task<string> CaptureWithdrawnTransport(WebApplication app)
{
    using var socket = new TcpClient();
    var address = new Uri(Address(app));
    await socket.ConnectAsync(IPAddress.Loopback, address.Port, deadline.Token);
    await using var stream = socket.GetStream();
    var request = $"GET {UserRoute} HTTP/1.1\r\nHost: {address.Authority}\r\nAuthorization: Bearer user\r\n" +
        "Fixture-Withdraw-At-Start: true\r\nConnection: close\r\n\r\n";
    await stream.WriteAsync(Encoding.ASCII.GetBytes(request), deadline.Token);
    using var wire = new MemoryStream();
    try { await stream.CopyToAsync(wire, deadline.Token); }
    catch (IOException error) when (error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset }) { }
    return Encoding.ASCII.GetString(wire.ToArray());
}

static string Address(WebApplication app) =>
    app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

async Task<WebApplication> Start(SelfIdentityDisclosure? disclosure, Action<HttpContext>? starting = null)
{
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    if (disclosure is not null) builder.Services.AddSingleton(disclosure);
    builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
    var app = builder.Build();
    app.Use(async (context, next) =>
    {
        context.Features.Set<ITlsHandshakeFeature>(new FixtureHandshake());
        if (starting is not null) context.Response.OnStarting(() =>
        {
            starting(context);
            return Task.CompletedTask;
        });
        await next(context);
    });
    typeof(ManagementHost).GetMethod("MapIdentity", BindingFlags.Static | BindingFlags.NonPublic)!
        .Invoke(null, [app, identity, null]);
    await app.StartAsync(deadline.Token);
    return app;
}

static string Digest(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class FixtureIssuer(DateTimeOffset now) : IApiIssuerAdapter
{
    internal const string Resource = "https://management.fixture.invalid/";
    public string Issuer => "https://issuer.fixture.invalid/";

    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var (subject, scope) = bearer switch
        {
            "user" => ("user", "identity:read service:identify"),
            "service" => ("service", "identity:read service:identify"),
            "user-other-scope" => ("user", "service:identify"),
            "service-other-scope" => ("service", "identity:read"),
            _ => ("", "")
        };
        return subject.Length == 0 ? null : new(Issuer, subject, Resource, [.. scope.Split(' ')],
            now.AddSeconds(-5), now.AddSeconds(-5), now.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}

sealed class FixtureClock : TimeProvider
{
    private readonly DateTimeOffset start = DateTimeOffset.UtcNow;
    private int seconds;

    public override DateTimeOffset GetUtcNow() => start.AddSeconds(Volatile.Read(ref seconds));
    internal void Advance(int interval) => Interlocked.Add(ref seconds, interval);
}

sealed class FixtureLinks : IApiIdentityLinks
{
    internal static readonly Guid User = Guid.Parse("afbaee04-cc46-4292-804b-d5056941a097");
    internal static readonly Guid Service = Guid.Parse("b75448d9-33c8-4c50-9ca3-be94f323ab39");

    public ApiIdentityLink? FindVerified(string issuer, string subject) => subject switch
    {
        "user" => new(User, ApiIdentityKind.User),
        "service" => new(Service, ApiIdentityKind.Service),
        _ => null
    };
}

sealed class FixtureTrust
{
    private readonly ConcurrentDictionary<Guid, byte> revoked = new();

    internal bool Current(VerifiedApiToken token, Guid principal) => !revoked.ContainsKey(principal);
    internal void Withdraw(Guid principal) => revoked.TryAdd(principal, 0);
    internal void Restore() => revoked.Clear();
}

sealed class FixtureJournal : IGovernanceDecisionJournal
{
    private readonly ConcurrentQueue<(GovernanceAttribution Decision, SecurityDecision Classification)> records = new();
    internal int Count => records.Count;
    internal Func<GovernanceAttribution, bool>? Fault { get; set; }
    internal Func<GovernanceAttribution, Task>? Observe { get; set; }

    public async Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token)
    {
        if (Fault?.Invoke(decision) == true) throw new IOException("Synthetic journal failure.");
        records.Enqueue((decision, classification));
        if (Observe is { } observe) await observe(decision).WaitAsync(token);
    }

    internal (GovernanceAttribution Decision, SecurityDecision Classification)[] After(int offset) =>
        records.ToArray().Skip(offset).ToArray();
}

sealed class FixtureHandshake : ITlsHandshakeFeature
{
    public SslProtocols Protocol => SslProtocols.Tls13;
    [Obsolete] public CipherAlgorithmType CipherAlgorithm => CipherAlgorithmType.None;
    public int CipherStrength => 0;
    [Obsolete] public HashAlgorithmType HashAlgorithm => HashAlgorithmType.None;
    public int HashStrength => 0;
    [Obsolete] public ExchangeAlgorithmType KeyExchangeAlgorithm => ExchangeAlgorithmType.None;
    public int KeyExchangeStrength => 0;
}
