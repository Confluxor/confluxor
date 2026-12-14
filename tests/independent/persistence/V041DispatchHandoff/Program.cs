using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Npgsql;

if (args is not [var portText, var ca] || !int.TryParse(portText, out var port) || !File.Exists(ca))
    throw new ArgumentException("Expected disposable PostgreSQL port and exact fixture CA.");
var password = Console.ReadLine() ?? throw new InvalidOperationException("Expected fixture password on standard input.");
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var token = deadline.Token;
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
var identity = PostgreSqlDeploymentIdentity.Orchestrix;
const string dispatchName = "confluxor-v041-handoff-dispatch-fixture";
const string mutationName = "confluxor-v041-handoff-mutation-fixture";
var output = new ResourceKey(ResourceKind.OutputTokens);
var provider = "deterministic-fixture";

PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose, string name) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, RootCertificateFile = ca, Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime, ApplicationName = name,
}, password);

await using (var migrate = Connect(PostgreSqlConnectionPurpose.TestMigration, "confluxor-v041-handoff-migrate-fixture"))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var result = await new MigrationRunner(catalog).RunAsync(migrate, new(MigrationAction.Apply, AllowMigration: true), token);
    Need(result.Error == MigrationError.None && catalog.Migrations.Length >= 40 &&
        result.Committed.Select(row => (row.Id, row.Checksum)).SequenceEqual(catalog.Migrations.Select(row => (row.Id, row.Checksum))),
        "fixture applies the exact ordered portable migrations over VerifyFull");
}
await using var dispatchSource = Connect(PostgreSqlConnectionPurpose.TestRuntime, dispatchName);
await using var mutationSource = Connect(PostgreSqlConnectionPurpose.TestRuntime, mutationName);
await using var observerSource = Connect(PostgreSqlConnectionPurpose.TestRuntime, "confluxor-v041-handoff-observe-fixture");
var dispatchStore = new PostgreSqlOrchestrationPersistence(dispatchSource);
var mutationStore = new PostgreSqlOrchestrationPersistence(mutationSource);
var observerStore = new PostgreSqlOrchestrationPersistence(observerSource);
var scheduler = new DurableScheduling(dispatchStore);
await using var observer = await observerSource.OpenConnectionAsync(token);
foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
foreach (var limit in new[] { output, new ResourceKey(ResourceKind.ConcurrentExecutions) })
    Need((await scheduler.ConfigureAsync(new(Guid.NewGuid(), scope, scope == CapacityScope.Provider ? provider : null,
        limit, 100), token)).Status == SchedulingStatus.Applied, "bounded local capacity configured");

await ScopeAsync();
await WithdrawalWinsAsync();
await LaunchWinsAsync();
Console.WriteLine("PASS V04.1 PostgreSQL dispatch authority handoff (3 checks)");
return 0;

async Task ScopeAsync()
{
    var scope = await SetupAsync();
    var foreign = Guid.NewGuid();
    await AddWorkspaceAsync(foreign, scope.Admin, scope.Member);
    Need(await mutationStore.TransactAsync(tx => tx.ChangeMembership(foreign, scope.Admin, scope.Member, 2,
        MembershipChange.Disable), token) == SchedulingStatus.Applied, "same principal revoked only in another workspace");
    var before = await observerStore.ReadAsync(token);
    var starts = 0;
    var authorized = await dispatchStore.BeginDispatchHandoffAsync(scope.Lease, scope.Dispatch, Start, token);
    Need(authorized is not null && await authorized == 37 && starts == 1, "exact authorized handoff answers once");
    Need(await dispatchStore.BeginDispatchHandoffAsync(scope.Lease with { Token = Guid.NewGuid() }, scope.Dispatch, Start, token) is null &&
        await dispatchStore.BeginDispatchHandoffAsync(scope.Lease, Guid.NewGuid(), Start, token) is null && starts == 1,
        "wrong lease or dispatch identity never begins the fixture effect");
    await UnchangedAsync(scope, before);
    Console.WriteLine("PASS exact durable lease and dispatch reject foreign fences without cross-workspace revocation leakage");

    Task<int> Start(CancellationToken _) { starts++; return Task.FromResult(37); }
}

