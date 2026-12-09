using System.Net;
using System.Reflection;
using System.Security.Cryptography;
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
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Worker.Management;

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var time = DateTimeOffset.UtcNow;
time = time.AddTicks(-(time.Ticks % TimeSpan.TicksPerMicrosecond));
var store = new CorrelationStore(time);
var workspace = Guid.NewGuid();
var admin = Guid.NewGuid();
var deployment = Guid.NewGuid();
var dispatch = Guid.NewGuid();
var job = new ScheduledWork(Guid.NewGuid(), "fixture", "synthetic-task", "synthetic-project", "fixture",
    "v1", ExecutionFunding.Local, [], time);
await store.TransactAsync(tx =>
{
    tx.BootstrapWorkspace(workspace, admin);
    var slots = new ResourceKey(ResourceKind.ConcurrentExecutions);
    tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, slots, 2));
    tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", slots, 2));
    return true;
}, deadline.Token);
var scheduler = new DurableScheduling(store);
var scope = new StepInputScope(workspace.ToString("D"), job.TaskId, job.WorkVersion);
var inputs = new ScheduledStepInputs(new(1, "p", "step", WorkflowMode.Analyze, [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch],
    [new("approved", "Approved?", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "fixture")], ["yes"])]),
    new(scope, admin, admin, []), "checkpoint", [new(scope, "approved", "yes", new(ContextOrigin.Repository, "fixture", time, "v1"))]);
if ((await scheduler.EnqueueWorkspaceAsync(job, inputs)).Status != SchedulingStatus.Applied ||
    (await scheduler.AcquireAsync(job.Id, "fixture", Guid.NewGuid(), TimeSpan.FromMinutes(1))).Job is not { } leased ||
    (await scheduler.DispatchGovernedAsync(leased, dispatch, inputs)).Status != SchedulingStatus.Applied)
    throw new InvalidDataException("Synthetic unsettled work was not seeded.");
var version = (await scheduler.CancelAsync(job.Id)).Job!.Version;
var terminal = new ExecutionRecord(dispatch, job.TaskId, job.ProjectId, job.ProviderId,
    ExecutionMode.PureInference, time).Finish(1, time,
        ExecutionCompletion.FromResult(new(CoordinatedExecutionOutcome.BudgetDenied, CoordinationReason.BudgetPolicy,
            [], TimeSpan.Zero, new() { Attempts = 0 }), false));
var lookups = 0;
var service = new WorkspaceReconciliation(store, (id, _) =>
{
    lookups++;
    return Task.FromResult(id == dispatch ? terminal : null);
}, TimeProvider.System);

var grants = Directory.CreateTempSubdirectory("orx-reconcile-correlation-");
var grantPath = Path.Combine(grants.FullName, "grants.json");
try
{
    var grantBytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, deployment, grants = new[]
    {
        new { principal = admin, operation = "installation.finance.read" },
        new { principal = admin, operation = "installation.finance.reconcile" }
    } });
    File.WriteAllBytes(grantPath, grantBytes);
    InstallationGrantActivation.Activate(grantPath, deployment, InstallationGrantActivation.First,
        Convert.ToHexStringLower(SHA256.HashData(grantBytes)));
    var issuer = new CorrelationIssuer(admin, time);
    var identity = new ManagementIdentity(new(issuer, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical,
        CryptoRequirement.Classical), TimeProvider.System), [issuer], "fixture");
    var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
    builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
    builder.Services.AddRouting();
    await using var app = builder.Build();
    var transport = true;
    CryptoEvidence Transport(HttpContext _) => transport ? CryptoEvidence.VerifiedClassical : CryptoEvidence.Unverified;
    InstallationManagementApi.MapBilling(app, identity, Transport, store, grantPath, deployment, service, store);
    ReconciliationApi.Map(app, service, identity, Transport);
    await app.StartAsync(deadline.Token);
    using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false })
    {
        BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()),
        Timeout = TimeSpan.FromSeconds(10)
    };
    var route = $"/api/v1/workspaces/{workspace:D}/reconciliation";
    var billing = JsonSerializer.Serialize(new { version = 1, operation = dispatch, workspace, job = job.Id,
        receipt = dispatch, expectedVersion = version, reason = "terminal-receipt" });
    var count = 0;
    var selected = await Send(HttpMethod.Get, route + "?limit=1");
    Check(selected.Code == 200 && store.Observed is WorkspaceProjection.ReconciliationPage { Request: var page } &&
        page != Guid.Empty && JournalMatches(page, ReconciliationPhase.CaseDisclosure) && StockRequest(store.Observed) == page,
        "case list connects scoped selection to actual PostgreSQL handoff attribution");

    var applied = await Send(HttpMethod.Post, "/api/v1/platform/billing/reconciliation", billing);
    var write = (WorkspaceProjection.ReconciliationReceipt)store.Observed!;
    Check(applied == (200, """{"status":"Applied","state":"Completed"}""") && lookups == 1 &&
        store.Intents.Any(row => row.Request == write.Request && row.Actor == admin && row.Outcome == GovernanceOutcome.Unconfirmed) &&
        JournalMatches(write.Request, ReconciliationPhase.Settlement) &&
        JournalMatches(write.Request, ReconciliationPhase.ResultDisclosure) && StockRequest(write) == write.Request,
        "installation intent, exact settlement, scoped read and body handoff share one request without changing the wire");

    var replayed = await Send(HttpMethod.Post, route + $"/{job.Id:D}/receipts/{dispatch:D}?version={version}");
    var replay = (WorkspaceProjection.ReconciliationReceipt)store.Observed!;
    Check(replayed == (200, """{"status":"AlreadyApplied","state":"Completed"}""") && lookups == 1 &&
        replay.Request != write.Request && JournalMatches(replay.Request, ReconciliationPhase.ReceiptAdmission) &&
        JournalMatches(replay.Request, ReconciliationPhase.ResultDisclosure) && StockRequest(replay) == replay.Request &&
        (await store.ReadAsync()).Settlements.Single().Evidence.Id == dispatch,
        "workspace exact replay correlates its own audit without applying another settlement");

    var countBefore = store.Deliveries;
    store.BeforeDelivery = () => transport = false;
    Check(await Send(HttpMethod.Post, "/api/v1/platform/billing/reconciliation", billing) == (404, "") &&
        store.Deliveries == countBefore && store.Observed is WorkspaceProjection.ReconciliationReceipt { Request: var withdrawn } &&
        JournalMatches(withdrawn, ReconciliationPhase.ResultDisclosure) && StockRequest(store.Observed) == withdrawn,
        "handoff withdrawal retains correlation but emits no receipt");
    await app.StopAsync(deadline.Token);
    Console.WriteLine($"Reconciliation correlation checks: {count} passed, 0 failed, 0 skipped.");

    bool JournalMatches(Guid request, ReconciliationPhase phase) => store.Decisions.Any(row =>
        row.Governance is { Request: var id, Actor: var actor, After: var step, Rule: GovernanceRule.FinancialAuthority } &&
        id == request && actor == admin && step == (int)phase);

    async Task<(int Code, string Body)> Send(HttpMethod method, string path, string? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new("Bearer", "fixture");
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request, deadline.Token);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(deadline.Token));
    }

    void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidDataException(label);
        count++;
        Console.WriteLine("PASS " + label);
    }
}
finally
{
    grants.Delete(recursive: true);
}

