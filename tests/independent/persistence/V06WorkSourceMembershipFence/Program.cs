using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Npgsql;

if (args is not [var portText, var ca] || !int.TryParse(portText, out var port) ||
    port is not (> 0 and <= 65535) || !Path.IsPathFullyQualified(ca) || !File.Exists(ca))
    throw new ArgumentException("Supply the disposable PostgreSQL port and absolute fixture CA path.");
var password = Console.ReadLine() ?? throw new InvalidOperationException("Missing disposable fixture credential.");
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
var token = timeout.Token;
var deployment = PostgreSqlDeploymentIdentity.Orchestrix;
const string withdrawalName = "v06-source-membership-withdrawal";
const string sourceName = "v06-source-membership-read";
const string binding = "exact-source-binding";
await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration, "v06-source-membership-migration"))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var result = await new MigrationRunner(catalog).RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true), token);
    Need(result.Error == MigrationError.None && result.Committed.Select(row => (row.Id, row.Checksum))
        .SequenceEqual(catalog.Migrations.Select(row => (row.Id, row.Checksum))), "Apply exact portable migrations.");
}

await using var source = Connect(PostgreSqlConnectionPurpose.TestRuntime, sourceName);
await using var withdrawal = Connect(PostgreSqlConnectionPurpose.TestRuntime, withdrawalName);
await using var observations = Connect(PostgreSqlConnectionPurpose.TestRuntime, "v06-source-membership-observe");
var store = new PostgreSqlOrchestrationPersistence(source);
var revoker = new PostgreSqlOrchestrationPersistence(withdrawal);
var observerStore = new PostgreSqlOrchestrationPersistence(observations);
await using var observer = await observations.OpenConnectionAsync(token);
var left = new WorkSourceKey(Guid.NewGuid(), Guid.NewGuid(), "same-container");
var right = new WorkSourceKey(Guid.NewGuid(), Guid.NewGuid(), "same-container");
var caretaker = Guid.NewGuid();
var reader = Guid.NewGuid();
foreach (var key in new[] { left, right })
{
    Need(await store.BootstrapDeclaredWorkspaceAsync(key.Workspace, caretaker, token) == SchedulingStatus.Applied,
        "Establish a distinct active administrator for each workspace.");
    Need(await store.TransactAsync(tx =>
        tx.ChangeMembership(key.Workspace, caretaker, reader, 0, MembershipChange.Invite) == SchedulingStatus.Applied &&
        tx.ChangeMembership(key.Workspace, reader, reader, 1, MembershipChange.Accept) == SchedulingStatus.Applied &&
        tx.ChangeMembership(key.Workspace, caretaker, reader, 2, MembershipChange.ChangeRole, WorkspaceRole.Administrator) ==
        SchedulingStatus.Applied, token), "Enrol the same independently identified administrator in both workspaces.");
}
await store.TransactAsync(tx =>
{
    tx.ConfigureWorkSources([new(left, binding, TimeSpan.FromMinutes(5), [reader]),
        new(right, binding, TimeSpan.FromMinutes(5), [reader])]);
    return true;
}, token);

var leftCheckpoint = await Checkpoint(left, reader);
var rightCheckpoint = await Checkpoint(right, reader);
var admitted = Decision(left, leftCheckpoint);
var foreign = admitted with { Key = right };
var substitutedActor = admitted with { Actor = caretaker };
var writes = 0;
void Wrote(CancellationToken _) => Interlocked.Increment(ref writes);
Need(!await store.WriteWorkSourceInvocationAsync(admitted, leftCheckpoint, () => true, Wrote, token) &&
    await store.DecideWorkSourceAsync(admitted, null, () => true, token) == SchedulingStatus.Applied &&
    !await store.WriteWorkSourceInvocationAsync(foreign, rightCheckpoint, () => true, Wrote, token) &&
    !await store.WriteWorkSourceInvocationAsync(substitutedActor, await Checkpoint(left, caretaker), () => true, Wrote, token) &&
    writes == 0, "A real write must have an exact accepted request, workspace and actor binding.");
Console.WriteLine("PASS Source write guard denies missing admission and substituted workspace or actor");

var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var releaseWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var send = store.WriteWorkSourceInvocationAsync(admitted, leftCheckpoint, () => true, ct =>
{
    Wrote(ct);
    sending.SetResult();
    releaseWrite.Task.WaitAsync(ct).GetAwaiter().GetResult();
}, token);
await sending.Task.WaitAsync(token);
var revoked = revoker.TransactAsync(tx => tx.ChangeMembership(left.Workspace, caretaker, reader, 3, MembershipChange.Disable), token);
try
{
    using var blockDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
    blockDeadline.CancelAfter(TimeSpan.FromMilliseconds(900));
    using var blocked = new NpgsqlCommand("""
        SELECT EXISTS(SELECT FROM pg_stat_activity waiter JOIN pg_stat_activity holder
            ON holder.pid=ANY(pg_blocking_pids(waiter.pid))
            WHERE waiter.datname=current_database() AND holder.datname=current_database()
             AND waiter.application_name=$1 AND holder.application_name=$2)
        """, observer);
    blocked.Parameters.Add(new NpgsqlParameter<string> { TypedValue = withdrawalName });
    blocked.Parameters.Add(new NpgsqlParameter<string> { TypedValue = sourceName });
    while (await blocked.ExecuteScalarAsync(blockDeadline.Token) is not true)
        await Task.Delay(10, blockDeadline.Token);
}
finally
{
    releaseWrite.TrySetResult();
}
Need(await send && await revoked == SchedulingStatus.Applied &&
    !await store.WriteWorkSourceInvocationAsync(admitted, leftCheckpoint, () => true, Wrote, token) &&
    await store.DecideWorkSourceAsync(admitted, Page("stale-after-write"), () => true, token) == SchedulingStatus.Denied &&
    await observerStore.ReadWorkSourceCheckpointAsync(left, reader, binding, token) == null &&
    (await Checkpoint(left, caretaker)) == leftCheckpoint && (await Checkpoint(right, reader)) == rightCheckpoint &&
    (await OutcomesAsync(left, admitted.Request)).SequenceEqual([GovernanceOutcome.Allowed, GovernanceOutcome.Denied]) &&
    writes == 1, "Revocation waits for the admitted physical write, then denies a new write and import only in that workspace.");
