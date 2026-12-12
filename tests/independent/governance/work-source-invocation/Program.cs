using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Confluxor.Worker.WorkSources;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(args is ["v08-stress", ..] ? 180 : 60));
var ct = timeout.Token;
PostgreSqlConnectionSource? runtime = null;
PostgreSqlOrchestrationPersistence? raw = null;
if (args is ["native", var name, var portText, .. var remainder] && int.TryParse(portText, out var port) &&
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
    args = remainder;
}
await using var database = runtime;
if (args is ["hybrid-tls", var hybridPort, var hybridRoot, var hybridCase] &&
    int.TryParse(hybridPort, out var tlsPort) && tlsPort is >= 1024 and <= 65535)
{
    if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("POSIX rotation lease fixture required.");
    await using var observer = runtime is null ? null : await runtime.OpenConnectionAsync(ct);
    await HybridSourceWire.RunAsync(tlsPort, hybridRoot, hybridCase, raw, observer, ct);
    return;
}
if (args is ["legacy-hybrid-curl"])
{
    using var client = WorkSourceConfiguration.CreateClient();
    if (client is not WorkSourceTransport.UnsupportedHybridClient)
        throw new InvalidOperationException("A gateway-only artifact unexpectedly provided a typed source transport.");
    Console.WriteLine("PASS gateway-only bridge keeps the strict source refusal");
    return;
}
if (args is ["v08-stress", var selectionPath, var selectionPin, var credentialPath, var issuePath, var roundsText, .. var options] &&
    int.TryParse(roundsText, out var rounds) && rounds is > 0 and <= 200 &&
    options is [] or ["expect-unavailable"])
{
    if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Pinned loopback TLS fixture requires POSIX.");
    using var fixture = new WorkSourceLoopbackFixture(selectionPath, selectionPin);
    using var client = WorkSourceConfiguration.CreateFixtureClient(fixture);
    var workspace = Guid.NewGuid();
    var admin = Guid.NewGuid();
    var reader = Guid.NewGuid();
    var key = new WorkSourceKey(workspace, Guid.NewGuid(), "9281");
    var registration = new WorkSourceRegistration(key, "v08-loopback-binding", TimeSpan.FromMinutes(5), [reader]);
    var storage = new Boundary(null);
    await storage.TransactAsync(tx => {
        tx.BootstrapWorkspace(workspace, admin);
        tx.ChangeMembership(workspace, admin, reader, 0, MembershipChange.Invite);
        tx.ChangeMembership(workspace, reader, reader, 1, MembershipChange.Accept);
        return true;
    }, ct);
    var source = new GitHubIssueSource(client, new AuthenticationHeaderValue("Bearer", File.ReadAllText(credentialPath).Trim()),
        TimeProvider.System, "team", "source", "9281");
    var backlog = new WorkSourceBacklog(storage, [new(registration, source)], TimeProvider.System)
        { RequireInvocationAuthority = true };
    await backlog.InitializeAsync(ct);
    await storage.TransactAsync(tx => tx.SetSourceMapping(key, admin, "42", reader, 0), ct);
    using var document = JsonDocument.Parse(File.ReadAllBytes(issuePath));
    var label = new GitHubLabelIssue("team/source", 9281, 7, 3107, "fixture-owner", 42, 5302,
        "confluxor-run", document.RootElement);
    for (var index = 0; index < rounds; index++)
    {
        var result = await backlog.SyncAsync(key, admin, ct);
        if (options.Length != 0)
        {
            if (index != 0 || result is not { More: false, Unavailable: true })
                throw new InvalidOperationException("A truncated source response was accepted or skipped.");
            Console.WriteLine("V08 truncated TLS source response withheld");
            return;
        }
        if (result is not { Status: SchedulingStatus.Applied, More: false, Unavailable: false })
            throw new InvalidOperationException($"Source page unavailable at round {index}.");
        if (await backlog.ObserveGitHubLabelAsync(key, admin, label, () => true, ct) is not null)
            throw new InvalidOperationException($"Read-only permission produced trigger authority at round {index}.");
    }
    Console.WriteLine($"V08 complete TLS source/observe rounds: {rounds} passed");
    return;
}
if (args.Length != 0 && args is not (["loopback-tls", _, _, _] or ["coordinated-epoch"]))
    throw new ArgumentException("Unexpected fixture invocation.");

