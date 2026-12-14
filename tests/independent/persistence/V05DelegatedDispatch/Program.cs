using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Npgsql;

if (args is not [var portText, var ca] || !int.TryParse(portText, out var port) || !File.Exists(ca))
    throw new ArgumentException("Expected the disposable PostgreSQL port and exact fixture CA.");
var password = Console.ReadLine() ?? throw new InvalidOperationException("Expected the fixture password on standard input.");
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var token = deadline.Token;
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);

const string gateName = "confluxor-v05-delegate-handoff";
const string mutationName = "confluxor-v05-delegate-mutation";
const string provider = "deterministic-fixture";
var policy = new string('a', 64);
var output = new ResourceKey(ResourceKind.OutputTokens);
var identity = PostgreSqlDeploymentIdentity.Orchestrix;
PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose, string name) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, RootCertificateFile = ca, Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime, ApplicationName = name,
}, password);

await using (var migrator = Connect(PostgreSqlConnectionPurpose.TestMigration, "confluxor-v05-delegate-migrate"))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var result = await new MigrationRunner(catalog).RunAsync(migrator, new(MigrationAction.Apply, AllowMigration: true), token);
    Need(result.Error == MigrationError.None &&
        result.Committed.Select(row => (row.Id, row.Checksum)).SequenceEqual(catalog.Migrations.Select(row => (row.Id, row.Checksum))),
        "Apply exact ordered migrations over VerifyFull.");
}
await using var gate = Connect(PostgreSqlConnectionPurpose.TestRuntime, gateName);
await using var mutation = Connect(PostgreSqlConnectionPurpose.TestRuntime, mutationName);
await using var observation = Connect(PostgreSqlConnectionPurpose.TestRuntime, "confluxor-v05-delegate-observe");
var gateStore = new PostgreSqlOrchestrationPersistence(gate);
var mutationStore = new PostgreSqlOrchestrationPersistence(mutation);
var observerStore = new PostgreSqlOrchestrationPersistence(observation);
var scheduler = new DurableScheduling(gateStore);
await using var observer = await observation.OpenConnectionAsync(token);

foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
foreach (var resource in new[] { output, new ResourceKey(ResourceKind.ConcurrentExecutions) })
    Need((await scheduler.ConfigureAsync(new(Guid.NewGuid(), scope, scope == CapacityScope.Provider ? provider : null,
        resource, 100), token)).Status == SchedulingStatus.Applied, "Configure bounded fixture capacity.");

var original = Guid.NewGuid();
var alternate = Guid.NewGuid();
var primary = await SetupAsync(original);
var separate = await SetupAsync(original);
var first = await DispatchAsync(primary, original);
var independent = await DispatchAsync(separate, original);

Need(await ContinueAsync(primary.Workspace, primary.Task, original, first) &&
    !await ContinueAsync(primary.Workspace, primary.Task, primary.Admin, first) &&
    !await ContinueAsync(primary.Workspace, primary.Task, primary.Owner, first) &&
    !await ContinueAsync(separate.Workspace, primary.Task, original, first) &&
    await gateStore.ReadBacklogAuthorityAsync(primary.Workspace, primary.Task, primary.Admin, token) is null,
    "Exact continuation authority belongs to the registered delegate, not a different task owner, administrator or workspace.");
Console.WriteLine("PASS exact delegate continuation refuses owner substitution, unassigned administrator and foreign workspace");

var before = await observerStore.ReadAsync(token);
var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var replacing = mutationStore.TransactWorkspaceMutationAsync(tx =>
{
    var result = tx.SetTaskAssignment(primary.Workspace, primary.Admin, primary.Task, first.Revision, primary.Owner, alternate);
    Need(result == SchedulingStatus.Applied, "The registered owner stays in place while the exact task's delegate changes.");
    entered.TrySetResult();
    release.Task.WaitAsync(token).GetAwaiter().GetResult();
    return result;
}, () => true, SchedulingStatus.Denied, token);
var launches = 0;
Task<int> Start(CancellationToken _) => Task.FromResult(Interlocked.Increment(ref launches));
Task<Task<int>?>? pending = null;
try
{
    await entered.Task.WaitAsync(token);
    pending = gateStore.BeginDispatchHandoffAsync(first.Lease, first.Dispatch, Start, token);
    await RequireBlockedAsync();
    Need(launches == 0, "The attempted handoff awaits the uncommitted exact assignment change.");
}
finally { release.TrySetResult(); }
Need(await replacing == SchedulingStatus.Applied && await pending! is null && launches == 0 &&
    await observerStore.TransactAsync(tx => tx.IsActiveMember(primary.Workspace, original), token),
    "Revoking only the task assignment must fence the existing dispatch even while the former delegate stays an active member.");