static Guid StockRequest(WorkspaceProjection projection) =>
    (Guid)typeof(PostgreSqlOrchestrationPersistence).GetMethod("DisclosureRequest", BindingFlags.NonPublic | BindingFlags.Static)!
        .Invoke(null, [projection])!;

sealed class CorrelationStore(DateTimeOffset at) : IAtomicSchedulingStorage, IReconciliationDecisionStore,
    IWorkspaceResponseDelivery, IGovernanceDecisionJournal
{
    private SchedulingSnapshot state = SchedulingSnapshot.Empty;
    internal List<OperationalEvent> Decisions { get; } = [];
    internal List<GovernanceAttribution> Intents { get; } = [];
    internal WorkspaceProjection? Observed { get; private set; }
    internal int Deliveries { get; private set; }
    internal Action? BeforeDelivery { get; set; }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(state);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default)
    {
        var tx = SchedulingTransaction.ReadAtCurrentTime(state, new FixedClock(at));
        var result = transition(tx);
        state = tx.Snapshot;
        return Task.FromResult(result);
    }

    public Task RecordGovernanceDecisionAsync(GovernanceAttribution decision, SecurityDecision classification, CancellationToken token)
    {
        Intents.Add(decision);
        return Task.CompletedTask;
    }

    public Task<ReconciliationDecisionResult> DecideReconciliationAsync(ReconciliationDecision request, ExecutionRecord? receipt,
        Func<bool> current, CancellationToken token) => TransactAsync(tx =>
    {
        var result = request.Evaluate(tx, current(), receipt);
        Decisions.Add(request.Evidence(result, at));
        return result;
    }, token);

    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection,
        ReadOnlyMemory<byte> payload, Func<bool> current, Func<CancellationToken, Task> write, CancellationToken token)
    {
        Observed = projection;
        BeforeDelivery?.Invoke();
        if (!current()) return SchedulingStatus.Denied;
        await write(token);
        Deliveries++;
        return SchedulingStatus.Applied;
    }
}

sealed class FixedClock(DateTimeOffset time) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => time;
}

sealed class CorrelationIssuer(Guid actor, DateTimeOffset issuedAt) : IApiIdentityLinks, IApiIssuerAdapter
{
    public string Issuer => "fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) =>
        issuer == Issuer && subject == "fixture" ? new(actor, ApiIdentityKind.User) : null;
    public VerifiedApiToken? VerifyAccessToken(string bearer) => new(Issuer, bearer, "fixture",
        ["platform:finance:reconcile", "platform:finance:read", "workspace:admin"], issuedAt, issuedAt,
        issuedAt.AddMinutes(4), CryptoEvidence.VerifiedClassical);
}
