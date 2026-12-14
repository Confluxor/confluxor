using System.Security.Cryptography;
using System.Text.Json;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

// Compiled against the pinned V05 product and its extracted RehearsalJson context.
if (args is not [var portText, var root] || !int.TryParse(portText, out var port) ||
    port is < 1024 or > 65535 || !Console.IsInputRedirected || JsonSerializer.IsReflectionEnabledByDefault)
    throw new InvalidOperationException("Historical capture requires its pinned serializer and disposable loopback source.");
var password = Console.ReadLine() ?? throw new InvalidOperationException("Missing synthetic fixture credential.");
var identity = new PostgreSqlDeploymentIdentity(
    new("t07_unused", "t07_unused_owner", "t07_unused_migrator", "t07_unused_runtime"),
    new("t07_pilot_test", "t07_pilot_owner", "t07_pilot_migrator", "t07_pilot_runtime"));
var options = new PostgreSqlConnectionOptions(PostgreSqlConnectionPurpose.TestRuntime, PostgreSqlTlsMode.DisableOnLoopback,
    identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, Database = identity.Test.Database, Username = identity.Test.Runtime
};
await using var source = new PostgreSqlConnectionSource(options, password);
var store = new PostgreSqlOrchestrationPersistence(source);
var now = DateTimeOffset.Parse(File.ReadAllText(Path.Combine(root, "anchor.txt")));
var snapshot = await store.ReadAsync();
var bytes = JsonSerializer.SerializeToUtf8Bytes(new SchedulingTransaction(snapshot, now).Snapshot,
    RehearsalJson.Default.SchedulingSnapshot);
if (Convert.ToHexString(SHA256.HashData(bytes)) != File.ReadAllText(Path.Combine(root, "completed.sha256")))
    throw new InvalidDataException("Historical source does not match the prior completion fingerprint.");
using var output = new FileStream(Path.Combine(root, "archive-evidence", "source-legacy.json"), new FileStreamOptions
{
    Mode = FileMode.CreateNew, Access = FileAccess.Write,
    UnixCreateMode = OperatingSystem.IsWindows() ? null : UnixFileMode.UserRead | UnixFileMode.UserWrite
});
output.Write(bytes);
output.Flush(flushToDisk: true);
Console.WriteLine("PASS capture-historical-fingerprint");
