using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;
using Orchestrix.Worker.Management;
using Orchestrix.Worker.WorkSources;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var ct = timeout.Token;
var clock = new FixtureClock();
PostgreSqlConnectionSource? runtime = null;
IAtomicSchedulingStorage raw;
if (args is ["native", var name, var portText] && int.TryParse(portText, out var port) &&
    port is >= 1024 and <= 65535 && Console.IsInputRedirected)
{
    var lineage = name switch
    {
        "portable" => PostgreSqlMigrationLineage.PortableV1,
        "legacy" => PostgreSqlMigrationLineage.Legacy,
        _ => throw new ArgumentException("Unsupported fixture lineage.")
    };
    var deployment = lineage == PostgreSqlMigrationLineage.Legacy ? PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
    var secret = Console.ReadLine() ?? throw new InvalidDataException("Missing disposable fixture input.");
    PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) =>
        new(new PostgreSqlConnectionOptions(purpose, PostgreSqlTlsMode.DisableOnLoopback, deployment, lineage)
        {
            Host = "127.0.0.1", Port = port, Database = deployment.Test.Database,
            Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? deployment.Test.Migrator : deployment.Test.Runtime
        }, secret);
    await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration))
    {
        var report = await new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage)).RunAsync(migration,
            new(MigrationAction.Apply, AllowMigration: true), ct);
        if (report.Error != MigrationError.None) throw new InvalidDataException("Fixture migration failed.");
    }
    runtime = Connect(PostgreSqlConnectionPurpose.TestRuntime);
    raw = new PostgreSqlOrchestrationPersistence(runtime);
}
else if (args.Length == 0) raw = new InMemoryBoundary(clock);
else throw new ArgumentException("Unexpected fixture invocation.");
await using var database = runtime;

var storage = new InstrumentedBoundary(raw);
var workspace = Guid.NewGuid();
var admin = Guid.NewGuid();
var member = Guid.NewGuid();
var outsider = Guid.NewGuid();
var connection = Guid.NewGuid();
const string provider = "fixture-question";
const string container = "private-container";
const string protectedTitle = "private task title";
const string privateQuestion = "Supply the trusted decision?";
var source = new WorkSourceKey(workspace, connection, container);
var checks = 0;
void Check(bool condition, string description)
{
    if (!condition) throw new InvalidDataException(description);
    checks++;
    Console.WriteLine("PASS " + description);
}
await raw.TransactAsync(tx =>
{
    tx.BootstrapWorkspace(workspace, admin);
    tx.ChangeMembership(workspace, admin, member, 0, MembershipChange.Invite);
    tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept);
    var slots = new ResourceKey(ResourceKind.ConcurrentExecutions);
    tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, slots, 5));
    tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, provider, slots, 5));
    tx.ConfigureWorkSources([new(source, "fixture-source", TimeSpan.FromMinutes(5), [admin, member])]);
    var now = tx.TransactionTime;
    var issue = new SourceIssue("issue-one", "TEST-1", "https://example.invalid/issues/one", now, now,
        "source-v1", protectedTitle, null, "open", ["account"]);
    if (tx.ApplyWorkSourcePage(source, admin, 0, new([issue]), now, null) != SchedulingStatus.Applied ||
        tx.SetSourceMapping(source, admin, "account", member, 1) != SchedulingStatus.Applied)
        throw new InvalidDataException("Fixture import failed.");
    return true;
}, ct);
var taskId = (await raw.ReadAsync(ct)).WorkSources.Single(item => item.Registration.Key == source).Tasks.Single().Id;

