using System.Net;
using System.Net.Http.Headers;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;
using Orchestrix.Worker.WorkSources;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
var ct = timeout.Token;
PostgreSqlConnectionSource? runtime = null;
PostgreSqlOrchestrationPersistence? raw = null;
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
else if (args.Length != 0) throw new ArgumentException("Unexpected fixture invocation.");
await using var database = runtime;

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
    var outcome = fixture.Interruption > 0 ? GovernanceOutcome.Denied :
        fixture.LoseHandoff ? GovernanceOutcome.Unconfirmed : GovernanceOutcome.Resolved;
    var intent = storage.Events.Single(entry => entry.Governance?.Outcome == GovernanceOutcome.Allowed).Governance!;
    var decision = storage.Events.Single(entry => entry.Governance?.Outcome == outcome).Governance!;
    Check(handler.Sends == fixture.ExpectedSends && checkpoint?.Version == version && decision.Request == intent.Request, fixture.Name);
}

using (var blocked = new HttpClient(new WorkSourceTransport.UnsupportedHybridInvocation()))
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

sealed class Boundary(PostgreSqlOrchestrationPersistence? native)
    : IAtomicSchedulingStorage, IWorkSourceDecisionStore, IWorkSourceInvocationStorage
{
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;
    private int attempts;
    public List<OperationalEvent> Events { get; } = [];
    public Func<int, Task>? BeforeLaunch { get; set; }
    public bool LoseHandoff { get; set; }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) =>
        throw new InvalidOperationException("Expected matching scoped source authority.");

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> action, CancellationToken token = default)
    {
        if (native != null) return native.TransactAsync(action, token);
        var transaction = SchedulingTransaction.ReadAtCurrentTime(snapshot, TimeProvider.System);
        var result = action(transaction);
        snapshot = transaction.Snapshot;
        return Task.FromResult(result);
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
}