var checks = 0;
var clock = TimeProvider.System;
var cases = new (string Name, bool Jira, int Interruption, bool LoseHandoff, int ExpectedSends)[]
{
    ("GitHub authorizes three transport starts and imports once", false, 0, false, 3),
    ("Jira authorizes one transport start and imports once", true, 0, false, 1),
    ("Source withdrawal before the first request withholds the page", false, 1, false, 0),
    ("Source withdrawal after GitHub metadata withholds both remaining requests", false, 2, false, 1),
    ("A changed checkpoint withholds GitHub repository confirmation", false, 3, false, 2),
    ("Uncertain post-start handoff cancels the operation without retry", false, 0, true, 1)
};
foreach (var fixture in cases)
{
    var workspace = Guid.NewGuid();
    var admin = Guid.NewGuid();
    var key = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture-source");
    var registration = new WorkSourceRegistration(key, "fixture-binding", TimeSpan.FromMinutes(5), [admin]);
    var storage = new Boundary(raw);
    await storage.TransactAsync(tx => { tx.BootstrapWorkspace(workspace, admin); return true; }, ct);
    using var handler = new SyntheticHttp(storage, fixture.LoseHandoff);
    using var client = new HttpClient(handler);
    var auth = new AuthenticationHeaderValue("Bearer", "synthetic-fixture");
    IWorkIssueSource source = fixture.Jira
        ? new JiraIssueSource(client, auth, clock, Guid.NewGuid(), "synthetic", "17")
        : new GitHubIssueSource(client, auth, clock, "synthetic", "fixture", "43");
    var backlog = new WorkSourceBacklog(storage, [new(registration, source)], clock) { RequireInvocationAuthority = true };
    await backlog.InitializeAsync(ct);
    storage.BeforeLaunch = async attempt =>
    {
        if (attempt != fixture.Interruption) return;
        await storage.TransactAsync(tx =>
        {
            if (attempt <= 2) tx.ConfigureWorkSources([]);
            else if (tx.ApplyWorkSourcePage(key, admin, 0, new([]), tx.TransactionTime, null) != SchedulingStatus.Applied)
                throw new InvalidOperationException("Fixture could not advance the checkpoint.");
            return true;
        }, ct);
    };
    storage.LoseHandoff = fixture.LoseHandoff;
    if (fixture.LoseHandoff)
    {
        try
        {
            _ = await backlog.SyncAsync(key, admin, ct);
            throw new InvalidOperationException("Expected an uncertain handoff.");
        }
        catch (WorkSourceInvocationUnconfirmed error) when (error.InnerException is IOException) {}
        await handler.Cancelled.Task.WaitAsync(ct);
    }
    else
    {
        var result = await backlog.SyncAsync(key, admin, ct);
        var expected = fixture.Interruption == 0 ? SchedulingStatus.Applied : SchedulingStatus.Denied;
        if (result.Status != expected) throw new InvalidOperationException($"Unexpected source status: {result.Status}.");
    }
    var checkpoint = await storage.ReadWorkSourceCheckpointAsync(key, admin, registration.Binding, ct);
    var version = fixture.Interruption switch { 0 => fixture.LoseHandoff ? 0L : 1L, 3 => 1L, _ => (long?)null };
    var outcome = fixture.Interruption == 1 ? GovernanceOutcome.Denied :
        fixture.Interruption > 1 || fixture.LoseHandoff ? GovernanceOutcome.Unconfirmed : GovernanceOutcome.Resolved;
    var intent = storage.Events.Single(entry => entry.Governance?.Outcome == GovernanceOutcome.Allowed).Governance!;
    var decision = storage.Events.Single(entry => entry.Governance?.Outcome == outcome).Governance!;
    Check(handler.Sends == fixture.ExpectedSends && checkpoint?.Version == version && decision.Request == intent.Request, fixture.Name);
}

