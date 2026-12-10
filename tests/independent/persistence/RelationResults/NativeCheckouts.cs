using Npgsql;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

internal static class NativeCheckouts
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length != 2 || args[0] != "--disposable-test-cluster" ||
            !int.TryParse(args[1], out var port) || port is < 1024 or > 65535)
            return 2;
        var password = await Console.In.ReadLineAsync() ?? throw new InvalidOperationException("Missing fixture input.");
        foreach (var lineage in new[] { PostgreSqlMigrationLineage.Legacy, PostgreSqlMigrationLineage.PortableV1 })
        {
            var identity = lineage == PostgreSqlMigrationLineage.Legacy
                ? PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
            PostgreSqlConnectionOptions Options(PostgreSqlConnectionPurpose purpose, string login) =>
                new(purpose, PostgreSqlTlsMode.DisableOnLoopback, identity, lineage)
                {
                    Host = "127.0.0.1", Port = port, Database = identity.Test.Database, Username = login
                };
            await using var migration = new PostgreSqlConnectionSource(
                Options(PostgreSqlConnectionPurpose.TestMigration, identity.Test.Migrator), password);
            var runner = new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage));
            var applied = await runner.RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
            var expected = Enumerable.Range(lineage == PostgreSqlMigrationLineage.Legacy ? 1 : 1001, 35)
                .Select(id => (long)id);
            if (applied.Error != MigrationError.None || !applied.Committed.Select(row => row.Id).SequenceEqual(expected))
                throw new InvalidOperationException("Fixture migration failed.");

            await using var source = new PostgreSqlConnectionSource(
                Options(PostgreSqlConnectionPurpose.TestRuntime, identity.Test.Runtime), password);
            async Task VerifyConcurrentCheckouts()
            {
                var first = source.OpenConnectionAsync().AsTask();
                var second = source.OpenConnectionAsync().AsTask();
                await Task.WhenAll(first, second);
                await using var left = await first;
                await using var right = await second;
                if (left.ProcessID == right.ProcessID || left.UserName != identity.Test.Runtime ||
                    right.Database != identity.Test.Database)
                    throw new InvalidOperationException("Expected two independently verified runtime sessions.");
            }
            await VerifyConcurrentCheckouts();
            if (lineage == PostgreSqlMigrationLineage.Legacy) continue;

            // Exercise another checkout of the SAME pool after a committed ACL change.
            // Both role names come exclusively from the fixed disposable identity above.
            var settings = new NpgsqlConnectionStringBuilder
            {
                Host = "127.0.0.1", Port = port, Database = identity.Test.Database,
                Username = identity.Test.Migrator, Password = password,
                Pooling = false, SslMode = SslMode.Disable, RequireAuth = "ScramSHA256"
            };
            await using var ownerConnection = new NpgsqlConnection(settings.ConnectionString);
            await ownerConnection.OpenAsync();
            using var admin = ownerConnection.CreateCommand();
            admin.CommandText = "SET ROLE " + identity.Test.Owner;
            await admin.ExecuteNonQueryAsync();
            admin.CommandText = "GRANT UPDATE ON observability.operational_events TO " + identity.Test.Runtime;
            await admin.ExecuteNonQueryAsync();
            try
            {
                bool denied = false;
                try
                {
                    await using var unexpected = await source.OpenConnectionAsync();
                }
                catch (InvalidOperationException error) when (
                    error.Message == "The portable PostgreSQL runtime boundary could not be verified.")
                {
                    denied = true;
                }
                if (!denied)
                    throw new InvalidOperationException("A pooled checkout accepted privilege drift.");
            }
            finally
            {
                admin.CommandText = "REVOKE UPDATE ON observability.operational_events FROM " + identity.Test.Runtime;
                await admin.ExecuteNonQueryAsync();
            }
            await VerifyConcurrentCheckouts();
        }
        Console.WriteLine("Both lineages accepted concurrent checkouts. Portable pool rejected drift and recovered.");
        return 0;
    }
}