async Task<(Guid Job, StepInputScope Scope, long Version)> PrepareQuestion(string scope, Guid owner)
{
    var input = new StepInputScope(scope, Guid.NewGuid().ToString("D"), "question-revision");
    var job = Guid.NewGuid();
    var now = DateTimeOffset.UtcNow;
    if (raw is PostgreSqlOrchestrationPersistence relational &&
        await relational.RegisterTaskAsync(new(input.Task, null, now), ct) != PersistenceWriteResult.Applied)
        throw new InvalidDataException("Fixture task registration failed.");
    var work = new ScheduledWork(job, provider, input.Task, null, "fixture-read", input.Revision, ExecutionFunding.Local, [], now);
    var definition = new StepInputDefinition(1, "question-policy", "investigate", WorkflowMode.Analyze,
        [WorkflowBoundary.Enqueue, WorkflowBoundary.Resume],
        [new("approve", privateQuestion, TimeSpan.FromHours(1), [new(ContextOrigin.OwnerDecision, "question-answer")], ["yes"])]);
    var inputs = new ScheduledStepInputs(definition, new(input, owner, owner, []), "checkpoint", []);
    var scheduler = new DurableScheduling(raw);
    var result = Guid.TryParse(scope, out _) ? await scheduler.EnqueueWorkspaceAsync(work, inputs, ct) :
        await scheduler.EnqueueGovernedAsync(work, inputs, ct);
    if (result.Job is not { State: ScheduledState.AwaitingClarification } waiting)
        throw new InvalidDataException("Fixture question could not be opened.");
    return (job, input, waiting.Version);
}
var question = await PrepareQuestion(workspace.ToString("D"), member);
var standalone = await PrepareQuestion("declared-custom-scope", admin);
var actors = new Actors(admin, member, outsider);
var identity = new ManagementIdentity(new(actors, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical),
    TimeProvider.System), [actors], "fixture-resource");
var epochCurrent = true;
Action? duringStart = null;
var builder = WebApplication.CreateEmptyBuilder(new() { Args = [] });
builder.Services.AddRouting();
builder.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback, 0));
await using var app = builder.Build();
app.Use(async (context, next) =>
{
    context.Response.OnStarting(() => { duringStart?.Invoke(); return Task.CompletedTask; });
    await next(context);
});
var backlog = new WorkSourceBacklog(storage, [], clock);
BacklogApi.Map(app, storage, backlog, identity, _ => CryptoEvidence.VerifiedClassical, clock,
    currentEpoch: () => epochCurrent, requireDurableAuthority: true);
new ClarificationApi(storage, requireMembership: false, currentEpoch: () => epochCurrent, requireDurableAuthority: true)
    .Map(app, _ => CryptoEvidence.VerifiedClassical, identity);
await app.StartAsync(ct);
using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
{
    BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
};
var workspaceRoot = $"/api/v1/workspaces/{workspace:D}";
var backlogPath = workspaceRoot + "/backlog";
var sourcePath = workspaceRoot + $"/work-sources/{connection:D}";
static string QuestionPath((Guid Job, StepInputScope Scope, long Version) value) =>
    $"/api/v1/runs/{value.Job:D}/clarification?workspace={value.Scope.Workspace}&task={value.Scope.Task}&revision={value.Scope.Revision}";
async Task<(int Code, byte[] Bytes, bool NoStore)> Request(string path, string token = "member", HttpMethod? method = null)
{
    using var req = new HttpRequestMessage(method ?? HttpMethod.Get, path);
    req.Headers.Authorization = new("Bearer", token);
    using var res = await http.SendAsync(req, ct);
    return ((int)res.StatusCode, await res.Content.ReadAsByteArrayAsync(ct), res.Headers.CacheControl?.NoStore == true);
}
static string[] Keys(byte[] bytes) => JsonSerializer.Deserialize<JsonElement>(bytes).EnumerateObject().Select(property => property.Name).ToArray();
static string Text(byte[] bytes) => System.Text.Encoding.UTF8.GetString(bytes);
const string sourceQuery = "?container=" + container;
var page = await Request(backlogPath + "?limit=1");
Check(page.Code == 200 && page.NoStore && Text(page.Bytes).Contains(protectedTitle) &&
    storage.LastProjection is WorkspaceProjection.SchedulerResource.BacklogPage { Limit: 1, SourceUntil: not null },
    "backlog page preserves response and binds earliest visible source deadline");
var item = await Request(backlogPath + "/" + taskId);
Check(item.Code == 200 && Keys(item.Bytes).Contains("issue") &&
    storage.LastProjection is WorkspaceProjection.SchedulerResource.BacklogTask { SourceUntil: not null },
    "exact task read retains the original detail shape and freshness");
