using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Workflows;

if (!OperatingSystem.IsMacOS())
    return 2;

var now = DateTimeOffset.UtcNow;
var clock = new FixtureClock(now);
var digest = new string('A', 64);
var providerLimit = TimeSpan.FromSeconds(30);
var route = new NativeInferenceRoute("fixture-provider", NativeInferenceRoute.ChatGpt, "fixture-model",
    "registered-oauth", 32768, 1024, 30) { SubscriptionInputLimits = new(2000, 32768) };
var receiver = new Uri("https://localhost:41300/v1/dedicated-subscription");
var installation = new PersonalSenderInstallation(Guid.NewGuid(), "fixture");
var sender = new DedicatedProviderSender.Configuration(1, 501, 501, route, digest, 4096, null,
    "fixture-price", null, null) { PersonalInstallation = installation };
var proof = new PersonalSubscriptionQualification.Observation(PersonalSubscriptionQualification.EvidenceKind,
    installation, Guid.NewGuid(), route.Id, route.Model, receiver.AbsoluteUri, digest, digest, digest,
    digest, digest, digest, now, now.AddSeconds(60));
var gateway = QualifiedGateway.FromPersonalCatalogue(
    new(proof, digest, sender, now.AddMinutes(5), [], now), clock, () => true);
var workspace = Guid.NewGuid();
var work = new ScheduledWork(Guid.NewGuid(), route.Id, "fixture-task", null, "fixture-work",
    "fixture-revision", ExecutionFunding.Subscription, [], now);
var grant = new EngineeringRunGrant(work.Id, Guid.NewGuid(), Guid.NewGuid(), work.WorkVersion,
    nameof(WorkflowMode.Build), route.Id, route.Model, nameof(ExecutionFunding.Subscription),
    route.Id, digest, 0, now.AddMinutes(3));
var step = new EngineeringWorkflowStep(new(1, "fixture", "author", WorkflowMode.Analyze, [], []),
    [], [], [route.Id], [], 1024, 0, []);
var action = new EngineeringWorkflowAction(WorkflowMode.Analyze, route.Id, ExecutionMode.PureInference,
    [], [], [], 1024, false, false);
var plan = new EngineeringSubmissionPlan(work, step, action, []);

foreach (var role in new[] { "author", "review", "author-revision", "review-revision" })
{
    var authorized = new GrantedEngineeringGateway(gateway, grant with { Role = role });
    var request = authorized.Plan(plan, work, "fixture prompt", workspace, now).Execution;
    Require(request.CoordinationTimeout == TimeSpan.FromSeconds(60) &&
        request.Execution.Timeout == providerLimit && request.Budget.MaximumDuration == providerLimit &&
        request.Estimate.Duration == providerLimit && request.Execution.AuthorityExpiresAt == grant.ExpiresAt,
        $"{role} has independent coordination and provider limits");
    Require(authorized.Current(now) && !authorized.Current(now.AddSeconds(31)) &&
        !(authorized with { Grant = authorized.Grant with { ExpiresAt = now.AddSeconds(29) } }).Current(now),
        $"{role} needs catalogue and grant coverage for the whole provider window");
}

foreach (var ordinary in new[] { grant, grant with { Mode = nameof(WorkflowMode.Analyze), Role = "author" } })
    Require(new GrantedEngineeringGateway(gateway, ordinary).Plan(plan, work, "fixture prompt", workspace, now)
        .Execution.CoordinationTimeout == providerLimit, "ordinary personal route keeps its original coordination");

using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var managedEvidence = new QualifiedGateway.Document(5, "dedicated-subscription-v1", route.Id, route.Model,
    "subscription", receiver.AbsoluteUri, digest, route.Id, "outside", "entitlement-only-v2", true, true,
    digest, null, 1, "fixture-price", "USD", 0, null, 32768, 4096, 1024, 32768, now, now.AddSeconds(60),
    now.AddMinutes(5), [new("fixture-a", "fixture-review", now, 100, 100, true), new("fixture-b", "fixture-review", now, 100, 100, true)],
    new("fixture-entitlement", 1, 10, now.AddMinutes(5), true, false), TransportPolicy: "tls13")
{
    DedicatedSubscription = new(digest, digest),
    SubscriptionInputLimits = route.SubscriptionInputLimits
};
var payload = JsonSerializer.SerializeToUtf8Bytes(managedEvidence, QualifiedGateway.Json);
var signature = signingKey.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
var envelope = JsonSerializer.SerializeToUtf8Bytes(new QualifiedGateway.Envelope(1, "ES256", payload, signature), QualifiedGateway.Json);
var managed = QualifiedGateway.Load(envelope, signingKey.ExportSubjectPublicKeyInfo(), clock, null);
Require(new GrantedEngineeringGateway(managed, grant with { Role = "author" })
    .Plan(plan, work, "fixture prompt", workspace, now).Execution.CoordinationTimeout == providerLimit,
    "managed subscription Build keeps its original coordination limit");

