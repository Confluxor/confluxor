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
    await NativeFinanceDelivery.Run(lineage, int.Parse(port));
    return;
}

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var store = new FinanceWriter();
await using var fixture = await FinanceFixture.Start(store, deadline.Token);
var count = 0;
var member = fixture.Identity.Member;
var manager = fixture.Identity.Manager;
var workspace = fixture.Workspace;
var balance = $"/members/{member:D}/balance";
var credit = $"/members/{member:D}/credit-adjustments";
var selfActivity = "/activity/self" + fixture.Window;
var namedActivity = $"/members/{member:D}/activity" + fixture.Window;
var aggregate = "/activity" + fixture.Window;

var ungranted = await fixture.Get("/balance", "member");
Check(ungranted == (200, """{"version":0,"balance":null}""") &&
    store.Last is { Binding: WorkspaceProjection.Finance.Balance { Named: false }, Recipient: var recipient } &&
    recipient == member, "ungranted self balance remains null and binds the authenticated member");
Check(await fixture.Get(balance, "outsider") == (404, "") &&
    await fixture.Get(balance, "member") == (404, ""),
    "named balance hides values from other workspaces and ordinary members");

var grant = Guid.NewGuid();
var enrolled = await fixture.Post(credit, FinanceFixture.Credit(grant, 0, 0, 25m));
using (var receipt = JsonDocument.Parse(enrolled.Body))
    Check(enrolled.Code == 200 && receipt.RootElement.GetProperty("before").ValueKind == JsonValueKind.Null &&
        receipt.RootElement.GetProperty("after").GetProperty("availableUsd").GetDecimal() == 25m &&
        receipt.RootElement.GetProperty("version").GetInt64() == 1 &&
        store.Last?.Binding is WorkspaceProjection.Finance.CreditReceipt { Entry.Command.Operation: var op, PreviousVersion: 0, Replayed: false } &&
        op == grant, "credit enrollment hands off an exact committed event and original receipt shape");
Check(await fixture.Post(credit, FinanceFixture.Credit(Guid.NewGuid(), 1, 0, 25m)) == (404, ""),
    "an unrecorded repeated enrollment does not disclose a receipt under a new operation");

var named = await fixture.Get(balance);
using (var report = JsonDocument.Parse(named.Body))
    Check(named.Code == 200 && report.RootElement.GetProperty("version").GetInt64() == 1 &&
        report.RootElement.GetProperty("balance").GetProperty("availableUsd").GetDecimal() == 25m &&
        store.Last is { Binding: WorkspaceProjection.Finance.Balance { Named: true }, Recipient: var owner } && owner == manager,
        "named manager gets exact allowance and version in the existing JSON shape");

store.BeforeDelivery = _ => store.TransactAsync(tx => tx.ChangeMemberCredit(workspace, manager, member,
    new(Guid.NewGuid(), MemberCreditChange.TopUp, 5m, "synthetic"))).GetAwaiter().GetResult();
Check(await fixture.Get(balance) == (409, ""), "an intervening credit change suppresses selected old balance");
store.BeforeDelivery = null;
var replay = await fixture.Post(credit, FinanceFixture.Credit(grant, 0, 0, 25m));
using (var report = JsonDocument.Parse(replay.Body))
    Check(replay.Code == 200 && report.RootElement.GetProperty("version").GetInt64() == 2 &&
        report.RootElement.GetProperty("before").GetProperty("availableUsd").GetDecimal() == 30m &&
        report.RootElement.GetProperty("after").GetProperty("availableUsd").GetDecimal() == 30m &&
        report.RootElement.GetProperty("replayed").GetBoolean() &&
        store.Last?.Binding is WorkspaceProjection.Finance.CreditReceipt { Entry.Command.Operation: var replayed, PreviousVersion: 0, Replayed: true } &&
        replayed == grant, "exact replay keeps the current historical receipt version without accepting a new operation");