foreach (var mode in new[] { "compatible", "withdrawn", "partial", "writer-race" })
{
    var workspace = Guid.NewGuid();
    var admin = Guid.NewGuid();
    var key = new WorkSourceKey(workspace, Guid.NewGuid(), "physical-fixture");
    var registration = new WorkSourceRegistration(key, "physical-binding", TimeSpan.FromMinutes(5), [admin]);
    var storage = new Boundary(raw);
    await storage.TransactAsync(tx => { tx.BootstrapWorkspace(workspace, admin); return true; }, ct);
    using var handler = new PhysicalHttp(storage, mode == "partial");
    using var client = new WorkSourceTransport.CompatibleClient(handler);
    var auth = new AuthenticationHeaderValue("Bearer", "synthetic-fixture");
    var source = new GitHubIssueSource(client, auth, clock, "synthetic", "fixture", "43");
    var backlog = new WorkSourceBacklog(storage, [new(registration, source)], clock) { RequireInvocationAuthority = true };
    await backlog.InitializeAsync(ct);

    var sync = backlog.SyncAsync(key, admin, ct);
    await handler.Ready.Task.WaitAsync(ct);
    if (mode == "withdrawn")
        await storage.TransactAsync(tx => { tx.ConfigureWorkSources([]); return true; }, ct);
    Task<bool>? writer = null;
    if (mode == "writer-race")
    {
        handler.PauseFirstWrite = true;
        handler.Proceed.SetResult();
        await handler.InsideWrite.Task.WaitAsync(ct);
        var writerScheduled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        writer = Task.Run(() => storage.TransactAsync(tx =>
        {
            tx.ConfigureWorkSources([]);
            return true;
        }, ct, writerScheduled), ct);
        await writerScheduled.Task.WaitAsync(ct);
        if (writer.IsCompleted) throw new InvalidOperationException("A source writer crossed the active physical write fence.");
        handler.ReleaseWrite.SetResult();
        await writer;
        handler.Receive.SetResult();
    }
    else handler.Proceed.SetResult();

    var label = mode switch
    {
        "compatible" => "Compatible adapter authorizes each physical record before an exact socket start",
        "withdrawn" => "Withdrawal during deferred TLS preparation withholds the physical write",
        "partial" => "Partial physical write closes once and retains uncertainty without retry",
        _ => "Source withdrawal waits for an admitted physical write and withholds the next request"
    };
    var outcome = mode switch
    {
        "compatible" => GovernanceOutcome.Resolved,
        "withdrawn" => GovernanceOutcome.Denied,
        _ => GovernanceOutcome.Unconfirmed
    };
    if (mode == "partial")
    {
        try { await sync; throw new InvalidOperationException("Expected physical write uncertainty."); }
        catch (WorkSourceInvocationUnconfirmed) { }
        outcome = GovernanceOutcome.Unconfirmed;
    }
    else
    {
        var result = await sync;
        if (result.Status != (mode == "compatible" ? SchedulingStatus.Applied : SchedulingStatus.Denied))
            throw new InvalidOperationException("Unexpected physical sync result.");
    }
    var sends = mode switch { "compatible" => 3, "withdrawn" => 0, _ => 1 };
    var closes = mode == "compatible" ? 0 : 1;
    Check(handler.Writes == sends && handler.Closes == closes &&
        storage.Events.Count == 2 && storage.Events[^1].Governance?.Outcome == outcome, label);
}