var dispatch = Guid.NewGuid();
var handler = new FailingTransport();
var credential = JsonSerializer.Serialize(new
{
    provider = route.Id, endpoint = route.Endpoint.AbsoluteUri, model = route.Model,
    authentication = route.Authentication, token = "fixture-token", expiresAt = now.AddMinutes(5),
    issuedClientId = "fixture-client", grantedScopes = new[] { "resource.invoke", "chatgpt.tokens.use.direct" }
});
var executor = new OpenAiResponsesProvider(route, _ => handler, _ => credential, clock, diagnosticDispatch: dispatch);
using var diagnostic = new StringWriter();
var stderr = Console.Error;
ExecutionResult result;
try
{
    Console.SetError(diagnostic);
    result = await executor.ExecuteAsync(ExecutionRequest.ForPureInference("private fixture prompt", route.Model, providerLimit));
}
finally
{
    Console.SetError(stderr);
}
var observation = diagnostic.ToString();
Require(handler.Calls == 1 && result is { Status: ExecutionStatus.UnknownProviderOutcome, Usage: null, FinalResponse: null },
    "lost transport retains unknown outcome and never retries");
Require(observation.Contains($"dispatch={dispatch} phase=transport status=UnknownProviderOutcome elapsedMs=", StringComparison.Ordinal) &&
    !observation.Contains("private fixture", StringComparison.Ordinal) && !observation.Contains("fixture-token", StringComparison.Ordinal),
    "transport failure diagnostic contains scoped timing and no request, response or exception text");
var expired = new OpenAiResponsesProvider(route,
    _ => throw new InvalidOperationException("Transport opened after the durable deadline."),
    _ => throw new InvalidOperationException("Credential accessed after the durable deadline."), clock);
Require(await expired.ExecuteAsync(ExecutionRequest.ForPureInference("synthetic prompt", route.Model, providerLimit) with
    { ExecutionDeadlineUtc = now }) is { Status: ExecutionStatus.PolicyUnavailable, Usage: null },
    "the native subscription adapter refuses the exact expired boundary before touching credentials or transport");

var budgetedRoute = route with { PersonalBuildBudget = new(32768, 8192, 262144, 60, 60) };
var outputLimited = await ReadBuildResponse("""
    data: {"type":"response.incomplete","response":{"object":"response","model":"fixture-model","status":"incomplete","incomplete_details":{"reason":"max_output_tokens"},"usage":{"input_tokens":5,"output_tokens":1024,"total_tokens":1029,"input_tokens_details":{"cached_tokens":0}}}}


    """);
Require(outputLimited is { Status: ExecutionStatus.PartialOutput, OutputLimitExceeded: true, Usage.OutputTokens: 1024,
    FinalResponse: null }, "an explicit output token limit preserves reported usage and marks the result for repolicy");
Require(await ReadBuildResponse("""
    data: {"type":"response.incomplete","response":{"object":"response","model":"fixture-model","status":"incomplete","incomplete_details":{"reason":"max_output_tokens"}}}


    """) is { Status: ExecutionStatus.PartialOutput, OutputLimitExceeded: true, Usage: null },
    "output limits without usage do not manufacture an observation");
Require(await ReadBuildResponse(new string('x', budgetedRoute.MaximumResponseStreamBytes + 1)) is
    { Status: ExecutionStatus.InvalidOutput, OutputLimitExceeded: true, Usage: null },
    "an oversized stream is a budget failure with unobserved usage");
Require(await ReadBuildResponse("data: {malformed}\n\n") is
    { Status: ExecutionStatus.InvalidOutput, OutputLimitExceeded: false, Usage: null },
    "malformed streaming is distinct from a proven output limit");
return 0;

Task<ExecutionResult> ReadBuildResponse(string body) => new OpenAiResponsesProvider(budgetedRoute,
    _ => new FixedResponseTransport(body), _ => credential, clock,
    personalIdentityEncoding: true).ExecuteAsync(ExecutionRequest.ForPureInference("synthetic prompt", route.Model, providerLimit));

static void Require(bool condition, string description)
{
    if (!condition)
        throw new InvalidOperationException(description);
    Console.WriteLine($"PASS {description}");
}

sealed class FailingTransport : HttpMessageHandler
{
    public int Calls { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Calls++;
        return Task.FromException<HttpResponseMessage>(new HttpRequestException("private fixture exception",
            inner: null, HttpStatusCode.BadGateway));
    }
}

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

sealed class FixedResponseTransport(string body) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "text/event-stream")
        });
}
