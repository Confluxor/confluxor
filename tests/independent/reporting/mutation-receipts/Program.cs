using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

if (args is ["native", var lineage, var port])
{
    await NativeReportReceipts.Run(lineage, int.Parse(port));
    return;
}

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
var store = new ReceiptStore();
var workspace = Guid.NewGuid();
var admin = Guid.NewGuid();
var actor = Guid.NewGuid();
var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
var tasks = await store.TransactAsync(tx =>
{
    tx.BootstrapWorkspace(workspace, admin);
    tx.ChangeMembership(workspace, admin, actor, 0, MembershipChange.Invite);
    tx.ChangeMembership(workspace, actor, actor, 1, MembershipChange.Accept);
    tx.ConfigureWorkSources([new(source, "fixture-source", TimeSpan.FromHours(1), [actor])]);
    var imported = Enumerable.Range(1, 5).Select(number => new SourceIssue(
        $"row-{number}", $"ISSUE-{number}", $"https://fixture.invalid/{number}", store.Now, store.Now,
        "v1", "Synthetic question", null, "open", ["owner"])).ToImmutableArray();
    tx.ApplyWorkSourcePage(source, admin, 0, new(imported), store.Now, null);
    tx.SetSourceMapping(source, admin, "owner", actor, tx.ReadWorkSource(source, admin)!.Version);
    tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, concurrency, 10));
    tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", concurrency, 10));
    return tx.ReadBacklog(workspace, actor, Guid.Empty, 10)!.Value.ToArray();
});
if (tasks.Length != 5) throw new InvalidOperationException("Fixture issue import failed.");
var scheduling = new DurableScheduling(store);
var seeded = new List<(BacklogItem Task, Guid Run)>();
foreach (var task in tasks)
{
    var scope = await store.TransactAsync(tx => tx.ResolveBacklogAuthority(workspace, task.Id, actor))
        ?? throw new InvalidOperationException("Fixture task ownership unavailable.");
    var inputs = new ScheduledStepInputs(new(1, "v1", "analyze", WorkflowMode.Analyze,
        Enum.GetValues<WorkflowBoundary>().ToImmutableArray(),
        [new("ready", "Ready?", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "fixture")], ["yes"])]),
        scope, "fixture", [new(scope.Scope, "ready", "yes", new(ContextOrigin.Repository, "fixture", store.Now, "v1"))])
    { UsageQuote = new("fixture-v1", store.Now, store.Now.AddHours(1), 0, true) };
    var run = Guid.NewGuid();
    var admitted = await scheduling.EnqueueWorkspaceAsync(new(run, "fixture", task.Id.ToString("D"),
        workspace.ToString("D"), "fixture", task.Revision, ExecutionFunding.Local, [new(concurrency, 1)], store.Now), inputs);
    var lease = await scheduling.AcquireAsync(run, "fixture", Guid.NewGuid(), TimeSpan.FromMinutes(2));
    if (admitted.Status != SchedulingStatus.Applied || lease.Job is null ||
        (await scheduling.DispatchGovernedAsync(lease.Job, Guid.NewGuid(), inputs)).Status != SchedulingStatus.Applied ||
        await store.TransactAsync(tx => tx.Settle(lease.Job.Lease!, new(Guid.NewGuid(), run, true, [], "fixture-terminal"))) is not { Status: SchedulingStatus.Applied })
        throw new InvalidOperationException("Fixture terminal authority unavailable.");
    seeded.Add((task, run));
}

var declarationCurrent = true;
var transportCurrent = true;
var config = new ReportingConfiguration(1, [new(workspace, "notice", "team", 90, new(),
    [new(actor, true), new(admin, true)],
    [new(actor, Confirm: true, Correct: true, Annotate: true, Redact: true), new(admin, Redact: true)])])
{ CurrentDeclaration = () => declarationCurrent };
var service = new OutcomeReportingService(store, store, new UnusedExecutions(), config, clock: new FixtureClock(store.Now));
var issuer = new FixtureIdentity(actor, admin, store.Now);
var identity = new ManagementIdentity(new(issuer, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical,
    CryptoRequirement.Classical), new FixtureClock(store.Now)), [issuer], "fixture-api");

var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
builder.Services.AddRouting();
builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
await using var app = builder.Build();
app.Use(async (context, next) =>
{
    if (context.Request.Headers.ContainsKey("Fixture-Withdraw-At-Start"))
        context.Response.OnStarting(() => { transportCurrent = false; return Task.CompletedTask; });
    await next(context);
});
OutcomeReportingApi.Map(app, service, identity,
    _ => transportCurrent ? CryptoEvidence.VerifiedClassical : CryptoEvidence.Unverified, requireDurable: true);
