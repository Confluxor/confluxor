using System.Text.Json;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

if (args.Length != 3 || !int.TryParse(args[2], out var port) || port is < 1024 or > 65535)
    return 2;

var (lineage, identity) = args[0] switch
{
    "legacy" => (PostgreSqlMigrationLineage.Legacy, PostgreSqlDeploymentIdentity.Legacy),
    "portable" => (PostgreSqlMigrationLineage.PortableV1, PostgreSqlDeploymentIdentity.Orchestrix),
    _ => throw new ArgumentException("Unknown fixture lineage.")
};
var password = Console.ReadLine() ?? throw new InvalidOperationException("Missing synthetic credential.");
var purpose = args[1] == "runtime" ? PostgreSqlConnectionPurpose.TestRuntime : PostgreSqlConnectionPurpose.TestMigration;
var options = new PostgreSqlConnectionOptions(purpose, PostgreSqlTlsMode.DisableOnLoopback, identity, lineage)
{
    Host = "127.0.0.1",
    Port = port,
    Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime
};
await using var source = new PostgreSqlConnectionSource(options, password);
if (purpose == PostgreSqlConnectionPurpose.TestRuntime)
{
    await using var connection = await source.OpenConnectionAsync();
    Console.WriteLine(JsonSerializer.Serialize(new { Runtime = connection.UserName == identity.Test.Runtime }));
    return 0;
}

var action = args[1] switch
{
    "plan" => MigrationAction.Plan,
    "apply" => MigrationAction.Apply,
    "validate" => MigrationAction.Validate,
    _ => throw new ArgumentException("Unknown fixture action.")
};
var runner = new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage));
var result = await runner.RunAsync(source, new(action, AllowMigration: action == MigrationAction.Apply));
Console.WriteLine(JsonSerializer.Serialize(new
{
    Error = result.Error.ToString(),
    result.FailedMigrationId,
    result.CleanupUncertain,
    Applied = result.Plan?.Applied.Select(row => row.Id),
    Pending = result.Plan?.Pending.Select(row => row.Id),
    Committed = result.Committed.Select(row => row.Id)
}));
return 0;