var fromSelf = await fixture.Get(selfActivity, "member");
using (var report = JsonDocument.Parse(fromSelf.Body))
    Check(fromSelf.Code == 200 && report.RootElement.GetProperty("currency").GetString() == "USD" &&
        report.RootElement.GetProperty("draftsPublished").ValueKind == JsonValueKind.Null &&
        report.RootElement.GetProperty("modes")[0].GetProperty("unknownAttemptCount").GetInt32() == 1 &&
        store.Last?.Binding is WorkspaceProjection.Finance.Activity { NamedOrAggregate: false, Executions: [{ Version: null }] },
        "self activity retains unknown attempt and draft publication values");
Check(await fixture.Get(namedActivity, "member") == (404, "") &&
    await fixture.Get(aggregate, "outsider") == (404, "") &&
    (await fixture.Get(aggregate)).Code == 200 &&
    store.Last?.Binding is WorkspaceProjection.Finance.Activity { NamedOrAggregate: true, Principal: null },
    "named and aggregate activity preserve management boundaries and explicit scope");

var dispatch = fixture.Job.DispatchId!.Value;
var observedExecution = new ExecutionRecord(dispatch, fixture.Job.Work.TaskId, fixture.Job.Work.ProjectId,
    fixture.Job.Work.ProviderId, ExecutionMode.PureInference, store.Now);
store.BeforeDelivery = _ => store.Executions[dispatch] = observedExecution;
Check(await fixture.Get(namedActivity) == (409, ""), "new execution row invalidates a formerly missing activity observation");
store.BeforeDelivery = _ => store.Executions[dispatch] = observedExecution.Start(1, Guid.NewGuid(), store.Now);
Check(await fixture.Get(namedActivity) == (409, ""), "new execution version invalidates selected activity without changing scheduler version");
store.BeforeDelivery = null;
var started = store.Executions[dispatch];
store.Executions[dispatch] = started.Finish(2, store.Now, ExecutionCompletion.Interrupted(new() { Attempts = 1 }));
var fromAdmin = await fixture.Get(namedActivity);
using (var report = JsonDocument.Parse(fromAdmin.Body))
    Check(fromAdmin.Code == 200 &&
        report.RootElement.GetProperty("modes")[0].GetProperty("confirmedAttempts").GetInt32() == 1 &&
        report.RootElement.GetProperty("unratedAttempts").GetInt32() == 1 &&
        store.Last?.Binding is WorkspaceProjection.Finance.Activity { NamedOrAggregate: true, Executions: [{ Version: 3 }] },
        "named activity uses exact execution version and retains unknown charge attribution");

var initialSent = store.CompletedHandoffs;
var captured = await fixture.WithdrawAtStart("/balance", "member", deadline.Token);
var headerEnd = captured.IndexOf("\r\n\r\n", StringComparison.Ordinal);
Check(!fixture.TransportCurrent && (headerEnd < 0 || captured.Length == headerEnd + 4) && store.CompletedHandoffs == initialSent,
    "running transport withdrawal at real Kestrel start releases zero balance bytes");
fixture.TransportCurrent = true;

var adjusted = Guid.NewGuid();
store.BeforeDelivery = selected =>
{
    if (selected is WorkspaceProjection.Finance.CreditReceipt)
        store.TransactAsync(tx => tx.ChangeMembership(workspace, manager, member, 2, MembershipChange.Disable)).GetAwaiter().GetResult();
};
Check(await fixture.Post(credit, FinanceFixture.Credit(adjusted, 2, 1, 5m)) == (404, "") &&
    (await store.ReadAsync()).MemberCreditEvents.Any(entry => entry.Command.Operation == adjusted),
    "postcommit target withdrawal hides credit receipt while preserving the already committed adjustment");
store.BeforeDelivery = null;
Check(await fixture.Post(credit, FinanceFixture.Credit(adjusted, 2, 1, 5m)) == (404, "") &&
    await fixture.Get(selfActivity, "member") == (404, "") &&
    (await fixture.Get(namedActivity)).Code == 200,
    "disabled targets cannot replay adjustments or read self data and authorized historical management use remains available");

Console.WriteLine($"Workspace financial delivery checks: {count} passed, 0 failed, 0 skipped.");

void Check(bool condition, string name)
{
    if (!condition) throw new InvalidDataException(name);
    ++count;
    Console.WriteLine("PASS " + name);
}

