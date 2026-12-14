using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;

const string resource = "https://api.fixture.invalid";
const string subject = "mapped-user";
const string client = "fixture-cli";
const string keyId = "fixture-key";
const string membershipRoute = "/api/v1/workspaces/{workspace:guid}/membership";
const string answerRoute = "/api/v1/runs/{id:guid}/clarification/answer";
var workspace = Guid.NewGuid();
var owner = Guid.NewGuid();
var outsider = Guid.NewGuid();
var run = Guid.NewGuid();
var task = Guid.NewGuid().ToString("D");
var scope = new StepInputScope(workspace.ToString("D"), task, "revision-1");
var now = DateTimeOffset.UtcNow;
now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
var journal = new FixtureStorage(now);
await journal.TransactAsync(tx => tx.BootstrapWorkspace(workspace, owner));
var work = new ScheduledWork(run, "deterministic", task, null, "fixture", scope.Revision, ExecutionFunding.Local, [], now);
var scheduling = new DurableScheduling(journal);
var occupancy = new ResourceKey(ResourceKind.ConcurrentExecutions);
await scheduling.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Global, null, occupancy, 1));
await scheduling.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Provider, work.ProviderId, occupancy, 1));
var requirements = new StepInputDefinition(1, "definition-1", "analyze", WorkflowMode.Analyze,
    [WorkflowBoundary.Enqueue, WorkflowBoundary.Resume], [new("approve", "Approve the fixture?", TimeSpan.FromMinutes(5),
        [new(ContextOrigin.OwnerDecision, "question-answer")], ["yes"])]);
var paused = await scheduling.EnqueueWorkspaceAsync(work, new(requirements,
    new(scope, owner, owner, []), "fixture-checkpoint", []));
Need(paused is { Status: SchedulingStatus.Deferred, Job.State: ScheduledState.AwaitingClarification }, "Stock scheduling must durably pause.");
var body = JsonSerializer.SerializeToUtf8Bytes(new ClarificationApi.Answer(paused.Job!.Version, scope,
    new() { ["approve"] = "yes" }), JsonSerializerOptions.Web);

var cognito = "https://cognito.fixture.invalid/pool";
var auth0 = "https://auth0.fixture.invalid/";
var third = "https://independent.fixture.invalid/";
using var cognitoKey = RSA.Create(2048);
using var auth0Key = RSA.Create(2048);
using var thirdKey = RSA.Create(2048);
ApiRsaKey Pin(RSA key) => new(keyId, key.ExportSubjectPublicKeyInfoPem());
IApiIssuerAdapter[] adapters =
[
    new CognitoApiIssuer(cognito, [Pin(cognitoKey)], [client]),
    new Auth0ApiIssuer(auth0, [Pin(auth0Key)], [client]),
    new IndependentApiIssuer(third, [Pin(thirdKey)], [client])
];
var links = new FixtureLinks([cognito, auth0, third], subject, owner, outsider);
ManagementIdentity Identity(CryptoRequirement transport, CryptoRequirement signature) =>
    new(new(links, new(TimeSpan.FromMinutes(3), transport, signature), TimeProvider.System), adapters, resource);
WebApplication Host(ManagementIdentity identity)
{
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.Services.AddRouting();
    builder.WebHost.UseKestrel();
    var app = builder.Build();
    // Exercise the generated production HTTP handlers in-process. The fixture supplies
    // ingress evidence and storage, and never opens a listener or simulates live TLS.
    WorkspaceApi.Map(app, journal, identity, _ => CryptoEvidence.VerifiedClassical);
    new ClarificationApi(journal, requireMembership: true)
        .Map(app, _ => CryptoEvidence.VerifiedClassical, identity);
    return app;
}

await using var normal = Host(Identity(CryptoRequirement.Classical, CryptoRequirement.Classical));
var thirdToken = Sign(third, thirdKey);
foreach (var token in new[] { Sign(cognito, cognitoKey), Sign(auth0, auth0Key), thirdToken })
{
    var receipt = await Invoke(normal, membershipRoute, "GET", "workspace", workspace, token);
    var member = JsonSerializer.Deserialize<WorkspaceMembership>(receipt.Bytes, JsonSerializerOptions.Web);
    Need(receipt.Status == 200 && receipt.CacheControl == "no-store" &&
        member is { Status: MembershipStatus.Active } && member.Principal == owner && member.Workspace == workspace,
        "All three genuine signatures must resolve to the exact same internal principal.");
}
Console.WriteLine("PASS Three issuer adapters attribute the same mapped workspace principal");

