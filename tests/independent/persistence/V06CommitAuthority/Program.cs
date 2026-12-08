using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;

if (args is not [var mode, var directPort, var proxiedPort, var workspace, var actor, var request])
    return 2;
var password = Console.ReadLine() ?? throw new InvalidOperationException("Fixture credential missing.");
PostgreSqlConnectionSource Source(string port) => new(new(PostgreSqlConnectionPurpose.TestRuntime,
    PostgreSqlTlsMode.DisableOnLoopback, PostgreSqlDeploymentIdentity.Orchestrix, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = int.Parse(port), Database = "orchestrix_test", Username = "orchestrix_test",
    RequireDecisionRetention = true
}, password);

var operation = new GuardrailRequest(GuardrailRequestKind.Preview, Guid.Parse(workspace), Guid.Parse(actor),
    "isolated-diagnostic", "read-fixture-marker", 1, Guid.Parse(request), Guid.Empty, new string('a', 64), 120);
await using var direct = Source(directPort);
var store = new PostgreSqlOrchestrationPersistence(direct);
if (mode == "journal")
{
    await using var checkedOut = await direct.OpenConnectionAsync();
    Check(checkedOut.State == System.Data.ConnectionState.Open, "valid portable checkout");
    try
    {
        await store.RecordGuardrailRequestAsync(operation, default);
        Check(false, "journal failure cannot return authority");
    }
    catch (PostgreSqlPersistenceException error) when (!error.CommitMayHaveSucceeded && error.SqlState == "23514") { }
    Console.WriteLine("portable checkout passed; journal statement refused; commit not attempted");
    return 0;
}

await using var proxied = Source(proxiedPort);
var delayed = new PostgreSqlOrchestrationPersistence(proxied);
var scheduler = new DurableScheduling(store);
var interrupted = new DurableScheduling(delayed);
var now = DateTimeOffset.UtcNow;
now = now.AddTicks(-(now.UtcTicks % TimeSpan.TicksPerMicrosecond));
var output = new ResourceKey(ResourceKind.OutputTokens);
var work = new ScheduledWork(operation.Request, "fixture", "synthetic", null, "fixture", "v1",
    ExecutionFunding.Local, [new(output, 10)], now.AddSeconds(-5));
var dispatch = operation.Actor;
var proof = new SettlementEvidence(operation.Workspace, work.Id, true, [new(output, 4)], "fixture:confirmed");
if (mode != "enqueue")
    Check((await scheduler.EnqueueAsync(work)).Status == SchedulingStatus.Applied, "admitted work");
LeaseIdentity? lease = null;
if (mode is "dispatch" or "dispatch-journal" or "settlement")
{
    var claimed = await scheduler.AcquireAsync(work.Id, "fixture-worker", Guid.NewGuid(), TimeSpan.FromMinutes(1));
    lease = claimed.Job?.Lease ?? throw new InvalidOperationException("Fixture lease missing.");
    if (mode == "settlement")
        Check((await scheduler.DispatchAsync(lease, dispatch)).Status == SchedulingStatus.Applied, "dispatch claim");
}
if (mode == "dispatch-journal")
{
    try
    {
        await scheduler.DispatchAsync(lease!, dispatch);
        Check(false, "unrecorded dispatch returned authority");
    }
    catch (PostgreSqlPersistenceException error) when (!error.CommitMayHaveSucceeded && error.SqlState == "23514") { }
    var beforeDispatch = await store.ReadAsync();
    var leased = beforeDispatch.Jobs.Single(row => row.Work.Id == work.Id);
    Check(leased.State == ScheduledState.Leased && leased.DispatchId is null &&
        beforeDispatch.Reservations.Any(row => row.JobId == work.Id && row.Held == 10 && row.Actual is null),
        "journal failure rolled back dispatch and preserved lease hold");
    Console.WriteLine("scheduler journal statement refused; dispatch uncommitted and hold retained");
    return 0;
}

try
{
    _ = await (mode switch
    {
        "enqueue" => interrupted.EnqueueAsync(work),
        "dispatch" => interrupted.DispatchAsync(lease!, dispatch),
        "settlement" => interrupted.ReconcileAsync(proof),
        _ => throw new InvalidOperationException("Unsupported fault phase.")
    });
    Check(false, "lost acknowledgement returned authority");
}
catch (PostgreSqlPersistenceException error) when (error.CommitMayHaveSucceeded && !error.IsTransient) { }

var durable = await store.ReadAsync();
var job = durable.Jobs.Single(row => row.Work.Id == work.Id);
if (mode == "enqueue")
{
    Check(job.State == ScheduledState.Queued && (await scheduler.EnqueueAsync(work)).Status == SchedulingStatus.AlreadyApplied,
        "exact admission replay");
}
else if (mode == "dispatch")
{
    Check(job.State == ScheduledState.Dispatching && job.DispatchId == dispatch &&
        durable.Reservations.Any(row => row.JobId == work.Id && row.Held == 10 && row.Actual is null),
        "acknowledgement uncertainty retains exact fence and hold");
    Check((await scheduler.DispatchAsync(lease!, dispatch)).Status != SchedulingStatus.Applied, "dispatch replay returned authority");
    Check((await scheduler.DispatchAsync(lease!, Guid.NewGuid())).Status != SchedulingStatus.Applied, "conflicting dispatch returned authority");
}
else
{
    Check(job.State == ScheduledState.Completed && durable.Settlements.Single(row => row.Evidence.Id == proof.Id).Evidence.JobId == work.Id,
        "settlement receipt survives lost acknowledgement");
    Check((await scheduler.ReconcileAsync(proof)).Status == SchedulingStatus.AlreadyApplied, "exact settlement replay");
    var final = await store.ReadAsync();
    Check(final.Settlements.Count(row => row.Evidence.JobId == work.Id) == 1 &&
        final.Reservations.Where(row => row.JobId == work.Id && row.Reserved == 10).All(row => row.Held == 0 && row.Actual == 4),
        "one recorded settlement");
}
Console.WriteLine("commit acknowledgement interrupted; reconciled by durable identity");
return 0;

static void Check(bool success, string invariant)
{
    if (!success) throw new InvalidOperationException(invariant);
}