using (var blocked = new WorkSourceTransport.UnsupportedHybridClient())
{
    try
    {
        await blocked.GetAsync("https://api.github.com/", ct);
        throw new InvalidOperationException("Unsupported bridge attempted an HTTP request.");
    }
    catch (WorkSourceInvocationDenied)
    {
        Check(true, "Hybrid source handoff uses a denial handler with no native send path");
    }
    var admin = Guid.NewGuid();
    var key = new WorkSourceKey(Guid.NewGuid(), Guid.NewGuid(), "strict-fixture");
    var storage = new Boundary(raw);
    await storage.TransactAsync(tx => tx.BootstrapWorkspace(key.Workspace, admin), ct);
    var registration = new WorkSourceRegistration(key, "strict-binding", TimeSpan.FromMinutes(5), [admin]);
    var jira = new JiraIssueSource(blocked, new AuthenticationHeaderValue("Bearer", "synthetic"), clock,
        Guid.NewGuid(), "synthetic", "17");
    var backlog = new WorkSourceBacklog(storage, [new(registration, jira)], clock) { RequireInvocationAuthority = true };
    await backlog.InitializeAsync(ct);
    var refused = await backlog.SyncAsync(key, admin, ct);
    Check(refused.Status == SchedulingStatus.Denied &&
        storage.Events.Select(row => row.Governance?.Outcome).SequenceEqual([GovernanceOutcome.Allowed, GovernanceOutcome.Denied]),
        "Unavailable strict source records definitive local refusal before any physical handoff");
}
if (args is ["loopback-tls", var loopbackPort, var certificate, var expectedTlsResult])
{
    if (!int.TryParse(loopbackPort, out var peerPort) || peerPort is < 1024 or > 65535 ||
        expectedTlsResult is not ("allowed" or "withdrawn"))
        throw new ArgumentException("Invalid synthetic TLS invocation.");
    await PhysicalTlsCheck.RunAsync(peerPort, certificate, expectedTlsResult == "withdrawn", ct);
    Check(true, "Stock HTTP/1.1 TLS client reported the expected result");
}
if (args is ["coordinated-epoch"])
{
    if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("POSIX rotation lease fixture required.");
    await WorkSourceEpochCheck.RunAsync(ct);
    Check(true, "TLS-only coordinated epoch guards every socket write, while busy and unsupported epochs send nothing");
}
Console.WriteLine($"Work source invocation checks: {checks} passed, 0 failed, 0 skipped.");
void Check(bool result, string name)
{
    if (!result) throw new InvalidOperationException(name);
    checks++;
    Console.WriteLine("PASS " + name);
}

sealed class SyntheticHttp(Boundary storage, bool wait) : HttpMessageHandler
{
    public int Sends { get; private set; }
    public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (storage.Events.Count != 1 || storage.Events[0].Governance?.Outcome != GovernanceOutcome.Allowed ||
            !request.Options.TryGetValue(WorkSourceTransport.Connection, out _) ||
            request.Method != HttpMethod.Get || request.Version != HttpVersion.Version11 || request.Headers.ConnectionClose != true)
            throw new InvalidOperationException("Transport started without prior durable intent or one-shot request settings.");
        Sends++;
        if (wait)
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { Cancelled.TrySetResult(); throw; }
        }
        var uri = request.RequestUri!;
        var json = uri.IdnHost switch
        {
            "api.github.com" => uri.AbsolutePath.EndsWith("/issues", StringComparison.Ordinal) ? "[]" : """{"id":43}""",
            "api.atlassian.com" => """{"issues":[],"isLast":true}""",
            _ => throw new InvalidOperationException("Unexpected synthetic origin.")
        };
        return new(HttpStatusCode.OK) { Content = new StringContent(json) };
    }
}

sealed class PhysicalHttp(Boundary storage, bool partial) : HttpMessageHandler
{
    public int Writes { get; private set; }
    public int Closes { get; private set; }
    public bool PauseFirstWrite { get; set; }
    public Action? ObserveWrite { get; init; }
    public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Proceed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource InsideWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ReleaseWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Receive { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (!request.Options.TryGetValue(WorkSourceTransport.Connection, out var transport))
            throw new InvalidOperationException("Missing exact request transport.");
        transport.Arm();
        Ready.TrySetResult();
        await Proceed.Task.WaitAsync(token);
        try
        {
            await transport.WriteRecordAsync(new byte[] { 1, 2, 3 }, record =>
            {
                if (storage.Events.Single().Governance?.Outcome != GovernanceOutcome.Allowed)
                    throw new InvalidOperationException("Missing accepted authority before the physical write.");
                ObserveWrite?.Invoke();
                Writes++;
                if (PauseFirstWrite && Writes == 1)
                {
                    InsideWrite.SetResult();
                    ReleaseWrite.Task.WaitAsync(TimeSpan.FromSeconds(1), token).GetAwaiter().GetResult();
                }
                return partial ? 1 : record.Length;
            }, () => Closes++, token);
        }
        catch (Exception failure)
        {
            // SslStream/HttpClient can surface an I/O wrapper around the original guard failure.
            throw new HttpRequestException("Synthetic TLS wrapper", failure);
        }
        if (PauseFirstWrite && Writes == 1) await Receive.Task.WaitAsync(token);
        var json = request.RequestUri!.AbsolutePath.EndsWith("/issues", StringComparison.Ordinal) ? "[]" : """{"id":43}""";
        return new(HttpStatusCode.OK) { Content = new StringContent(json) };
    }
}