Console.WriteLine("PASS Membership revocation waits for the guarded write and then prevents stale source import");

var next = Decision(right, rightCheckpoint);
Need(await store.DecideWorkSourceAsync(next, null, () => true, token) == SchedulingStatus.Applied &&
    await store.WriteWorkSourceInvocationAsync(next, rightCheckpoint, () => true, Wrote, token),
    "A current actor can initiate an independent bounded source read in the other workspace.");
var beforeCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var releaseCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var current = 1;
var polls = 0;
var contested = store.DecideWorkSourceAsync(next, Page("discard-before-commit"), () =>
{
    if (Interlocked.Increment(ref polls) == 2)
    {
        beforeCommit.SetResult();
        releaseCommit.Task.WaitAsync(token).GetAwaiter().GetResult();
    }
    return Volatile.Read(ref current) != 0;
}, token);
await beforeCommit.Task.WaitAsync(token);
try
{
    Need(await Checkpoint(right, reader) == rightCheckpoint, "Other connections must not see staged source data before commit.");
    Volatile.Write(ref current, 0);
}
finally
{
    releaseCommit.TrySetResult();
}
Need(await contested == SchedulingStatus.Denied && (await Checkpoint(right, reader)) == rightCheckpoint &&
    (await OutcomesAsync(right, next.Request)).SequenceEqual([GovernanceOutcome.Allowed, GovernanceOutcome.Denied]),
    "The security withdrawal must roll back the staged page and success projection while retaining an attributable denial.");
var fresh = Decision(right, rightCheckpoint);
Need(await store.DecideWorkSourceAsync(fresh, null, () => true, token) == SchedulingStatus.Applied &&
    await store.WriteWorkSourceInvocationAsync(fresh, rightCheckpoint, () => true, Wrote, token) &&
    await store.DecideWorkSourceAsync(fresh, Page("fresh-after-denial"), () => true, token) == SchedulingStatus.Applied &&
    (await Checkpoint(right, reader)).Version == rightCheckpoint.Version + 1 &&
    (await OutcomesAsync(right, fresh.Request)).SequenceEqual([GovernanceOutcome.Allowed, GovernanceOutcome.Resolved]) &&
    (await Checkpoint(left, caretaker)) == leftCheckpoint && writes == 3,
    "A fresh scoped decision commits only its own page and independent exact acknowledgement.");
Need(await observerStore.TransactAsync(tx =>
    tx.ReadBacklog(left.Workspace, caretaker, Guid.Empty, 10) is { Length: 0 } &&
    tx.ReadBacklog(right.Workspace, reader, Guid.Empty, 10) is { Length: 1 } backlog &&
    backlog[0].Issue?.Id == "fresh-after-denial", token),
    "Only the fresh, authorized source page may enter the scoped backlog.");
Console.WriteLine("PASS Late authority withdrawal rolls back page and success audit before a fresh exact import");
Console.WriteLine("PASS V06 PostgreSQL work-source membership fence (3 checks)");
return 0;

PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose, string name) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, deployment, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, RootCertificateFile = ca, Database = deployment.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? deployment.Test.Migrator : deployment.Test.Runtime,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime, ApplicationName = name,
}, password);

async Task<WorkSourceCheckpoint> Checkpoint(WorkSourceKey key, Guid actor) =>
    await observerStore.ReadWorkSourceCheckpointAsync(key, actor, binding, token) ??
    throw new InvalidOperationException("Missing currently scoped fixture checkpoint.");

WorkSourceDecision Decision(WorkSourceKey key, WorkSourceCheckpoint checkpoint) =>
    new(key, reader, checkpoint.Version, Guid.NewGuid(), binding, false, DateTimeOffset.UtcNow, null);

static WorkSourcePage Page(string instance)
{
    var at = DateTimeOffset.UtcNow;
    return new([new(instance, "FIXTURE-1", "https://fixture.invalid/1", at, at, instance,
        "Fixture source title", null, "open", [])]);
}

async Task<GovernanceOutcome[]> OutcomesAsync(WorkSourceKey key, Guid request)
{
    using var query = new NpgsqlCommand("""
        SELECT (governance->>'outcome')::integer FROM observability.operational_events
        WHERE workspace_id=$1 AND source_id=$2 AND kind='source-authority' AND (governance->>'request')::uuid=$3
        ORDER BY sequence
        """, observer);
    query.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = key.Workspace });
    query.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = key.Connection });
    query.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = request });
    var results = new List<GovernanceOutcome>();
    await using var rows = await query.ExecuteReaderAsync(token);
    while (await rows.ReadAsync(token)) results.Add((GovernanceOutcome)rows.GetInt32(0));
    return results.ToArray();
}

static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
