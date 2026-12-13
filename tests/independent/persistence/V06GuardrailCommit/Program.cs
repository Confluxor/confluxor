using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;

if (args is ["migrate", var migrationLineage, var migrationPortValue] &&
    migrationLineage is "legacy" or "portable" &&
    int.TryParse(migrationPortValue, out var migrationPort) && migrationPort is >= 1024 and <= 65535)
{
    var migrationPassword = Console.ReadLine();
    if (string.IsNullOrEmpty(migrationPassword))
        return 2;
    using var migrationDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    var migrationIdentity = migrationLineage == "legacy" ? PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
    var catalogLineage = migrationLineage == "legacy" ? PostgreSqlMigrationLineage.Legacy : PostgreSqlMigrationLineage.PortableV1;
    await using var source = new PostgreSqlConnectionSource(new(PostgreSqlConnectionPurpose.TestMigration,
        PostgreSqlTlsMode.DisableOnLoopback, migrationIdentity, catalogLineage)
    {
        Host = "127.0.0.1", Port = migrationPort, Database = migrationIdentity.Test.Database,
        Username = migrationIdentity.Test.Migrator,
    }, migrationPassword);
    var catalog = MigrationCatalog.LoadEmbedded(catalogLineage);
    var result = await new MigrationRunner(catalog)
        .RunAsync(source, new(MigrationAction.Apply, AllowMigration: true), migrationDeadline.Token);
    Need(result.Error == MigrationError.None && catalog.Migrations.Length >= 40 &&
        result.Committed.Select(entry => (entry.Id, entry.Checksum))
            .SequenceEqual(catalog.Migrations.Select(entry => (entry.Id, entry.Checksum))),
        "Expected the complete ordered fixture lineage.");
    Console.WriteLine("guardrail fixture migrated all catalog entries");
    return 0;
}

if (args is not [var phase, var lineage, var directValue, var proxyValue, var workspaceValue, var actorValue] ||
    phase is not ("activate" or "use" or "restore") || lineage is not ("legacy" or "portable") ||
    !int.TryParse(directValue, out var directPort) || directPort is < 1024 or > 65535 ||
    !int.TryParse(proxyValue, out var proxyPort) || proxyPort is < 1024 or > 65535 || directPort == proxyPort ||
    !Guid.TryParseExact(workspaceValue, "D", out var workspace) || workspace == Guid.Empty ||
    !Guid.TryParseExact(actorValue, "D", out var actor) || actor == Guid.Empty)
    return 2;

var password = Console.ReadLine();
if (string.IsNullOrEmpty(password))
    return 2;

var legacy = lineage == "legacy";
var identity = legacy ? PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
const string binding = "88426c2b67081241315f736c20b6da5185e03384e55f34842db2726037df95e4";
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var token = deadline.Token;

GuardrailRequest Request(GuardrailRequestKind kind, Guid request, Guid grant = default) =>
    new(kind, workspace, actor, "isolated-diagnostic", "read-fixture-marker", 1, request, grant, binding, 180);

// Existing portable-test-loopback fixture only. Neither the driver nor the
// relay accepts a host, production purpose, credential file, or non-loopback URI.
PostgreSqlConnectionSource Connect(int port) => new(new(PostgreSqlConnectionPurpose.TestRuntime,
    PostgreSqlTlsMode.DisableOnLoopback, identity, legacy ? PostgreSqlMigrationLineage.Legacy : PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, Database = identity.Test.Database,
    Username = identity.Test.Runtime, RequireDecisionRetention = !legacy,
}, password);

await using var direct = Connect(directPort);
var store = new PostgreSqlOrchestrationPersistence(direct);
var preview = await store.RecordGuardrailRequestAsync(Request(GuardrailRequestKind.Preview, Guid.NewGuid()), token);
Need(preview is { Allowed: true } && preview.Grant != Guid.Empty, "Control preview was not acknowledged.");

var active = Guid.Empty;
GuardrailRequest operation;
if (phase == "activate")
{
    operation = Request(GuardrailRequestKind.Activate, preview.Grant, preview.Grant);
}
else
{
    var activation = await store.RecordGuardrailRequestAsync(Request(GuardrailRequestKind.Activate, preview.Grant, preview.Grant), token);
    Need(activation is { Allowed: true } && activation.Grant != Guid.Empty &&
        activation.Grant != preview.Grant, "Control activation was not acknowledged.");
    active = activation.Grant;
    operation = phase == "use" ? Request(GuardrailRequestKind.Use, Guid.NewGuid(), active)
        : Request(GuardrailRequestKind.Revoke, active, active);
}

await using (var exposed = Connect(proxyPort))
{
    var interrupted = new PostgreSqlOrchestrationPersistence(exposed);
    try
    {
        await interrupted.RecordGuardrailRequestAsync(operation, token);
        throw new InvalidOperationException("A guardrail decision returned after an unacknowledged commit.");
    }
    catch (PostgreSqlPersistenceException error) when (error.CommitMayHaveSucceeded && !error.IsTransient)
    {
        // No success object or retry permission can be derived from uncertainty.
    }
}

await using var fresh = Connect(directPort);
var after = new PostgreSqlOrchestrationPersistence(fresh);
var replay = await after.RecordGuardrailRequestAsync(operation, token);
Need(replay is { Allowed: false } && replay.Grant == Guid.Empty, "An exact replay reissued guardrail authority.");
if (phase == "restore")
{
    var use = await after.RecordGuardrailRequestAsync(Request(GuardrailRequestKind.Use, Guid.NewGuid(), active), token);
    Need(use is { Allowed: false } && use.Grant == Guid.Empty, "An unacknowledged restoration failed to revoke the grant.");
}
Console.WriteLine("guardrail commit interruption refused authority and exact replay");
return 0;

static void Need(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}