async Task WithdrawalWinsAsync()
{
    var scope = await SetupAsync();
    var before = await observerStore.ReadAsync(token);
    var entered = Signal();
    var release = Signal();
    var starts = 0;
    var withdrawal = Task.Run(() => WithdrawAsync(scope, () =>
    {
        entered.TrySetResult();
        release.Task.WaitAsync(token).GetAwaiter().GetResult();
    }), token);
    Task<Task<int>?>? waiting = null;
    try
    {
        await entered.Task.WaitAsync(token);
        waiting = dispatchStore.BeginDispatchHandoffAsync(scope.Lease, scope.Dispatch,
            _ => Task.FromResult(Interlocked.Increment(ref starts)), token);
        await RequireBlockedAsync(dispatchName, mutationName);
        Need(starts == 0, "no callback while exact authority withdrawal holds the production lock");
    }
    finally { release.TrySetResult(); }
    Need(await withdrawal == SchedulingStatus.Applied && await waiting! is null && starts == 0,
        "committed withdrawal before an independently observed blocked launch denies its effect");
    await UnchangedAsync(scope, before);
    Console.WriteLine("PASS committed membership withdrawal wins the database race before callback invocation");
}

async Task LaunchWinsAsync()
{
    var scope = await SetupAsync();
    var before = await observerStore.ReadAsync(token);
    var inCallback = Signal();
    var returnPending = Signal();
    var providerResult = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
    var starts = 0;
    var launch = dispatchStore.BeginDispatchHandoffAsync(scope.Lease, scope.Dispatch, Start, token);
    Task<SchedulingStatus>? withdrawal = null;
    try
    {
        await inCallback.Task.WaitAsync(token);
        withdrawal = WithdrawAsync(scope);
        await RequireBlockedAsync(mutationName, dispatchName);
        Need(starts == 1 && !withdrawal.IsCompleted, "membership cannot commit while provider launch has the fence");
    }
    finally { returnPending.TrySetResult(); }
    var pending = await launch;
    Need(pending is not null && !pending.IsCompleted && await withdrawal! == SchedulingStatus.Applied,
        "after start, the fence releases before the pending provider operation finishes");
    Need(await dispatchStore.BeginDispatchHandoffAsync(scope.Lease, scope.Dispatch, Start, token) is null && starts == 1,
        "a post-revocation retry cannot start the same effect again");
    providerResult.SetResult(19);
    Need(await pending! == 19, "already started callback retains its own terminal observation");
    await UnchangedAsync(scope, before);
    Console.WriteLine("PASS fenced launch orders exact callback before withdrawal without releasing durable exposure");

    Task<int> Start(CancellationToken launchToken)
    {
        Interlocked.Increment(ref starts);
        inCallback.TrySetResult();
        returnPending.Task.WaitAsync(launchToken).GetAwaiter().GetResult();
        return providerResult.Task;
    }
}