sealed class Boundary(PostgreSqlOrchestrationPersistence? native)
    : IAtomicSchedulingStorage, IWorkSourceDecisionStore, IWorkSourceInvocationStorage
{
    private readonly SemaphoreSlim writer = new(1);
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;
    private int attempts;
    public List<OperationalEvent> Events { get; } = [];
    public Func<int, Task>? BeforeLaunch { get; set; }
    public bool LoseHandoff { get; set; }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) =>
        throw new InvalidOperationException("Expected matching scoped source authority.");

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> action, CancellationToken token = default) =>
        TransactAsync(action, token, null);

    public async Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> action, CancellationToken token, TaskCompletionSource? waiting)
    {
        if (native != null)
        {
            var operation = native.TransactAsync(action, token);
            waiting?.SetResult();
            return await operation;
        }
        var acquired = writer.WaitAsync(token);
        waiting?.SetResult();
        await acquired;
        try
        {
            var transaction = SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System);
            var result = action(transaction);
            snapshot = transaction.Snapshot;
            return result;
        }
        finally { writer.Release(); }
    }

    public Task<WorkSourceCheckpoint?> ReadWorkSourceCheckpointAsync(WorkSourceKey key, Guid actor, string binding, CancellationToken token) =>
        native != null ? native.ReadWorkSourceCheckpointAsync(key, actor, binding, token) :
            TransactAsync(tx => tx.ReadWorkSource(key, actor), token);

    public async Task AppendGovernanceAsync(OperationalEvent evidence, CancellationToken token)
    {
        if (native != null) await native.AppendGovernanceAsync(evidence, token);
        Events.Add(evidence);
    }

    public async Task<SchedulingStatus> DecideWorkSourceAsync(WorkSourceDecision decision, WorkSourcePage? page,
        Func<bool> current, CancellationToken token)
    {
        var status = native != null ? await native.DecideWorkSourceAsync(decision, page, current, token) :
            await TransactAsync(tx => page == null ? decision.Admit(tx, current()) : decision.Import(tx, current(), page), token);
        Events.Add(decision.Evidence(status != SchedulingStatus.Applied ? GovernanceOutcome.Denied :
            page == null ? GovernanceOutcome.Allowed : GovernanceOutcome.Resolved, status, DateTimeOffset.UtcNow));
        return status;
    }

    public async Task<Task<T>?> BeginWorkSourceInvocationAsync<T>(WorkSourceDecision decision,
        WorkSourceCheckpoint expected, Func<bool> current, Func<CancellationToken, Task<T>> launch, CancellationToken token)
    {
        if (BeforeLaunch != null) await BeforeLaunch(++attempts);
        Task<T>? started;
        if (native != null)
            started = await native.BeginWorkSourceInvocationAsync(decision, expected, current, launch, token);
        else
            started = await TransactAsync(tx =>
                decision.Admit(tx, current()) == SchedulingStatus.Applied && tx.ReadWorkSource(decision.Key, decision.Actor) == expected &&
                Events.Any(entry => entry.Governance is { Outcome: GovernanceOutcome.Allowed } evidence && evidence.Request == decision.Request)
                    ? launch(token) : null, token);
        if (LoseHandoff && started != null) throw new IOException("Synthetic handoff failure after launching the request.");
        return started;
    }
    public Task<bool> WriteWorkSourceInvocationAsync(WorkSourceDecision decision, WorkSourceCheckpoint expected,
        Func<bool> current, Action<CancellationToken> write, CancellationToken token) =>
        native != null ? native.WriteWorkSourceInvocationAsync(decision, expected, current, write, token) :
            TransactAsync(tx =>
            {
                if (decision.Admit(tx, current()) != SchedulingStatus.Applied ||
                    tx.ReadWorkSource(decision.Key, decision.Actor) != expected ||
                    Events.All(entry => entry.Governance is not { Outcome: GovernanceOutcome.Allowed } evidence ||
                        evidence.Request != decision.Request)) return false;
                write(token);
                return true;
            }, token);

}