var checkpoint = await Request(sourcePath + sourceQuery, "admin");
Check(checkpoint.Code == 200 && Keys(checkpoint.Bytes).SequenceEqual(["version", "availability", "freshUntil", "retryAt", "more"]) &&
    storage.LastProjection is WorkspaceProjection.SchedulerResource.Source { Kind: WorkspaceProjection.SchedulerResource.SourceKind.Checkpoint },
    "source checkpoint retains the original public wire envelope");
var history = await Request(sourcePath + "/history" + sourceQuery, "admin");
Check(history.Code == 200 && JsonSerializer.Deserialize<JsonElement>(history.Bytes).GetArrayLength() == 2 &&
    storage.LastProjection is WorkspaceProjection.SchedulerResource.Source { Kind: WorkspaceProjection.SchedulerResource.SourceKind.History },
    "source history is delivered through an admin-scoped scheduler resource");
var opened = await Request(QuestionPath(question));
Check(opened.Code == 200 && Keys(opened.Bytes).SequenceEqual(["id", "version", "gaps"]) && Text(opened.Bytes).Contains("trusted decision") &&
    storage.LastProjection is WorkspaceProjection.SchedulerResource.Clarification { RequireMembership: false },
    "clarification preserves exact question shape and validated owner");
var questionDigest = Convert.ToHexStringLower(SHA256.HashData(opened.Bytes));
Check(storage.LastDigest == questionDigest, "journal boundary receives the SHA-256 of the exact written bytes");
Check((await Request(QuestionPath(standalone), "admin")).Code == 200 &&
    storage.LastProjection is WorkspaceProjection.SchedulerResource.Clarification { Scope.Workspace: "declared-custom-scope" },
    "standalone explicitly declared non-GUID scope is still usable");
Check((await Request(backlogPath, "outsider")).Code == 404 &&
    (await Request(QuestionPath(question), "admin")).Code == 404 &&
    (await Request(sourcePath + sourceQuery, "member")).Code == 404,
    "unrelated linked actor, other question owner and non-admin source reader cannot cross resources with valid scopes");
storage.BeforeDelivery = () => raw.TransactAsync(tx =>
{
    if (tx.SetSourceMapping(source, admin, "changed", member, 2) != SchedulingStatus.Applied)
        throw new InvalidDataException("Fixture mapping change failed.");
    return true;
}, ct);
var changed = await Request(backlogPath + "/" + taskId);
Check(changed.Code == 409 && changed.Bytes.Length == 0, "source revision changed between projection and handoff sends no stale bytes");
storage.BeforeDelivery = () => raw.TransactAsync(tx =>
{
    return tx.AssignQuestion(question.Job, question.Version, question.Scope, member, admin, []);
}, ct);
var reassigned = await Request(QuestionPath(question));
Check(reassigned.Code == 409 && reassigned.Bytes.Length == 0 && (await Request(QuestionPath(question))).Code == 404,
    "question delegate/owner changes fence an earlier response and withdraw access");
if (runtime == null)
{
    var beforeExpiry = clock.GetUtcNow();
    storage.BeforeDelivery = () => { clock.Now = beforeExpiry.AddMinutes(6); return Task.CompletedTask; };
    var expired = await Request(backlogPath + "/" + taskId);
    Check(expired.Code == 404 && expired.Bytes.Length == 0, "time-only source expiry denies response without a scheduler mutation");
    clock.Now = beforeExpiry;
}
storage.BeforeDelivery = () => { epochCurrent = false; return Task.CompletedTask; };
var withdrawn = await Request(sourcePath + "/history" + sourceQuery, "admin");
Check(withdrawn.Code == 404 && withdrawn.Bytes.Length == 0, "process epoch withdrawal after a source snapshot withholds data");
epochCurrent = true;
duringStart = () => epochCurrent = false;
try
{
    var handoff = await Request(backlogPath + "/" + taskId);
    Check(handoff.Bytes.Length == 0, "late process epoch withdrawal withholds response bytes");
}
catch (HttpRequestException)
{
    Check(true, "late process epoch withdrawal aborts response at Kestrel handoff");
}
duringStart = null;
epochCurrent = true;
storage.BeforeMutationCommit = () => actors.DelegateVerified = false;
var assignment = await Request(backlogPath + $"/{taskId}/assignment?revision=wrong&owner={member}", "admin", HttpMethod.Put);
Check(assignment.Code == 409, "stale assignment cannot mutate the current task");
actors.DelegateVerified = true;
var revision = (await raw.ReadAsync(ct)).WorkSources.Single(s => s.Registration.Key == source).Checkpoint.Version;
storage.BeforeMutationCommit = () => actors.DelegateVerified = false;
var mapping = await Request(sourcePath + $"/mapping?container={container}&account=late&verifiedPrincipal={member}&version={revision}", "admin", HttpMethod.Put);
Check(mapping.Code == 404 && !(await raw.ReadAsync(ct)).WorkSources.Single(s => s.Registration.Key == source).Mappings.Any(m => m.Account == "late"),
    "verified mapping target withdrawal before commit rolls back source effect");