async Task<Admission> SetupAsync()
{
    var workspace = Guid.NewGuid();
    var admin = Guid.NewGuid();
    var member = Guid.NewGuid();
    await AddWorkspaceAsync(workspace, admin, member);
    var now = DateTimeOffset.UtcNow;
    var work = new ScheduledWork(Guid.NewGuid(), provider, Guid.NewGuid().ToString("D"), null, "deterministic-fixture", "v1",
        ExecutionFunding.Local, [new(output, 10)], now);
    var scope = new StepInputScope(workspace.ToString("D"), work.TaskId, work.WorkVersion);
    var definition = new StepInputDefinition(1, "synthetic", "analyze", WorkflowMode.Analyze,
        [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch],
        [new("ready", "Ready?", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "synthetic")], ["yes"])]);
    var inputs = new ScheduledStepInputs(definition, new(scope, member, member, []), "synthetic",
        [new(scope, "ready", "yes", new(ContextOrigin.Repository, "synthetic", now, "v1"))])
    { EngineeringPolicyDigest = new string('a', 64) };
    Need((await scheduler.EnqueueWorkspaceAsync(work, inputs, token)).Status == SchedulingStatus.Applied, "governed workspace enqueue");
    var acquired = await scheduler.AcquireAsync(work.Id, "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(30), token);
    var job = acquired.Job ?? throw new InvalidOperationException($"Expected confirmed lease from acquisition, got {acquired.Status}/{acquired.Reason}.");
    var lease = job.Lease ?? throw new InvalidOperationException("Expected a valid acquired lease.");
    var checkpoint = (await dispatchStore.ReadCheckpointAsync(work.Id, lease.Epoch, token)).Current;
    var dispatch = Guid.NewGuid();
    Need(checkpoint?.Inputs.MembershipRevision == 2 &&
        (await scheduler.DispatchGovernedAsync(job, dispatch, checkpoint.Inputs, token)).Status == SchedulingStatus.Applied,
        "acknowledged governed dispatch from exact checkpoint and current member revision");
    return new(workspace, admin, member, lease, dispatch);
}

async Task AddWorkspaceAsync(Guid workspace, Guid admin, Guid member) =>
    Need(await mutationStore.TransactAsync(tx => tx.BootstrapWorkspace(workspace, admin) == SchedulingStatus.Applied &&
        tx.ChangeMembership(workspace, admin, member, 0, MembershipChange.Invite) == SchedulingStatus.Applied &&
        tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept) == SchedulingStatus.Applied, token),
        "workspace initialized through production membership operations");

Task<SchedulingStatus> WithdrawAsync(Admission scope, Action? beforeCommit = null) => mutationStore.TransactWorkspaceMutationAsync(tx =>
{
    var result = tx.ChangeMembership(scope.Workspace, scope.Admin, scope.Member, 2, MembershipChange.Disable);
    beforeCommit?.Invoke();
    return result;
}, () => true, SchedulingStatus.Denied, token);

async Task UnchangedAsync(Admission scope, SchedulingSnapshot before)
{
    var current = await observerStore.ReadAsync(token);
    Need(current.Jobs.Single(job => job.Work.Id == scope.Lease.JobId) is { State: ScheduledState.Dispatching, DispatchId: var dispatch } &&
        dispatch == scope.Dispatch && current.Settlements.IsEmpty && before.Settlements.IsEmpty,
        "exact durable dispatch remains unsettled and unchanged");
    var originalHolds = before.Reservations.Where(item => item.JobId == scope.Lease.JobId).ToArray();
    var latestHolds = current.Reservations.Where(item => item.JobId == scope.Lease.JobId).ToArray();
    Need(originalHolds.Length == 4 && latestHolds.SequenceEqual(originalHolds) &&
        latestHolds.All(hold => hold.Held > 0 && hold.Actual is null), "no handoff or authority withdrawal releases attributable holds");
}

async Task RequireBlockedAsync(string waiter, string holder)
{
    using var probeDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
    probeDeadline.CancelAfter(TimeSpan.FromMilliseconds(1500));
    using var query = new NpgsqlCommand("""
        SELECT EXISTS(SELECT 1 FROM pg_stat_activity waiter JOIN pg_stat_activity holder
           ON holder.pid=ANY(pg_blocking_pids(waiter.pid))
           WHERE waiter.datname=current_database() AND holder.datname=current_database()
             AND waiter.application_name=$1 AND holder.application_name=$2)
        """, observer);
    query.Parameters.Add(new NpgsqlParameter<string> { TypedValue = waiter });
    query.Parameters.Add(new NpgsqlParameter<string> { TypedValue = holder });
    while (await query.ExecuteScalarAsync(probeDeadline.Token) is not true)
        await Task.Delay(15, probeDeadline.Token);
}

static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
sealed record Admission(Guid Workspace, Guid Admin, Guid Member, LeaseIdentity Lease, Guid Dispatch);
