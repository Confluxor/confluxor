using Confluxor.Core;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Npgsql;

if (args is not [var portText, var ca] || !int.TryParse(portText, out var port) ||
    port is not (> 0 and <= 65535) || !Path.IsPathFullyQualified(ca) || !File.Exists(ca))
    throw new ArgumentException("Supply the disposable PostgreSQL port and absolute fixture CA path.");
var password = Console.ReadLine() ?? throw new InvalidOperationException("Missing disposable fixture credential.");
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
var token = deadline.Token;
var identity = PostgreSqlDeploymentIdentity.Orchestrix;
await using (var migrator = Connect(PostgreSqlConnectionPurpose.TestMigration, "v041-bounds-migrate"))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var result = await new MigrationRunner(catalog).RunAsync(migrator, new(MigrationAction.Apply, AllowMigration: true), token);
    Need(result.Error == MigrationError.None && result.Committed.Select(row => (row.Id, row.Checksum))
        .SequenceEqual(catalog.Migrations.Select(row => (row.Id, row.Checksum))), "Require the exact portable catalog.");
}

await using var connection = Connect(PostgreSqlConnectionPurpose.TestRuntime, "v041-bounds-runtime");
await using var readConnection = Connect(PostgreSqlConnectionPurpose.TestRuntime, "v041-bounds-observe");
var store = new PostgreSqlOrchestrationPersistence(connection);
var observer = new PostgreSqlOrchestrationPersistence(readConnection);
var scheduler = new DurableScheduling(store);
var recoveredScheduler = new DurableScheduling(observer);
const string provider = "v041-local-fixture";
var output = new ResourceKey(ResourceKind.OutputTokens);
var slots = new ResourceKey(ResourceKind.ConcurrentExecutions);
const int unrelatedTotal = 12;
foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
foreach (var resource in new[] { output, slots })
{
    var definition = new CapacityDefinition(Guid.NewGuid(), scope, scope == CapacityScope.Provider ? provider : null,
        resource, resource == output ? 200 : 2);
    Need((await scheduler.ConfigureAsync(definition, token)).Status == SchedulingStatus.Applied,
        "Provision bounded shared accounts using production scheduling.");
}

var historical = new List<SettlementEvidence>();
for (var index = 0; index < unrelatedTotal; index++)
{
    var unrelated = await LeaseAsync(5);
    var prior = Evidence(unrelated, 2);
    await DispatchAsync(unrelated);
    Need((await scheduler.SettleAsync(unrelated.Lease!, prior, token)).Job?.State == ScheduledState.Completed,
        "Create an unrelated but legitimately charged historical job on the same accounts.");
    historical.Add(prior);
}

var selected = await LeaseAsync(8);
var cancelled = await LeaseAsync(6);
var begin = await observer.ReadAsync(token);
var options = new NpgsqlConnectionStringBuilder
{
    Host = "127.0.0.1", Port = port, Database = identity.Test.Database, Username = identity.Test.Migrator,
    Password = password, SslMode = SslMode.VerifyFull, RootCertificate = ca, Pooling = false,
    GssEncryptionMode = GssEncryptionMode.Disable, RequireAuth = "ScramSHA256",
};
await using var fixtureOwner = new NpgsqlConnection(options.ConnectionString);
await fixtureOwner.OpenAsync(token);
using (var role = new NpgsqlCommand("SET ROLE orchestrix_test_owner", fixtureOwner))
    await role.ExecuteNonQueryAsync(token);

// A disposable owner-only sentinel yields a format error if a hot transition decodes unrelated
// history. Preserve and restore its original bytes. No grants, schema, live database or migration change.
var witness = historical[unrelatedTotal / 2];
var saved = await RawObservationAsync(witness.Id);
await SetObservationAsync(witness.Id, """[{"UnrecognizedFixtureField":true}]""");
try
{
    var unrecognized = await RawObservationAsync(witness.Id);
    Exception? inspection = null;
    try { await observer.ReadAsync(token); }
    catch (PostgreSqlPersistenceException error) { inspection = error; }
    Need(inspection is PostgreSqlPersistenceException { CommitMayHaveSucceeded: false, IsTransient: false, SqlState: null },
        "The full integrity path must detect the deliberately invalid historical payload.");

    var wrongLease = selected.Lease! with { Token = Guid.NewGuid() };
    Need(await scheduler.RenewAsync(wrongLease, TimeSpan.FromSeconds(60), token) is
        { Status: SchedulingStatus.Conflict, Reason: SchedulingReason.StaleLease },
        "Point renewal must reject a substituted lease instead of relying on the job ID alone.");
    var renewable = await scheduler.RenewAsync(selected.Lease!, TimeSpan.FromSeconds(60), token);
    Need(renewable.Status == SchedulingStatus.Applied && renewable.Job is { } renewal &&
        renewal.Lease == selected.Lease && renewal.LeaseExpiresAt > selected.LeaseExpiresAt && renewal.Version > selected.Version,
        "Exact point renewal must preserve ownership and extend the original lease without decoding unrelated history.");
    Console.WriteLine("PASS PostgreSQL point lease renewal checks the exact lease with unrelated history excluded");

    var dispatch = await DispatchAsync(selected);
    var settlement = Evidence(selected, 5);
    var result = await scheduler.SettleAsync(selected.Lease!, settlement, token);
    Need(result is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Completed, Job.TerminalConfirmed: true } &&
        result.Job.DispatchId == dispatch &&
        (await recoveredScheduler.SettleAsync(selected.Lease!, settlement, token)).Status == SchedulingStatus.AlreadyApplied &&
        (await recoveredScheduler.SettleAsync(selected.Lease!, settlement with { Observations = [new(output, 7)] }, token)).Status ==
        SchedulingStatus.Conflict, "Exact settlement succeeds once, preserves the dispatch and refuses a conflicting replay.");
    Console.WriteLine("PASS PostgreSQL point settlement applies once and denies conflicting replay");

    var cancellation = await recoveredScheduler.CancelAsync(cancelled.Work.Id, token);
    Need(cancellation is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Cancelled, Job.DispatchId: null } &&
        (await scheduler.CancelAsync(cancelled.Work.Id, token)).Status == SchedulingStatus.AlreadyApplied,
        "Cancelling an undispatched lease must release it once without materializing unrelated evidence.");
    Need(await RawObservationAsync(witness.Id) == unrecognized, "The tested operations must leave the unrelated sentinel alone.");
}
finally
{
    await SetObservationAsync(witness.Id, saved);
}
var full = await observer.ReadAsync(token);
Need(full.Jobs.Length == unrelatedTotal + 2 &&
    full.Settlements.Count(row => row.Evidence.JobId == selected.Work.Id) == 1 &&
    full.Settlements.All(row => row.Evidence.JobId != cancelled.Work.Id),
    "Full inspection must retain exactly the original jobs and one selected settlement, without a cancellation charge.");