sealed class FinanceFixture(WebApplication app, HttpClient client, FinanceIdentity identity, Guid workspace,
    ScheduledJob job, DateTimeOffset now) : IAsyncDisposable
{
    internal const string Audience = "synthetic-workspace-finance";
    internal FinanceIdentity Identity { get; } = identity;
    internal Guid Workspace { get; } = workspace;
    internal ScheduledJob Job { get; } = job;
    internal bool TransportCurrent { get; set; } = true;
    internal DateTimeOffset From { get; } = now.AddDays(-1);
    internal DateTimeOffset To { get; } = now.AddDays(1);
    internal string Window => $"?fromUtc={Uri.EscapeDataString(From.ToString("O"))}&toUtc={Uri.EscapeDataString(To.ToString("O"))}";

    internal static async Task<FinanceFixture> Start(IAtomicSchedulingStorage storage, CancellationToken token,
        IOrchestrationPersistence? relationalTaskRegistration = null)
    {
        var workspace = Guid.NewGuid();
        var issuer = new FinanceIdentity();
        var now = DateTimeOffset.UtcNow;
        var source = new WorkSourceKey(workspace, Guid.NewGuid(), "finance-test");
        var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
        var authorities = await storage.TransactAsync(tx =>
        {
            tx.BootstrapWorkspace(workspace, issuer.Manager);
            tx.BootstrapWorkspace(Guid.NewGuid(), issuer.Outsider);
            tx.ChangeMembership(workspace, issuer.Manager, issuer.Member, 0, MembershipChange.Invite);
            tx.ChangeMembership(workspace, issuer.Member, issuer.Member, 1, MembershipChange.Accept);
            tx.ConfigureWorkSources([new(source, "fixture", TimeSpan.FromHours(1), [issuer.Member])]);
            tx.ApplyWorkSourcePage(source, issuer.Manager, 0, new([new("fixture", "FIN-1", "https://fixture.invalid/fin",
                now, now, "v1", "Synthetic review", null, "open", ["owner"])]), now, null);
            tx.SetSourceMapping(source, issuer.Manager, "owner", issuer.Member, tx.ReadWorkSource(source, issuer.Manager)!.Version);
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, concurrency, 10));
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, "fixture", concurrency, 10));
            var task = tx.ReadBacklog(workspace, issuer.Member, Guid.Empty, 10)!.Value.Single();
            return tx.ResolveBacklogAuthority(workspace, task.Id, issuer.Member)!;
        }, token);
        if (relationalTaskRegistration is not null)
        {
            var project = authorities.Scope.Workspace;
            if (await relationalTaskRegistration.RegisterProjectAsync(new(project, now), token) != PersistenceWriteResult.Applied ||
                await relationalTaskRegistration.RegisterTaskAsync(new(authorities.Scope.Task, project, now), token) !=
                    PersistenceWriteResult.Applied)
                throw new InvalidOperationException("Synthetic finance task metadata registration did not commit.");
        }
        var inputs = new ScheduledStepInputs(new(1, "v1", "analyze", WorkflowMode.Analyze,
            Enum.GetValues<WorkflowBoundary>().ToImmutableArray(), [new("ready", "Ready?", TimeSpan.FromHours(1),
                [new(ContextOrigin.Repository, "fixture")], ["yes"])]), authorities, "fixture",
            [new(authorities.Scope, "ready", "yes", new(ContextOrigin.Repository, "fixture", now, "v1"))]);
        var scheduling = new DurableScheduling(storage);
        var run = Guid.NewGuid();
        var admission = await scheduling.EnqueueWorkspaceAsync(new(run, "fixture", authorities.Scope.Task,
            authorities.Scope.Workspace, "fixture", authorities.Scope.Revision, ExecutionFunding.Local, [new(concurrency, 1)], now), inputs, token);
        var lease = await scheduling.AcquireAsync(run, "fixture", Guid.NewGuid(), TimeSpan.FromMinutes(2), token);
        var dispatch = lease.Job is { } leased ? await scheduling.DispatchGovernedAsync(leased, Guid.NewGuid(), inputs, token) : null;
        if (admission.Status != SchedulingStatus.Applied || dispatch?.Job is not { DispatchId: not null } job)
            throw new InvalidOperationException("Synthetic activity dispatch could not be seeded.");

        var identity = new ManagementIdentity(new(issuer, new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical,
            CryptoRequirement.Classical), TimeProvider.System), [issuer], Audience);
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.Services.AddRouting();
        builder.WebHost.UseKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = 0;
            options.Listen(IPAddress.Loopback, 0);
        });
        var app = builder.Build();
        var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(12) };
        var fixture = new FinanceFixture(app, http, issuer, workspace, job, now);
        app.Use(async (context, next) =>
        {
            if (context.Request.Headers.ContainsKey("Fixture-Withdraw-At-Start"))
                context.Response.OnStarting(() => { fixture.TransportCurrent = false; return Task.CompletedTask; });
            await next(context);
        });
        CryptoEvidence Transport(HttpContext _) => fixture.TransportCurrent ? CryptoEvidence.VerifiedClassical : CryptoEvidence.Unverified;
        WorkspaceApi.Map(app, storage, identity, Transport);
        WorkspaceClientApi.Map(app, storage, identity, Transport);
        await app.StartAsync(token);
        http.BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        return fixture;
    }

    internal Task<(int Code, string Body)> Get(string path, string bearer = "manager") => Send(HttpMethod.Get, path, null, bearer);
    internal Task<(int Code, string Body)> Post(string path, string body) => Send(HttpMethod.Post, path, body, "manager");
    internal static string Credit(Guid operation, long version, int change, decimal usd) =>
        JsonSerializer.Serialize(new { operation, version, change, usd, reason = "synthetic" });

    private async Task<(int Code, string Body)> Send(HttpMethod method, string path, string? body, string bearer)
    {
        using var request = new HttpRequestMessage(method, $"/api/v1/workspaces/{Workspace:D}" + path);
        request.Headers.Authorization = new("Bearer", bearer);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var result = await client.SendAsync(request);
        return ((int)result.StatusCode, await result.Content.ReadAsStringAsync());
    }

    internal async Task<string> WithdrawAtStart(string path, string bearer, CancellationToken token)
    {
        var origin = client.BaseAddress!;
        using var socket = new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback, origin.Port, token);
        await using var stream = socket.GetStream();
        var request = $"GET /api/v1/workspaces/{Workspace:D}{path} HTTP/1.1\r\nHost: {origin.Authority}\r\n" +
            $"Authorization: Bearer {bearer}\r\nFixture-Withdraw-At-Start: true\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.UTF8.GetBytes(request), token);
        using var wire = new MemoryStream();
        try { await stream.CopyToAsync(wire, token); }
        catch (IOException error) when (error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset }) { }
        return Encoding.UTF8.GetString(wire.ToArray());
    }

    public async ValueTask DisposeAsync()
    {
        client.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
    }
}