var updated = await gateStore.ReadBacklogAuthorityAsync(primary.Workspace, primary.Task, alternate, token);
Need(updated is not null && updated.Scope.Revision != first.Revision &&
    await gateStore.ReadBacklogAuthorityAsync(primary.Workspace, primary.Task, original, token) is null &&
    !await ContinueAsync(primary.Workspace, primary.Task, alternate, first) &&
    !await ContinueAsync(primary.Workspace, primary.Task, original, first),
    "The replacement delegate receives current task authority but cannot inherit the old delegate's registered attempt.");
await UnchangedAsync(first, before);
Console.WriteLine("PASS committed task-specific revocation fences an already claimed dispatch without releasing held exposure");

Need(await mutationStore.TransactAsync(tx => tx.SetTaskAssignment(primary.Workspace, primary.Admin, primary.Task,
    updated!.Scope.Revision, primary.Owner, original), token) == SchedulingStatus.Applied,
    "Reinstating the same delegate must create a new exact task revision.");
var reinstated = await gateStore.ReadBacklogAuthorityAsync(primary.Workspace, primary.Task, original, token);
Need(reinstated is not null && reinstated.Scope.Revision != first.Revision &&
    await gateStore.BeginDispatchHandoffAsync(first.Lease, first.Dispatch, Start, token) is null && launches == 0,
    "Restoring the same principal must not revive the old job, lease, dispatch or source revision.");
var fresh = await DispatchAsync(primary, original);
var freshResult = await gateStore.BeginDispatchHandoffAsync(fresh.Lease, fresh.Dispatch, Start, token);
var separateResult = await gateStore.BeginDispatchHandoffAsync(independent.Lease, independent.Dispatch, Start, token);
Need(fresh.Revision == reinstated!.Scope.Revision && freshResult is not null && await freshResult == 1 &&
    separateResult is not null && await separateResult == 2,
    "Fresh exact authority permits new work while the other workspace's earlier assignment is unaffected.");
await UnchangedAsync(first, before);
Console.WriteLine("PASS reinstatement permits only fresh source authority and leaves other workspace delegation unchanged");
Console.WriteLine("PASS V05 PostgreSQL delegated dispatch authority (3 checks)");

async Task<Ticket> SetupAsync(Guid member)
{
    var workspace = Guid.NewGuid();
    var administrator = Guid.NewGuid();
    var owner = Guid.NewGuid();
    var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
    return await mutationStore.TransactAsync(tx =>
    {
        Need(tx.BootstrapWorkspace(workspace, administrator) == SchedulingStatus.Applied, "Bootstrap the exact workspace.");
        foreach (var principal in new[] { member, owner, alternate })
            Need(tx.ChangeMembership(workspace, administrator, principal, 0, MembershipChange.Invite) == SchedulingStatus.Applied &&
                tx.ChangeMembership(workspace, principal, principal, 1, MembershipChange.Accept) == SchedulingStatus.Applied,
                "Bind separate owner, current delegate and possible replacement identities.");
        tx.ConfigureWorkSources([..tx.Snapshot.WorkSources.Select(item => item.Registration),
            new(source, "fixture", TimeSpan.FromMinutes(10), [member, owner, alternate])]);
        var now = tx.TransactionTime;
        Need(tx.ApplyWorkSourcePage(source, administrator, 0, new([
            new("1", "LOCAL-1", "https://fixture.invalid/issues/1", now, now, "v1", "Synthetic issue", null, "open", ["owner"])
        ]), now, null) == SchedulingStatus.Applied &&
            tx.SetSourceMapping(source, administrator, "owner", owner, 1) == SchedulingStatus.Applied,
            "Import current synthetic source and verify its mapped owner.");
        var ticket = tx.ReadBacklog(workspace, owner, Guid.Empty, 1)!.Value.Single();
        Need(tx.SetTaskAssignment(workspace, administrator, ticket.Id, ticket.Revision, owner, member) == SchedulingStatus.Applied,
            "Grant the exact imported task delegation.");
        return new Ticket(workspace, administrator, owner, ticket.Id);
    }, token);
}

