using Npgsql;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

if (args is not ["--disposable-test-cluster", var portText] ||
    !int.TryParse(portText, out var port) || port is < 1024 or > 65535)
    return 2;
var password = Console.ReadLine() ?? throw new InvalidOperationException("Missing fixture credential.");

foreach (var lineage in new[] { PostgreSqlMigrationLineage.Legacy, PostgreSqlMigrationLineage.PortableV1 })
{
    var identity = lineage == PostgreSqlMigrationLineage.PortableV1
        ? PostgreSqlDeploymentIdentity.Orchestrix : PostgreSqlDeploymentIdentity.Legacy;
    var roles = identity.Test;
    PostgreSqlConnectionOptions Options(PostgreSqlConnectionPurpose purpose, string login) =>
        new(purpose, PostgreSqlTlsMode.DisableOnLoopback, identity, lineage)
        {
            Database = roles.Database, Host = "127.0.0.1", Port = port, Username = login
        };

    var catalog = MigrationCatalog.LoadEmbedded(lineage);
    await using var migration = new PostgreSqlConnectionSource(
        Options(PostgreSqlConnectionPurpose.TestMigration, roles.Migrator), password);
    var migrated = await new MigrationRunner(catalog).RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
    if (migrated.Error != MigrationError.None ||
        !migrated.Committed.Select(row => row.Id).SequenceEqual(
            Enumerable.Range(lineage == PostgreSqlMigrationLineage.PortableV1 ? 1001 : 1, 16).Select(i => (long)i)))
        throw new InvalidOperationException("Fixture did not reach the required migration boundary.");

    await using var pool = new PostgreSqlConnectionSource(
        Options(PostgreSqlConnectionPurpose.TestRuntime, roles.Runtime) with { MaxPoolSize = 2 }, password);
    async Task<int[]> CheckPair()
    {
        var opens = await Task.WhenAll(pool.OpenConnectionAsync().AsTask(), pool.OpenConnectionAsync().AsTask());
        await using var first = opens[0];
        await using var second = opens[1];
        if (first.ProcessID == second.ProcessID || opens.Any(c => c.Database != roles.Database || c.UserName != roles.Runtime))
            throw new InvalidOperationException("Concurrent runtime identity mismatch.");
        return opens.Select(c => c.ProcessID).Order().ToArray();
    }

    var original = await CheckPair();
    var reused = await CheckPair();
    if (!original.SequenceEqual(reused))
        throw new InvalidOperationException("Fixture did not exercise reuse of both physical connectors.");

    if (lineage == PostgreSqlMigrationLineage.PortableV1)
    {
        var ownerSettings = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = port, Database = roles.Database, Username = roles.Migrator,
            Password = password, Pooling = false, SslMode = SslMode.Disable, RequireAuth = "ScramSHA256"
        };
        await using var admin = new NpgsqlConnection(ownerSettings.ConnectionString);
        await admin.OpenAsync();
        async Task Execute(string sql)
        {
            using var cmd = new NpgsqlCommand(sql, admin);
            await cmd.ExecuteNonQueryAsync();
        }
        // Role identifiers are fixed test-role names. Every change runs on the disposable test database.
        await Execute("SET ROLE " + roles.Owner);
        foreach (var (apply, restore) in new[] {
            ("GRANT UPDATE ON observability.operational_events TO " + roles.Runtime,
             "REVOKE UPDATE ON observability.operational_events FROM " + roles.Runtime),
            ("ALTER INDEX orchestration.clarification_fallback_from RENAME TO fixture_saved_index",
             "ALTER INDEX orchestration.fixture_saved_index RENAME TO clarification_fallback_from"),
            ("ALTER TABLE observability.operational_events RENAME CONSTRAINT operational_security_decision TO fixture_saved_check",
             "ALTER TABLE observability.operational_events RENAME CONSTRAINT fixture_saved_check TO operational_security_decision") })
        {
            await Execute(apply);
            try
            {
                async Task Reject()
                {
                    try { await using var unexpected = await pool.OpenConnectionAsync(); }
                    catch (InvalidOperationException error) when (error.Message == "The portable PostgreSQL runtime boundary could not be verified.") { return; }
                    throw new InvalidOperationException("Runtime accepted committed catalog drift.");
                }
                await Task.WhenAll(Reject(), Reject());
            }
            finally { await Execute(restore); }
            await CheckPair();
        }
    }
}
Console.WriteLine("V05 concurrent checkouts verified both lineages and rejected committed portable catalog drift.");
return 0;