var baselineSettlements = begin.Settlements.ToDictionary(row => row.Evidence.Id);
var remaining = full.Settlements.Where(row => row.Evidence.JobId != selected.Work.Id).ToArray();
Need(remaining.Length == baselineSettlements.Count && remaining.All(row =>
    baselineSettlements.TryGetValue(row.Evidence.Id, out var prior) && prior.RecordedAt == row.RecordedAt &&
    prior.Evidence == row.Evidence with { Observations = prior.Evidence.Observations } &&
    prior.Evidence.Observations.SequenceEqual(row.Evidence.Observations)),
    "Historical settlements must round-trip with unchanged scalar fields and exact ordered usage observations.");
Need(full.Accounts.Length == 4 && full.Accounts.Where(row => row.Definition.Resource == output).All(row =>
        row.Consumed == unrelatedTotal * 2 + 5 && row.Reserved == 0) &&
    full.Accounts.Where(row => row.Definition.Resource == slots).All(row => row.Consumed == 0 && row.Reserved == 0) &&
    full.Reservations.All(row => row.Held == 0) &&
    full.Reservations.Where(row => row.JobId != selected.Work.Id && row.JobId != cancelled.Work.Id).ToHashSet()
        .SetEquals(begin.Reservations.Where(row => row.JobId != selected.Work.Id && row.JobId != cancelled.Work.Id)),
    "Full inspection must still reconcile all historical effects with selected settlement and cancellation.");
Console.WriteLine("PASS PostgreSQL point cancellation releases holds and separate full history inspection remains strict");
Console.WriteLine("PASS V04.1 bounded PostgreSQL financial transitions (3 checks)");
return 0;

async Task<ScheduledJob> LeaseAsync(decimal maximum)
{
    var observed = DateTimeOffset.UtcNow;
    var at = observed.AddTicks(-(observed.Ticks % TimeSpan.TicksPerMicrosecond)).AddSeconds(-1);
    var work = new ScheduledWork(Guid.NewGuid(), provider, Guid.NewGuid().ToString("D"), null,
        "local-bounded-transition", "exact-v1", ExecutionFunding.Local, [new(output, maximum)], at);
    Need(await store.RegisterTaskAsync(new TaskMetadata(work.TaskId, null, at), token) == PersistenceWriteResult.Applied &&
        (await scheduler.EnqueueAsync(work, token)).Status == SchedulingStatus.Applied, "Enqueue the exact fixture job.");
    var acquired = await scheduler.AcquireAsync(work.Id, "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(35), token);
    return acquired is { Status: SchedulingStatus.Applied, Job.Lease: not null } ? acquired.Job :
        throw new InvalidOperationException("The exact fixture lease was refused.");
}

async Task<Guid> DispatchAsync(ScheduledJob job)
{
    var dispatch = Guid.NewGuid();
    Need((await scheduler.DispatchAsync(job.Lease!, dispatch, token)).Status == SchedulingStatus.Applied,
        "Apply the exact fixture dispatch without invoking a provider.");
    return dispatch;
}

SettlementEvidence Evidence(ScheduledJob job, decimal actual) =>
    new(Guid.NewGuid(), job.Work.Id, true, [new(output, actual)], "fixture-terminal-usage");

async Task<string> RawObservationAsync(Guid id)
{
    using var query = new NpgsqlCommand("SELECT observations::text FROM accounting.settlement_events WHERE event_id=$1", fixtureOwner);
    query.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
    return await query.ExecuteScalarAsync(token) as string ??
        throw new InvalidOperationException("The exact unrelated history witness is absent.");
}

async Task SetObservationAsync(Guid id, string content)
{
    using var command = new NpgsqlCommand("""
        UPDATE accounting.settlement_events SET observations=$2::jsonb WHERE event_id=$1
        """, fixtureOwner);
    command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
    command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = content });
    Need(await command.ExecuteNonQueryAsync(token) == 1, "Change exactly the disposable unrelated history witness.");
}

PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose, string application) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, RootCertificateFile = ca, Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime, ApplicationName = application,
}, password);

static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