actors.DelegateVerified = true;
Check((await Request(sourcePath + $"/mapping?container={container}&account=late&verifiedPrincipal={member}&version={revision}", "admin", HttpMethod.Put)).Code == 204,
    "current workspace admin and target retain existing mapping wire semantics");
storage.BeforeDelivery = () => raw.TransactAsync(tx =>
{
    if (tx.ChangeMembership(workspace, admin, member, 2, MembershipChange.Disable) != SchedulingStatus.Applied)
        throw new InvalidDataException("Fixture could not withdraw membership.");
    return true;
}, ct);
var revokedMember = await Request(backlogPath + "/" + taskId);
Check(revokedMember.Code == 404 && revokedMember.Bytes.Length == 0, "membership withdrawal after observation sends no task body");
epochCurrent = false;
var answerPath = $"/api/v1/runs/{standalone.Job:D}/clarification/answer";
Check((await Request(answerPath, "admin", HttpMethod.Post)).Code == 401 &&
    (await raw.ReadAsync(ct)).Jobs.Single(job => job.Work.Id == standalone.Job).Version == standalone.Version,
    "process fence prevents entering the clarification write boundary");
await app.StopAsync(ct);
if (runtime != null) Console.WriteLine($"FIXTURE_RESPONSE_SHA256 {questionDigest}");
Console.WriteLine($"Clarification and backlog delivery checks: {checks} passed, 0 failed, 0 skipped.");

sealed class FixtureClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => Now;
}

sealed class Actors(Guid admin, Guid member, Guid outsider) : IApiIssuerAdapter, IApiIdentityLinks
{
    public string Issuer => "fixture";
    public bool DelegateVerified { get; set; } = true;
    public bool IsVerifiedUser(Guid actor) => actor == admin || actor == member && DelegateVerified;
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == Issuer ? subject switch
    {
        "admin" => new(admin, ApiIdentityKind.User),
        "member" => new(member, ApiIdentityKind.User),
        "outsider" => new(outsider, ApiIdentityKind.User),
        _ => null
    } : null;
    public VerifiedApiToken? VerifyAccessToken(string token)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        return new(Issuer, token, "fixture-resource", ["workspace:read", "workspace:admin", "question:read", "question:answer"],
            now, now, now.AddMinutes(1), CryptoEvidence.VerifiedClassical);
    }
}