sealed class FinanceIdentity : IApiIdentityLinks, IApiIssuerAdapter
{
    private readonly DateTimeOffset issuedAt = DateTimeOffset.UtcNow;
    internal Guid Manager { get; } = Guid.NewGuid();
    internal Guid Member { get; } = Guid.NewGuid();
    internal Guid Outsider { get; } = Guid.NewGuid();
    public string Issuer => "fixture";
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == Issuer
        ? subject switch
        {
            "manager" => new(Manager, ApiIdentityKind.User),
            "member" => new(Member, ApiIdentityKind.User),
            "outsider" => new(Outsider, ApiIdentityKind.User),
            _ => null
        }
        : null;
    public VerifiedApiToken? VerifyAccessToken(string bearer) => new(Issuer, bearer, FinanceFixture.Audience,
        ["workspace:admin", "workspace:read"], issuedAt, issuedAt, issuedAt.AddMinutes(4), CryptoEvidence.VerifiedClassical);
}

sealed class FinanceWriter : IAtomicSchedulingStorage, IWorkspaceMutationCommit, IWorkspaceResourceObservations,
    IWorkspaceResponseDelivery, IOrchestrationPersistence
{
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;
    private long revision;
    internal DateTimeOffset Now { get; } = DateTimeOffset.UtcNow;
    internal Action<WorkspaceProjection.Finance>? BeforeDelivery { get; set; }
    internal Dictionary<Guid, ExecutionRecord> Executions { get; } = [];
    internal (WorkspaceProjection.Finance Binding, Guid Recipient)? Last { get; private set; }
    internal int CompletedHandoffs { get; private set; }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(snapshot);
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken cancellationToken = default) =>
        TransactWorkspaceMutationAsync(transition, () => true, default!, cancellationToken);
    public Task<T> TransactWorkspaceMutationAsync<T>(Func<SchedulingTransaction, T> transition,
        Func<bool> hasCurrentRequestAuthority, T denied, CancellationToken token)
    {
        var tx = SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System);
        if (!hasCurrentRequestAuthority()) return Task.FromResult(denied);
        var result = transition(tx);
        if (!hasCurrentRequestAuthority()) return Task.FromResult(denied);
        snapshot = tx.Snapshot;
        ++revision;
        return Task.FromResult(result);
    }

    public Task<WorkspaceResourceObservation<T>> ObserveWorkspaceResourceAsync<T>(
        Func<SchedulingTransaction, WorkspaceResourceValue<T>?> select, CancellationToken token) => Task.FromResult(
            new WorkspaceResourceObservation<T>(revision, select(SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System))));

    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> current, Func<CancellationToken, Task> beginWrite, CancellationToken token)
    {
        if (projection is not WorkspaceProjection.Finance binding) throw new InvalidDataException("Unexpected projection.");
        BeforeDelivery?.Invoke(binding);
        if (!current()) return SchedulingStatus.Denied;
        var tx = SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System);
        if (tx.FindMembership(binding.Workspace, actor) is not { Status: MembershipStatus.Active } member)
            return SchedulingStatus.Denied;
        if (binding is WorkspaceProjection.Finance.CreditReceipt credit &&
            (!tx.IsActiveMember(binding.Workspace, credit.Entry.Member) || member.Role != WorkspaceRole.Administrator ||
             actor != credit.Entry.Actor || !snapshot.MemberCreditEvents.Contains(credit.Entry)))
            return SchedulingStatus.Denied;
        if (binding.SchedulerVersion != revision || binding is WorkspaceProjection.Finance.Activity activity &&
            activity.Executions.Any(row => row.Version != Executions.GetValueOrDefault(row.Dispatch)?.Version))
            return SchedulingStatus.Conflict;
        await beginWrite(token);
        Last = (binding, actor);
        CompletedHandoffs++;
        return SchedulingStatus.Applied;
    }

    public Task<ExecutionRecord?> GetExecutionAsync(Guid id, CancellationToken token) => Task.FromResult(Executions.GetValueOrDefault(id));
    public Task<PersistenceWriteResult> RegisterProjectAsync(ProjectMetadata value, CancellationToken token) => throw new NotSupportedException();
    public Task<PersistenceWriteResult> RegisterTaskAsync(TaskMetadata value, CancellationToken token) => throw new NotSupportedException();
    public Task<PersistenceWriteResult> CreateExecutionAsync(ExecutionRecord value, CancellationToken token) => throw new NotSupportedException();
    public Task<PersistenceWriteResult> StartExecutionAsync(Guid id, long version, Guid attempt, DateTimeOffset at,
        ImmutableArray<ExecutionStageEvidence> stages, CancellationToken token) => throw new NotSupportedException();
    public Task<PersistenceWriteResult> FinishExecutionAsync(Guid id, long version, DateTimeOffset at, ExecutionCompletion completion,
        ImmutableArray<ExecutionStageEvidence> stages, CancellationToken token) => throw new NotSupportedException();
    public Task<PersistenceWriteResult> AppendQuotaObservationAsync(ProviderQuotaObservation value, CancellationToken token) => throw new NotSupportedException();
    public Task<HistoryPage<ExecutionRecord, HistoryCursor>> ReadExecutionHistoryAsync(string task, string? project,
        HistoryQuery query, CancellationToken token) => throw new NotSupportedException();
    public Task<HistoryPage<PersistedStageEvidence, StageHistoryQuery>> ReadStageHistoryAsync(Guid id,
        StageHistoryQuery query, CancellationToken token) => throw new NotSupportedException();
    public Task<HistoryPage<ProviderQuotaObservation, HistoryCursor>> ReadQuotaHistoryAsync(string provider,
        HistoryQuery query, CancellationToken token) => throw new NotSupportedException();
}