await app.StartAsync(deadline.Token);
var origin = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = origin };
var root = $"/api/v1/workspaces/{workspace:D}/reports/tasks/";
var count = 0;

var expiredOperation = Guid.NewGuid();
store.ExpiringRegistration = seeded[0].Run;
var expiredResponse = await Post(root + seeded[0].Task.Id.ToString("D") + "/outcomes", Outcome(expiredOperation, seeded[0].Run));
Check(expiredResponse == (404, "") && store.Entries.All(row => row.EventId != expiredOperation),
    "database retention cutoff suppresses the write while the Worker clock would still allow it");
store.ExpiringRegistration = null;

var reviewOperation = Guid.NewGuid();
var reviewPath = root + seeded[0].Task.Id.ToString("D") + "/outcomes";
var review = Outcome(reviewOperation, seeded[0].Run);
var positive = await Post(reviewPath, review);
Check(positive == (200, """{"status":"Applied","revision":1}""") &&
    store.Handoffs.Single() is { Kind: ReportingMutationKind.Confirmation, Entry.EventId: var operation } && operation == reviewOperation,
    "outcome returns the existing wire receipt only after exact observed durable handoff");
Check(await Post(reviewPath, review) == (200, """{"status":"AlreadyApplied","revision":1}""") &&
    store.Entries.Count(entry => entry.EventId == reviewOperation) == 1, "same actor replays the original outcome without a duplicate write");
Check(await Post(reviewPath, Outcome(reviewOperation, seeded[0].Run, "Rejected")) == (409, ""),
    "changed input under the same operation receives a masked conflict");

var annotationOperation = Guid.NewGuid();
var annotationPath = root + seeded[0].Task.Id.ToString("D") + "/signals";
var body = Signal(annotationOperation, seeded[0].Run);
store.AfterAppend = () => throw new IOException("Synthetic commit acknowledgement loss.");
Check(await Post(annotationPath, body) == (503, "") && store.Entries.Any(entry => entry.EventId == annotationOperation),
    "unacknowledged annotation creates no response receipt");
store.AfterAppend = null;
Check(await Post(annotationPath, body) == (200, """{"status":"AlreadyApplied","revision":1}""") &&
    store.Handoffs.Last().Kind == ReportingMutationKind.Annotation, "exact annotation retry verifies the stored row");
store.BeforeHandoff = () => store.Remove(annotationOperation);
Check(await Post(annotationPath, body) == (409, ""), "mutation of the observed scheduler state suppresses the exact receipt");
store.BeforeHandoff = null;

var withdrawnOperation = Guid.NewGuid();
var withdrawalPath = root + seeded[1].Task.Id.ToString("D") + "/signals";
store.AfterAppend = () => declarationCurrent = false;
Check(await Post(withdrawalPath, Signal(withdrawnOperation, seeded[1].Run)) == (401, "") &&
    store.Entries.Any(entry => entry.EventId == withdrawnOperation), "post-commit report declaration withdrawal suppresses bytes");
declarationCurrent = true;
store.AfterAppend = null;

var startOperation = Guid.NewGuid();
var startPath = root + seeded[2].Task.Id.ToString("D") + "/signals";
var captured = await CaptureWithdrawal(startPath, Signal(startOperation, seeded[2].Run));
var headerEnd = captured.IndexOf("\r\n\r\n", StringComparison.Ordinal);
Check(!transportCurrent && (headerEnd < 0 || captured.Length == headerEnd + 4) &&
    store.Handoffs.All(receipt => receipt.Entry.EventId != startOperation),
    "configured transport withdrawal at real Kestrel response start releases zero body bytes");
transportCurrent = true;

var redactOperation = Guid.NewGuid();
var redactPath = root + seeded[3].Task.Id.ToString("D") + "/redactions/" + redactOperation.ToString("D");
Check(await Post(redactPath, null) == (200, """{"status":"Applied","revision":1}""") &&
    await Post(redactPath, null) == (200, """{"status":"AlreadyApplied","revision":1}""") &&
    store.Handoffs.Last().Kind == ReportingMutationKind.Redaction,
    "original actor may receive and replay an exact redaction receipt");