async Task<Claim> DispatchAsync(Ticket ticket, Guid actor)
{
    var authority = await gateStore.ReadBacklogAuthorityAsync(ticket.Workspace, ticket.Task, actor, token);
    Need(authority is { Delegates: [var delegated] } && delegated == actor &&
        authority.Owner == ticket.Owner && authority.Requester == actor, "Read the exact SQL-backed delegated authority.");
    var scope = authority!.Scope;
    var work = new ScheduledWork(Guid.NewGuid(), provider, scope.Task, null, "fixture", scope.Revision,
        ExecutionFunding.Local, [new(output, 10)], DateTimeOffset.UtcNow);
    var definition = new StepInputDefinition(1, "v1", "analyze", WorkflowMode.Analyze,
        [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch],
        [new("ready", "Ready?", TimeSpan.FromMinutes(10), [new(ContextOrigin.Repository, "fixture")], ["yes"])]);
    var inputs = new ScheduledStepInputs(definition, authority, "fixture",
        [new(scope, "ready", "yes", new(ContextOrigin.Repository, "fixture", work.EligibleAt, "v1"))])
    { EngineeringPolicyDigest = policy };
    Need((await scheduler.EnqueueWorkspaceAsync(work, inputs, token)).Status == SchedulingStatus.Applied,
        "Admit the current exact delegated work.");
    var acquisition = await scheduler.AcquireAsync(work.Id, "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(30), token);
    var lease = acquisition.Job?.Lease ?? throw new InvalidOperationException($"Expected lease, got {acquisition.Status}/{acquisition.Reason}.");
    var name = Guid.NewGuid();
    Need((await scheduler.DispatchGovernedAsync(acquisition.Job!, name, inputs, token)).Status == SchedulingStatus.Applied,
        "Persist an exact current dispatch before the provider handoff.");
    var checkpoint = (await gateStore.ReadCheckpointAsync(work.Id, lease.Epoch, token)).Current!;
    return new(work.Id, scope.Revision, lease, name, checkpoint.Id);
}

Task<bool> ContinueAsync(Guid workspace, Guid task, Guid actor, Claim dispatch) =>
    gateStore.AcknowledgeContinuationAsync(workspace, task, actor, dispatch.Run, dispatch.Checkpoint, policy,
        Guid.NewGuid(), () => true, token);

async Task UnchangedAsync(Claim dispatch, SchedulingSnapshot before)
{
    var current = await observerStore.ReadAsync(token);
    var expected = before.Reservations.Where(row => row.JobId == dispatch.Run).ToHashSet();
    Need(expected.Count == 4 && expected.All(row => row.Held > 0 && row.Actual is null) &&
        current.Reservations.Where(row => row.JobId == dispatch.Run).ToHashSet().SetEquals(expected) &&
        current.Jobs.Single(job => job.Work.Id == dispatch.Run) is
            { State: ScheduledState.Dispatching, TerminalConfirmed: false, Lease: var live, DispatchId: var id } &&
        dispatch.Lease == live && dispatch.Dispatch == id && current.Settlements.IsEmpty,
        "No authority withdrawal or fresh handoff can release, settle or mutate the old attributable holds.");
}

async Task RequireBlockedAsync()
{
    using var probeDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
    probeDeadline.CancelAfter(TimeSpan.FromMilliseconds(1500));
    using var query = new NpgsqlCommand("""
        SELECT EXISTS(SELECT 1 FROM pg_stat_activity waiter JOIN pg_stat_activity holder
           ON holder.pid=ANY(pg_blocking_pids(waiter.pid))
           WHERE waiter.datname=current_database() AND holder.datname=current_database()
             AND waiter.application_name=$1 AND holder.application_name=$2)
        """, observer);
    query.Parameters.Add(new NpgsqlParameter<string> { TypedValue = gateName });
    query.Parameters.Add(new NpgsqlParameter<string> { TypedValue = mutationName });
    while (await query.ExecuteScalarAsync(probeDeadline.Token) is not true)
        await Task.Delay(15, probeDeadline.Token);
}

static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed record Ticket(Guid Workspace, Guid Admin, Guid Owner, Guid Task);
sealed record Claim(Guid Run, string Revision, LeaseIdentity Lease, Guid Dispatch, Guid Checkpoint);