sealed class InstrumentedBoundary(IAtomicSchedulingStorage real) : IAtomicSchedulingStorage, IWorkspaceResourceObservations,
    IWorkspaceResponseDelivery, IWorkspaceBacklogChanges, IGovernanceDecisionJournal
{
    public WorkspaceProjection? LastProjection { get; private set; }
    public string? LastDigest { get; private set; }
    public Func<Task>? BeforeDelivery { get; set; }
    public Action? BeforeMutationCommit { get; set; }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken ct = default) => real.ReadAsync(ct);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken ct = default) => real.TransactAsync(transition, ct);
    public Task<WorkspaceResourceObservation<T>> ObserveWorkspaceResourceAsync<T>(Func<SchedulingTransaction, WorkspaceResourceValue<T>?> project,
        CancellationToken ct) => ((IWorkspaceResourceObservations)real).ObserveWorkspaceResourceAsync(project, ct);
    public Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> current, Func<CancellationToken, Task> write, CancellationToken ct) =>
        DeliverCheckedResponseAsync(actor, projection, payload, current, (_, token) => write(token), ct);
    public async Task<SchedulingStatus> DeliverCheckedResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> current, Func<Func<bool>, CancellationToken, Task> write, CancellationToken ct)
    {
        LastProjection = projection;
        LastDigest = Convert.ToHexStringLower(SHA256.HashData(payload.Span));
        var before = BeforeDelivery;
        BeforeDelivery = null;
        if (before != null) await before();
        return await ((IWorkspaceResponseDelivery)real).DeliverCheckedResponseAsync(actor, projection, payload, current, write, ct);
    }
    public Task<SchedulingStatus> ApplyBacklogChangeAsync(Func<SchedulingTransaction, SchedulingStatus> change, Func<bool> current, CancellationToken ct)
    {
        var before = BeforeMutationCommit;
        BeforeMutationCommit = null;
        var checks = 0;
        return ((IWorkspaceBacklogChanges)real).ApplyBacklogChangeAsync(change, () =>
        {
            if (++checks == 2) before?.Invoke();
            return current();
        }, ct);
    }
    public Task RecordGovernanceDecisionAsync(GovernanceAttribution attribution, SecurityDecision classification, CancellationToken ct) =>
        real is IGovernanceDecisionJournal journal ? journal.RecordGovernanceDecisionAsync(attribution, classification, ct) : Task.CompletedTask;
}

sealed class InMemoryBoundary(FixtureClock clock) : IAtomicSchedulingStorage, IWorkspaceResourceObservations, IWorkspaceResponseDelivery, IWorkspaceBacklogChanges
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;
    private long version;
    public async Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> update, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            var tx = SchedulingTransaction.ReadAtCurrentTime(snapshot, clock);
            var result = update(tx);
            snapshot = tx.Snapshot;
            version++;
            return result;
        }
        finally { gate.Release(); }
    }
    public async Task<SchedulingSnapshot> ReadAsync(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try { return snapshot; }
        finally { gate.Release(); }
    }
    public async Task<WorkspaceResourceObservation<T>> ObserveWorkspaceResourceAsync<T>(Func<SchedulingTransaction, WorkspaceResourceValue<T>?> project, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { return new(version, project(SchedulingTransaction.ReadAtCurrentTime(snapshot, clock))); }
        finally { gate.Release(); }
    }
    public Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> current, Func<CancellationToken, Task> write, CancellationToken ct) =>
        DeliverCheckedResponseAsync(actor, projection, payload, current, (_, token) => write(token), ct);
    public async Task<SchedulingStatus> DeliverCheckedResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> current, Func<Func<bool>, CancellationToken, Task> write, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            bool Allowed() => current() && (projection.ExpiresAt is not { } until || clock.GetUtcNow() < until);
            if (!Allowed()) return SchedulingStatus.Denied;
            if (projection is WorkspaceProjection.SchedulerResource.BacklogTask task &&
                !SchedulingTransaction.ReadAtCurrentTime(snapshot, clock).IsActiveMember(task.Workspace, actor))
                return SchedulingStatus.Denied;
            if (projection is not WorkspaceProjection.SchedulerResource resource || resource.SchedulerVersion != version)
                return SchedulingStatus.Conflict;
            await write(Allowed, ct);
            return SchedulingStatus.Applied;
        }
        finally { gate.Release(); }
    }
    public async Task<SchedulingStatus> ApplyBacklogChangeAsync(Func<SchedulingTransaction, SchedulingStatus> change, Func<bool> current, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (!current()) return SchedulingStatus.Denied;
            var tx = SchedulingTransaction.ReadAtCurrentTime(snapshot, clock);
            var result = change(tx);
            if (result != SchedulingStatus.Applied || !current()) return result == SchedulingStatus.Applied ? SchedulingStatus.Denied : result;
            snapshot = tx.Snapshot;
            version++;
            return result;
        }
        finally { gate.Release(); }
    }
}