Check(await Post(redactPath, null, "admin") == (404, ""), "another authorized redactor cannot infer the original receipt");
var legacyMarker = Guid.NewGuid();
store.Entries.Add(new(workspace, legacyMarker, ReportingEntryKind.Redaction, seeded[4].Task.Id, 1, store.Now, "{}"));
var legacyPath = root + seeded[4].Task.Id.ToString("D") + "/redactions/" + legacyMarker.ToString("D");
Check(await Post(legacyPath, null) == (404, "") &&
    await Post(legacyPath[..legacyPath.LastIndexOf('/')].Replace("/redactions", "/signals", StringComparison.Ordinal),
        Signal(Guid.NewGuid(), seeded[4].Run)) == (404, ""),
    "historical actorless marker remains suppressive and supplies no replay receipt");

store.BeforeHandoff = () => store.TransactAsync(tx => tx.ChangeMembership(workspace, admin, actor, 2, MembershipChange.Disable))
    .GetAwaiter().GetResult();
Check(await Post(reviewPath, review) == (404, "") && await Post(reviewPath, review) == (404, ""),
    "late membership withdrawal prevents selected receipt and future replay");

Console.WriteLine($"Report mutation receipt checks: {count} passed, 0 failed, 0 skipped.");

async Task<(int Code, string Body)> Post(string path, string? json, string credential = "actor")
{
    using var request = new HttpRequestMessage(HttpMethod.Post, path);
    request.Headers.Authorization = new("Bearer", credential);
    if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
    using var response = await http.SendAsync(request, deadline.Token);
    return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(deadline.Token));
}

async Task<string> CaptureWithdrawal(string path, string json)
{
    using var socket = new TcpClient();
    await socket.ConnectAsync(IPAddress.Loopback, origin.Port, deadline.Token);
    await using var stream = socket.GetStream();
    var command = $"POST {path} HTTP/1.1\r\nHost: {origin.Authority}\r\nAuthorization: Bearer actor\r\n" +
        $"Fixture-Withdraw-At-Start: yes\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(json)}\r\nConnection: close\r\n\r\n{json}";
    await stream.WriteAsync(Encoding.UTF8.GetBytes(command), deadline.Token);
    using var wire = new MemoryStream();
    try { await stream.CopyToAsync(wire, deadline.Token); }
    catch (IOException error) when (error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset }) { }
    return Encoding.UTF8.GetString(wire.ToArray());
}

static string Outcome(Guid operation, Guid run, string disposition = "Accepted") =>
    JsonSerializer.Serialize(new { operation, expectedRevision = 0, run, disposition });
static string Signal(Guid operation, Guid run) =>
    JsonSerializer.Serialize(new { operation, expectedRevision = 0, run, kind = "Intake",
        intake = new { revision = "v1", readiness = "Unknown" } });

void Check(bool condition, string name)
{
    if (!condition) throw new InvalidDataException(name);
    ++count;
    Console.WriteLine("PASS " + name);
}

sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

sealed class FixtureIdentity(Guid actor, Guid admin, DateTimeOffset now) : IApiIssuerAdapter, IApiIdentityLinks
{
    public string Issuer => "fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) => subject switch
    {
        "actor" => new(actor, ApiIdentityKind.User),
        "admin" => new(admin, ApiIdentityKind.User),
        _ => null
    };
    public VerifiedApiToken? VerifyAccessToken(string bearer) => new(Issuer, bearer, "fixture-api", ["report:write"],
        now, now, now.AddMinutes(2), CryptoEvidence.VerifiedClassical);
}

