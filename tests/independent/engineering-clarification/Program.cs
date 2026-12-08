using System.Collections.Immutable;

using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

IAtomicSchedulingStorage storage = new FixtureStorage();
var scheduler = new DurableScheduling(storage);
var workspace = Guid.NewGuid();
var owner = Guid.NewGuid();
var admin = Guid.NewGuid();
var run = Guid.NewGuid();
var task = Guid.NewGuid();
const string provider = "fixture-prepaid";
var scope = new StepInputScope(workspace.ToString("D"), task.ToString("D"), "fixture-v1");
var now = DateTimeOffset.UtcNow.AddMinutes(-1);
var output = new ResourceKey(ResourceKind.OutputTokens);
var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
var prepaid = new ResourceKey(ResourceKind.PrepaidDebit, "USD");
var local = new ResourceKey(ResourceKind.LocalComputeSlots);
var configured = await storage.TransactAsync(tx =>
{
    var membership = new[]
    {
        tx.BootstrapWorkspace(workspace, admin),
        tx.ChangeMembership(workspace, admin, owner, 0, MembershipChange.Invite),
        tx.ChangeMembership(workspace, owner, owner, 1, MembershipChange.Accept),
        tx.ChangeMemberCredit(workspace, admin, owner,
            new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 20, "Disposable acceptance"))
    };
    CapacityDefinition[] limits =
    [
        new(Guid.NewGuid(), CapacityScope.Global, null, output, 1_000_000),
        new(Guid.NewGuid(), CapacityScope.Global, null, concurrency, 10),
        new(Guid.NewGuid(), CapacityScope.Provider, provider, output, 1_000_000),
        new(Guid.NewGuid(), CapacityScope.Provider, provider, concurrency, 4),
        new(Guid.NewGuid(), CapacityScope.Global, null, prepaid, 10),
        new(Guid.NewGuid(), CapacityScope.Provider, provider, prepaid, 10),
        CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), workspace, prepaid, 10)
    ];
    return membership.Concat(limits.Select(limit => tx.Configure(limit).Status)).All(s => s == SchedulingStatus.Applied);
});
Require(configured, "fixture-capacity");
var work = new ScheduledWork(run, provider, scope.Task, null, "v02:fixture-v1:Build", scope.Revision,
    ExecutionFunding.Local, [new(output, 4096), new(local, 1)], DateTimeOffset.UnixEpoch);
var definition = new StepInputDefinition(1, "fixture-v1", "Build", WorkflowMode.Build,
    [WorkflowBoundary.Enqueue, WorkflowBoundary.Resume, WorkflowBoundary.Dispatch],
    [new("acceptance", "Which evidence is required?", TimeSpan.FromHours(24),
        [new(ContextOrigin.OwnerDecision, "question-answer")], ["regression"])]);
var graph = new EngineeringStageGraph(1, false, EngineeringStageGraph.Roles(false).Select(role =>
    new EngineeringStageGrant(role, provider, "prepaid-model-v1", ExecutionFunding.PrepaidMonetaryCredit, 1, 4096))
    .ToImmutableArray());
var initial = await scheduler.EnqueueWorkspaceAsync(work, new(definition, new(scope, owner, owner, []), "fixture-v1", [])
{
    UsageQuote = new("fixture-v1", now, now.AddHours(1), 0, true),
    StageGraph = graph
});
Require(initial is { Status: SchedulingStatus.Deferred, Job.State: ScheduledState.AwaitingClarification },
    "initial-question");

var issuer = new FixtureIssuer();
var identity = new ManagementIdentity(new ScopedApiIdentity(new FixtureLinks(owner),
    new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), TimeProvider.System),
    [issuer], "fixture-management");
var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
builder.Services.AddRouting();
builder.WebHost.UseKestrel();
await using var app = builder.Build();
new ClarificationApi(storage, requireMembership: true).Map(app, _ => CryptoEvidence.VerifiedClassical, identity);
var answerRoute = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
    .Single(endpoint => endpoint.RoutePattern.RawText == "/api/v1/runs/{id:guid}/clarification/answer");
var opening = (await storage.ReadAsync()).Clarifications.Last();
await Answer(404, opening.Version, scope with { Revision = "stale-revision" }, "wrong-revision");
await Answer(409, opening.Version - 1, scope, "wrong-version");
await Answer(202, opening.Version, scope, "missing-local-verifier-capacity");
var deferred = await storage.ReadAsync();
Require(deferred.Jobs.Single().Reason == SchedulingReason.MissingCapacity &&
    deferred.Clarifications.Last().Gaps is [{ Key: "budget" }] && deferred.Reservations.IsEmpty,
    "prepaid-clarification-fail-closed");

Require((await scheduler.ConfigureAsync(new(Guid.NewGuid(), CapacityScope.Provider, provider, local, 1))).Status ==
    SchedulingStatus.Applied, "local-verifier-configuration");
var followUp = deferred.Clarifications.Last();
// The valid acceptance answer is already durable. An empty answer requests admission again.
await Answer(204, followUp.Version, scope, "local-verifier-capacity-present", reuse: true);
var closing = await storage.ReadAsync();
Require(closing.Jobs.Single().State == ScheduledState.Queued && closing.Reservations.IsEmpty &&
    closing.Clarifications.Last().Inputs.StageGraph == graph && closing.Accounts.All(a => a.Consumed == 0),
    "prepaid-graph-and-zero-parent-charge");

async Task Answer(int expected, long version, StepInputScope requestedScope, string invariant, bool reuse = false)
{
    var context = new DefaultHttpContext { RequestServices = app.Services };
    context.Features.Set<IHttpMaxRequestBodySizeFeature>(new BodyLimit());
    context.Request.RouteValues["id"] = run.ToString("D");
    context.Request.Headers.Authorization = "Bearer fixture-token";
    context.Request.ContentType = "application/json";
    var values = reuse ? new Dictionary<string, string>() : new() { ["acceptance"] = "regression" };
    var request = JsonSerializer.SerializeToUtf8Bytes(new { version, scope = requestedScope, values },
        new JsonSerializerOptions(JsonSerializerDefaults.Web));
    await using var input = new MemoryStream(request);
    await using var outputStream = new MemoryStream();
    context.Request.Body = input;
    context.Request.ContentLength = request.Length;
    context.Response.Body = outputStream;
    await answerRoute.RequestDelegate!(context);
    Console.WriteLine($"clarification-http invariant={invariant} expected={expected} observed={context.Response.StatusCode}");
    Require(context.Response.StatusCode == expected, invariant);
}

static void Require(bool success, string invariant)
{
    if (!success) throw new InvalidOperationException(invariant);
}

sealed class FixtureStorage : IAtomicSchedulingStorage
{
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken)
    {
        var tx = SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System);
        var result = transition(tx);
        snapshot = tx.Snapshot;
        return Task.FromResult(result);
    }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(snapshot);
}

sealed class BodyLimit : IHttpMaxRequestBodySizeFeature
{
    public bool IsReadOnly => false;
    public long? MaxRequestBodySize { get; set; }
}

sealed class FixtureIssuer : IApiIssuerAdapter
{
    public string Issuer => "https://fixture.invalid";

    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return bearer == "fixture-token" ? new(Issuer, "owner", "fixture-management", ["question:answer"],
            now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical) : null;
    }
}

sealed class FixtureLinks(Guid owner) : IApiIdentityLinks
{
    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuer == "https://fixture.invalid" && subject == "owner" ? new(owner, ApiIdentityKind.User) : null;
}
