using Confluxor.Core;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;

if (args is not [var portValue, var anchor] || !int.TryParse(portValue, out var port) ||
    port is < 1024 or > 65535 || !Path.IsPathFullyQualified(anchor) || !File.Exists(anchor))
    return 2;
var password = Console.ReadLine();
if (string.IsNullOrWhiteSpace(password))
    return 2;

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
var token = deadline.Token;
var identity = PostgreSqlDeploymentIdentity.Orchestrix;

PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, RootCertificateFile = anchor, Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime,
}, password);

await using (var migrate = Connect(PostgreSqlConnectionPurpose.TestMigration))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var result = await new MigrationRunner(catalog)
        .RunAsync(migrate, new(MigrationAction.Apply, AllowMigration: true), token);
    Need(result.Error == MigrationError.None && catalog.Migrations.Length >= 40 &&
        result.Committed.Select(entry => (entry.Id, entry.Checksum))
            .SequenceEqual(catalog.Migrations.Select(entry => (entry.Id, entry.Checksum))),
        "The fixture did not apply the complete ordered portable catalog through the migration role.");
}

var input = new ResourceKey(ResourceKind.InputTokens);
var output = new ResourceKey(ResourceKind.OutputTokens);
var paid = new ResourceKey(ResourceKind.MonetarySpend, "USD");
var slots = new ResourceKey(ResourceKind.ConcurrentExecutions);
var demands = new Dictionary<ResourceKey, decimal> { [input] = 8, [output] = 6, [paid] = 1, [slots] = 1 };
const string provider = "settlement-fixture";
var at = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
var work = new ScheduledWork(Guid.NewGuid(), provider, "settlement-fixture-task", null,
    "synthetic-reserved-work", "exact-revision", ExecutionFunding.MeteredMonetary,
    [new(input, 8), new(output, 6), new(paid, 1)], at.AddSeconds(-2));
var dispatch = Guid.NewGuid();

await using (var initial = Connect(PostgreSqlConnectionPurpose.TestRuntime))
{
    var store = new PostgreSqlOrchestrationPersistence(initial);
    var scheduler = new DurableScheduling(store);
    Need(await store.RegisterTaskAsync(new TaskMetadata(work.TaskId, work.ProjectId, at), token) == PersistenceWriteResult.Applied,
        "Runtime did not register the exact task.");
    foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
    foreach (var resource in demands.Keys)
    {
        var definition = new CapacityDefinition(Guid.NewGuid(), scope, scope == CapacityScope.Provider ? provider : null,
            resource, resource == paid ? 4 : 32);
        Need((await scheduler.ConfigureAsync(definition, token)).Status == SchedulingStatus.Applied,
            "Runtime did not configure a fixture limit.");
    }
    Need((await scheduler.EnqueueAsync(work, token)).Status == SchedulingStatus.Applied, "Runtime did not admit the fixture.");
    var lease = (await scheduler.AcquireAsync(work.Id, "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(40), token)).Job?.Lease
        ?? throw new InvalidOperationException("Runtime did not reserve the fixture's known dimensions.");
    Need((await scheduler.DispatchAsync(lease, dispatch, token)).Status == SchedulingStatus.Applied,
        "Runtime did not apply the exact dispatch.");
    var progress = new SettlementEvidence(Guid.NewGuid(), work.Id, false, [new(input, 4), new(paid, 0.25m)], "fixture-progress");
    var uncertain = await scheduler.SettleAsync(lease, progress, token);
    var persisted = await store.ReadAsync(token);
    Need(uncertain is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.ReconciliationRequired,
        Job.Reason: SchedulingReason.UncertainDispatch, Job.TerminalConfirmed: false } &&
        persisted.Settlements.Select(row => row.Evidence.Id).SequenceEqual([progress.Id]),
        "Nonterminal progress did not keep an exact unresolved dispatch record.");
    AssertLedger(persisted, new Dictionary<ResourceKey, decimal?>());
}
Console.WriteLine("PASS nonterminal progress preserves all holds and publishes no actual consumption");

await using var connection = Connect(PostgreSqlConnectionPurpose.TestRuntime);
await using var independent = Connect(PostgreSqlConnectionPurpose.TestRuntime);
var resumed = new PostgreSqlOrchestrationPersistence(connection);
var observer = new PostgreSqlOrchestrationPersistence(independent);
var reconcile = new DurableScheduling(resumed);
var concurrent = new DurableScheduling(observer);
var partial = new SettlementEvidence(Guid.NewGuid(), work.Id, true, [new(input, 4)], "fixture-known-input");
var applied = await reconcile.ReconcileAsync(partial, token);
var beforeConflict = await observer.ReadAsync(token);
Need(applied is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.ReconciliationRequired,
    Job.Reason: SchedulingReason.UnknownConsumption, Job.TerminalConfirmed: true } &&
    beforeConflict.Settlements.Length == 2 && beforeConflict.Jobs.Single().DispatchId == dispatch,
    "Partial terminal observation did not preserve unresolved dimensions and exact dispatch.");