var before = await journal.ReadAsync();
var writes = journal.Transactions;
await using var strictTransport = Host(Identity(CryptoRequirement.HybridRequired, CryptoRequirement.Classical));
await using var strictSignature = Host(Identity(CryptoRequirement.Classical, CryptoRequirement.PostQuantumRequired));
foreach (var (app, token, expected) in new[]
{
    (normal, Sign(third, thirdKey, audience: "https://unrelated.fixture.invalid"), 401),
    (normal, Sign(third, cognitoKey), 401),
    (normal, Sign(third, thirdKey, requestedSubject: "foreign-user"), 404),
    (strictTransport, thirdToken, 401),
    (strictSignature, thirdToken, 401)
})
{
    var refusal = await Invoke(app, answerRoute, "POST", "id", run, token, body);
    Need(refusal.Status == expected && refusal.Bytes.Length == 0, "Denied mutation must disclose no evidence.");
}
Need(journal.Transactions == writes + 1 &&
    (await journal.ReadAsync()).Clarifications.SequenceEqual(before.Clarifications),
    "Only the valid but foreign principal reaches workspace policy; no denial advances the question.");
Console.WriteLine("PASS Wrong resource, signature and unsupported crypto stop before effects, and foreign workspace refuses");

var accepted = await Invoke(normal, answerRoute, "POST", "id", run, thirdToken, body);
Need(accepted.Status == 204 && accepted.Bytes.Length == 0, $"Exact authorized answer must return HTTP 204. Observed {accepted.Status}.");
var after = await journal.ReadAsync();
var answer = after.Clarifications.Single(item => item.Kind == ClarificationEventKind.Answered);
Need(answer.JobId == run && answer.Actor == owner &&
    after.Jobs.Single().State == ScheduledState.Queued && after.Jobs.Single().DispatchId is null && after.Reservations.IsEmpty,
    "Exact authorized answer must record internal attribution without dispatch or reservations.");
var handoff = JsonSerializer.Serialize(answer);
Need(!handoff.Contains(thirdToken, StringComparison.Ordinal) && !handoff.Contains(third, StringComparison.Ordinal) &&
    !handoff.Contains(subject, StringComparison.Ordinal), "Durable handoff must exclude bearer and external identity attributes.");
Console.WriteLine("PASS Authorized third-issuer answer persists internal attribution without bearer material");

string Sign(string issuer, RSA signer, string audience = resource, string requestedSubject = subject)
{
    var at = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var header = Encode(JsonSerializer.SerializeToUtf8Bytes(new { typ = "at+jwt", alg = "RS256", kid = keyId }));
    var claims = Encode(JsonSerializer.SerializeToUtf8Bytes(new
    {
        iss = issuer, sub = requestedSubject, client_id = client, azp = client, aud = audience,
        scope = "workspace:read question:answer", token_use = "access", purpose = "resource-access",
        iat = at, nbf = at, exp = at + 60
    }));
    var unsigned = header + "." + claims;
    return unsigned + "." + Encode(signer.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
}

static async Task<(int Status, byte[] Bytes, string CacheControl)> Invoke(WebApplication app, string route, string method,
    string parameter, Guid id, string token, byte[]? body = null)
{
    using var services = app.Services.CreateScope();
    using var response = new MemoryStream();
    var request = new DefaultHttpContext { RequestServices = services.ServiceProvider };
    request.Request.Method = method;
    request.Request.RouteValues[parameter] = id.ToString("D");
    request.Request.Headers.Authorization = "Bearer " + token;
    request.Response.Body = response;
    if (body is not null)
    {
        request.Features.Set<IHttpMaxRequestBodySizeFeature>(new BodyLimit());
        request.Request.ContentType = "application/json";
        request.Request.ContentLength = body.Length;
        request.Request.Body = new MemoryStream(body, writable: false);
    }
    var endpoint = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
        .OfType<RouteEndpoint>().Single(candidate => candidate.RoutePattern.RawText == route &&
            candidate.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains(method));
    request.SetEndpoint(endpoint);
    await endpoint.RequestDelegate!(request);
    return (request.Response.StatusCode, response.ToArray(), request.Response.Headers.CacheControl.ToString());
}

static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class IndependentApiIssuer(string issuer, ApiRsaKey[] keys, string[] clients)
    : OfflineRsaApiIssuer(issuer, keys, clients)
{
    protected override bool IsAccessToken(JsonElement header, JsonElement claims) => Read(claims, "purpose") == "resource-access";
}

sealed class FixtureLinks(string[] issuers, string subject, Guid owner, Guid outsider) : IApiIdentityLinks
{
    public ApiIdentityLink? FindVerified(string issuer, string name) => !issuers.Contains(issuer) ? null :
        name == subject ? new(owner, ApiIdentityKind.User) :
        name == "foreign-user" ? new(outsider, ApiIdentityKind.User) : null;

    public bool IsVerifiedUser(Guid id) => id == owner || id == outsider;
}

sealed class BodyLimit : IHttpMaxRequestBodySizeFeature
{
    public bool IsReadOnly => false;
    public long? MaxRequestBodySize { get; set; }
}

sealed class FixtureStorage(DateTimeOffset clock) : IAtomicSchedulingStorage
{
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;
    public int Transactions { get; private set; }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(snapshot);

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> operation, CancellationToken token = default)
    {
        Transactions++;
        var transaction = new SchedulingTransaction(snapshot, clock);
        var result = operation(transaction);
        snapshot = transaction.Snapshot;
        return Task.FromResult(result);
    }
}
