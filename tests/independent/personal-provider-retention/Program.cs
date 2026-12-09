using Npgsql;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

if (args is not ["native", var chain, var portText] || !int.TryParse(portText, out var port) ||
    port is < 1024 or > 65535 || !Console.IsInputRedirected) throw new ArgumentException("Disposable fixture required.");
var lineage = chain switch
{
    "legacy" => PostgreSqlMigrationLineage.Legacy,
    "portable" => PostgreSqlMigrationLineage.PortableV1,
    _ => throw new ArgumentException("Unknown lineage.")
};
var id = chain == "legacy" ? PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
var password = Console.ReadLine() ?? throw new InvalidDataException("Missing fixture password.");
PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) =>
    new(new PostgreSqlConnectionOptions(purpose, PostgreSqlTlsMode.DisableOnLoopback, id, lineage)
    {
        Host = "127.0.0.1", Port = port, Database = id.Test.Database,
        Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? id.Test.Migrator : id.Test.Runtime
    }, password);
var checks = 0;
void Check(bool predicate, string name)
{
    if (!predicate) throw new InvalidDataException(name);
    Console.WriteLine("PASS " + name);
    checks++;
}
await using var migrator = Connect(PostgreSqlConnectionPurpose.TestMigration);
var applied = await new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage)).RunAsync(migrator, new(MigrationAction.Apply, AllowMigration: true));
Check(applied.Error == MigrationError.None, "applied exact database lineage");
await using var runtime = Connect(PostgreSqlConnectionPurpose.TestRuntime);
await using var retained = await runtime.OpenConnectionAsync();
await using var observing = await runtime.OpenConnectionAsync();
await using var appending = await runtime.OpenConnectionAsync();
var store = new PostgreSqlOrchestrationPersistence(runtime);
var workspace = Guid.NewGuid();
async Task<int> Execute(NpgsqlConnection conn, string sql)
{
    await using var cmd = new NpgsqlCommand(sql, conn);
    cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = workspace });
    return await cmd.ExecuteNonQueryAsync();
}
await Execute(observing, "INSERT INTO observability.operational_streams(workspace_id,last_sequence) VALUES($1,1)");
await Execute(observing, """
    INSERT INTO observability.operational_events(workspace_id,sequence,schema_version,kind,observed_at,persisted_at)
    VALUES($1,1,1,'job',clock_timestamp()-interval '2 hours',clock_timestamp()-interval '2 hours')
    """);
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
await using var txn = await retained.BeginTransactionAsync(timeout.Token);
var session = new PostgreSqlOrchestrationPersistence.Session(retained, txn);
Check(!await PostgreSqlOrchestrationPersistence.HoldProviderEvidenceWindowAsync(session, Guid.NewGuid(), timeout.Token),
    "an unpublished workspace stream cannot authorize handoff");
Check(await PostgreSqlOrchestrationPersistence.HoldProviderEvidenceWindowAsync(session, workspace, timeout.Token),
    "the current workspace stream is held in the delivery transaction");
var prune = store.PruneEventsAsync(DateTimeOffset.UtcNow, 128, timeout.Token);
var append = Execute(appending, "UPDATE observability.operational_streams SET last_sequence=last_sequence+1 WHERE workspace_id=$1");
while (true)
{
    await using var blocked = new NpgsqlCommand("""
        SELECT EXISTS(SELECT FROM pg_stat_activity a WHERE $1=ANY(pg_blocking_pids(a.pid)) AND a.wait_event='advisory')
           AND $1=ANY(pg_blocking_pids($2))
        """, observing);
    blocked.Parameters.Add(new NpgsqlParameter<int> { TypedValue = retained.ProcessID });
    blocked.Parameters.Add(new NpgsqlParameter<int> { TypedValue = appending.ProcessID });
    if (await blocked.ExecuteScalarAsync(timeout.Token) is true) break;
    await Task.Delay(15, timeout.Token);
}
Check(!prune.IsCompleted && !append.IsCompleted, "the real pruner and concurrent stream update both wait for the selected handoff");
await txn.CommitAsync(timeout.Token);
Check(await prune == 1 && await append == 1, "one expired row is removed and the waiting stream update completes after release");
await using var remaining = new NpgsqlCommand("SELECT count(*) FROM observability.operational_events WHERE workspace_id=$1", observing);
remaining.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = workspace });
Check(await remaining.ExecuteScalarAsync(timeout.Token) is 0L, "the next read sees no expired evidence");
Console.WriteLine($"Provider retention ordering: {checks} passed, 0 failed, 0 skipped.");