sealed class ReceiptStore : IAtomicSchedulingStorage, IReportingEvidenceStore, IWorkspaceResourceObservations, IWorkspaceResponseDelivery
{
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;
    private long version;
    internal DateTimeOffset Now { get; } = DateTimeOffset.UtcNow;
    internal List<ReportingEntry> Entries { get; } = [];
    internal List<WorkspaceProjection.OutcomeMutationReceipt> Handoffs { get; } = [];
    internal Action? AfterAppend { get; set; }
    internal Action? BeforeHandoff { get; set; }

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> apply, CancellationToken token = default)
    {
        var tx = new SchedulingTransaction(snapshot, Now);
        var result = apply(tx);
        snapshot = tx.Snapshot;
        ++version;
        return Task.FromResult(result);
    }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(snapshot);
    public Task<ImmutableArray<ReportingEntry>> ReadReportingAsync(Guid workspace, CancellationToken token) =>
        Task.FromResult(Entries.Where(row => row.Workspace == workspace).ToImmutableArray());
    public Task<int> PruneReportingAsync(Guid workspace, DateTimeOffset beforeUtc, CancellationToken token) => Task.FromResult(0);

    internal Guid? ExpiringRegistration;

    public Task<ReportingWriteStatus> AppendReportingAsync(ReportingEntry entry, long expected, Func<SchedulingTransaction, bool> authorize,
        CancellationToken token)
    {
        var current = snapshot;
        var dbTime = Now;
        if (ExpiringRegistration is { } run)
        {
            current = snapshot with { Clarifications = snapshot.Clarifications.Select(row =>
                row.JobId == run && row.Kind == ClarificationEventKind.Registered
                    ? row with { RecordedAt = Now.AddDays(-90).AddSeconds(1) } : row).ToImmutableArray() };
            dbTime = Now.AddSeconds(2);
        }
        if (!authorize(new SchedulingTransaction(current, dbTime))) return Task.FromResult(ReportingWriteStatus.Denied);
        if (entry.Kind == ReportingEntryKind.Signal && Entries.Any(row => row.Kind == ReportingEntryKind.Redaction &&
            row.Workspace == entry.Workspace && row.LogicalId.ToString("D") == JsonDocument.Parse(entry.PayloadJson)
                .RootElement.GetProperty("signal").GetProperty("task").GetString()))
            return Task.FromResult(ReportingWriteStatus.Denied);
        var recorded = Entries.SingleOrDefault(row => row.Workspace == entry.Workspace && row.EventId == entry.EventId);
        if (recorded is not null)
            return Task.FromResult(recorded == entry ? ReportingWriteStatus.AlreadyApplied : ReportingWriteStatus.Conflict);
        Entries.Add(entry);
        ++version;
        AfterAppend?.Invoke();
        return Task.FromResult(ReportingWriteStatus.Applied);
    }

    internal void Remove(Guid operation)
    {
        Entries.RemoveAll(row => row.EventId == operation);
        ++version;
    }

    public Task<WorkspaceResourceObservation<T>> ObserveWorkspaceResourceAsync<T>(Func<SchedulingTransaction, WorkspaceResourceValue<T>?> project,
        CancellationToken token) => Task.FromResult(new WorkspaceResourceObservation<T>(version, project(new SchedulingTransaction(snapshot, Now))));

    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> current, Func<CancellationToken, Task> beginWrite, CancellationToken token)
    {
        BeforeHandoff?.Invoke();
        if (projection is not WorkspaceProjection.OutcomeMutationReceipt receipt || !current() ||
            !new SchedulingTransaction(snapshot, Now).IsActiveMember(receipt.Entry.Workspace, actor))
            return SchedulingStatus.Denied;
        if (receipt.SchedulerVersion != version) return SchedulingStatus.Conflict;
        if (!Entries.Contains(receipt.Entry)) return SchedulingStatus.Denied;
        await beginWrite(token);
        Handoffs.Add(receipt);
        return SchedulingStatus.Applied;
    }
}

sealed class UnusedExecutions : IOrchestrationPersistence
{
    public Task<PersistenceWriteResult> RegisterProjectAsync(ProjectMetadata value, CancellationToken token) => throw new NotSupportedException();
    public Task<PersistenceWriteResult> RegisterTaskAsync(TaskMetadata value, CancellationToken token) => throw new NotSupportedException();
    public Task<PersistenceWriteResult> CreateExecutionAsync(ExecutionRecord value, CancellationToken token) => throw new NotSupportedException();
    public Task<PersistenceWriteResult> StartExecutionAsync(Guid id, long version, Guid attempt, DateTimeOffset at,
        ImmutableArray<ExecutionStageEvidence> stages, CancellationToken token) => throw new NotSupportedException();
    public Task<PersistenceWriteResult> FinishExecutionAsync(Guid id, long version, DateTimeOffset at, ExecutionCompletion completion,
        ImmutableArray<ExecutionStageEvidence> stages, CancellationToken token) => throw new NotSupportedException();
    public Task<PersistenceWriteResult> AppendQuotaObservationAsync(ProviderQuotaObservation value, CancellationToken token) => throw new NotSupportedException();
    public Task<ExecutionRecord?> GetExecutionAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    public Task<HistoryPage<ExecutionRecord, HistoryCursor>> ReadExecutionHistoryAsync(string task, string? project,
        HistoryQuery query, CancellationToken token) => throw new NotSupportedException();
    public Task<HistoryPage<PersistedStageEvidence, StageHistoryQuery>> ReadStageHistoryAsync(Guid id,
        StageHistoryQuery query, CancellationToken token) => throw new NotSupportedException();
    public Task<HistoryPage<ProviderQuotaObservation, HistoryCursor>> ReadQuotaHistoryAsync(string provider,
        HistoryQuery query, CancellationToken token) => throw new NotSupportedException();
}
