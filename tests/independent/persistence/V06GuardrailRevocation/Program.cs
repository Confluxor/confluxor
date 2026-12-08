using Orchestrix.Persistence.PostgreSql;

if (args is not [var port] || !int.TryParse(port, out var databasePort))
    return 2;
var password = Console.ReadLine() ?? throw new InvalidOperationException("Missing disposable credential.");
var identity = PostgreSqlDeploymentIdentity.Orchestrix;
await using var source = new PostgreSqlConnectionSource(new(PostgreSqlConnectionPurpose.TestRuntime,
    PostgreSqlTlsMode.DisableOnLoopback, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = databasePort, Database = identity.Test.Database,
    Username = identity.Test.Runtime, RequireDecisionRetention = true
}, password);
var store = new PostgreSqlOrchestrationPersistence(source);
var workspace = Guid.NewGuid();
var owner = Guid.NewGuid();
const string rule = "isolated-diagnostic", operation = "read-fixture-marker", binding = "88426c2b67081241315f736c20b6da5185e03384e55f34842db2726037df95e47";

Task<GuardrailDecision> Decide(GuardrailRequestKind kind, Guid grant = default, Guid actor = default,
    Guid scope = default, int version = 1) =>
    store.RecordGuardrailRequestAsync(new(kind, scope == Guid.Empty ? workspace : scope,
        actor == Guid.Empty ? owner : actor, rule, operation, version,
        kind is GuardrailRequestKind.Activate or GuardrailRequestKind.Revoke ? grant : Guid.NewGuid(),
        grant, binding, 120), CancellationToken.None);

var preview = await Decide(GuardrailRequestKind.Preview);
var stalePreview = await Decide(GuardrailRequestKind.Preview);
Require(preview.Allowed && stalePreview.Allowed, "Two previews");
var active = await Decide(GuardrailRequestKind.Activate, preview.Grant);
Require(active.Allowed && active.Grant != preview.Grant, "Exact activation");
Require((await Decide(GuardrailRequestKind.Use, active.Grant)).Allowed, "Active use");
Require(!(await Decide(GuardrailRequestKind.Revoke, active.Grant, actor: Guid.NewGuid())).Allowed, "Wrong actor");
Require(!(await Decide(GuardrailRequestKind.Revoke, active.Grant, scope: Guid.NewGuid())).Allowed, "Wrong workspace");
Require(!(await Decide(GuardrailRequestKind.Revoke, active.Grant, version: 2)).Allowed, "Wrong policy version");
var revocations = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Decide(GuardrailRequestKind.Revoke, active.Grant)));
Require(revocations.Count(decision => decision.Allowed) == 1, "One concurrent revocation");
Require(!(await Decide(GuardrailRequestKind.Use, active.Grant)).Allowed, "Revoked use");
Require(!(await Decide(GuardrailRequestKind.Activate, stalePreview.Grant)).Allowed, "Pre-restoration preview");
var fresh = await Decide(GuardrailRequestKind.Preview);
var replacement = await Decide(GuardrailRequestKind.Activate, fresh.Grant);
Require(replacement.Allowed && replacement.Grant != active.Grant, "Fresh authority");
Require((await Decide(GuardrailRequestKind.Use, replacement.Grant)).Allowed, "Replacement use");
Console.WriteLine("PASS exact early restoration");
return 0;

static void Require(bool value, string contract)
{
    if (!value) throw new InvalidOperationException(contract);
}