AssertLedger(beforeConflict, new Dictionary<ResourceKey, decimal?> { [input] = 4, [slots] = 0 });
Console.WriteLine("PASS new runtime connections observe only confirmed dimensions settled and unknown holds retained");

var contradictory = new SettlementEvidence(Guid.NewGuid(), work.Id, true,
    [new(output, 5), new(paid, .2m), new(input, 9)], "fixture-conflicting-late");
var conflict = await concurrent.ReconcileAsync(contradictory, token);
var afterConflict = await resumed.ReadAsync(token);
Need(conflict is { Status: SchedulingStatus.Conflict, Reason: SchedulingReason.Replay } &&
    afterConflict.Jobs.Single().Version == beforeConflict.Jobs.Single().Version &&
    afterConflict.Settlements.Select(row => row.Evidence.Id).SequenceEqual(beforeConflict.Settlements.Select(row => row.Evidence.Id)),
    "Conflicting prior usage did not reject the entire new record.");
AssertLedger(afterConflict, new Dictionary<ResourceKey, decimal?> { [input] = 4, [slots] = 0 });
Console.WriteLine("PASS conflicting known input cannot settle any remaining token or spend dimension");

var late = new SettlementEvidence(Guid.NewGuid(), work.Id, true, [new(output, 7), new(paid, .25m)], "fixture-late-complete");
var attempts = await Task.WhenAll(reconcile.ReconcileAsync(late, token), concurrent.ReconcileAsync(late, token));
var final = await observer.ReadAsync(token);
Need(attempts.Count(row => row.Status == SchedulingStatus.Applied) == 1 &&
    attempts.Count(row => row.Status == SchedulingStatus.AlreadyApplied) == 1 &&
    final.Settlements.Length == 3 && final.Settlements.Count(row => row.Evidence.Id == late.Id) == 1 &&
    final.Jobs.Single() is { State: ScheduledState.Completed, Reason: SchedulingReason.ResourceOverrun,
        TerminalConfirmed: true, Claims: 1 } job && job.DispatchId == dispatch,
    "Concurrent terminal evidence duplicated settlement, hid an overrun, or redispatched work.");
AssertLedger(final, new Dictionary<ResourceKey, decimal?> { [input] = 4, [output] = 7, [paid] = .25m, [slots] = 0 });
Console.WriteLine("PASS racing exact late receipts charge once, preserve original dispatch and record the overrun");

Console.WriteLine("V05 mixed settlement: 4 passed, 0 failed, 0 skipped.");
return 0;

void AssertLedger(SchedulingSnapshot snapshot, Dictionary<ResourceKey, decimal?> actuals)
{
    Need(snapshot.Accounts.Length == 8 && snapshot.Reservations.Length == 8, "Fixture lost a scope or resource ledger row.");
    foreach (var account in snapshot.Accounts)
    {
        var resource = account.Definition.Resource;
        var actual = actuals.GetValueOrDefault(resource);
        var hold = actual is null ? demands[resource] : 0;
        var reservation = snapshot.Reservations.Single(row => row.AccountId == account.Definition.Id);
        Need(reservation.JobId == work.Id && reservation.Epoch == 1 && reservation.Reserved == demands[resource] &&
            reservation.Held == hold && reservation.Actual == actual && account.Consumed == (actual ?? 0) && account.Reserved == hold,
            $"Unexpected {account.Definition.Scope} {resource.Kind} reservation, consumption, or accounting hold.");
    }
}

static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
