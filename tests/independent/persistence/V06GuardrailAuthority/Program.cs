using System.Security.Cryptography;
using System.Text.Json;
using Orchestrix.Persistence.PostgreSql;

if (args is not [var phase, var lineage, var port, var stateFile] ||
    !int.TryParse(port, out var databasePort) || lineage is not ("legacy" or "portable") ||
    phase is not ("restore" or "restart" or "journal-refusal" or "expiry"))
    return 2;
var password = Console.ReadLine() ?? throw new InvalidOperationException("fixture-credential-missing");
var legacy = lineage == "legacy";
var identity = legacy ? PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
await using var connection = new PostgreSqlConnectionSource(new(PostgreSqlConnectionPurpose.TestRuntime,
    PostgreSqlTlsMode.DisableOnLoopback, identity, legacy ? PostgreSqlMigrationLineage.Legacy : PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = databasePort, Database = identity.Test.Database,
    Username = identity.Test.Runtime, RequireDecisionRetention = !legacy
}, password);
var store = new PostgreSqlOrchestrationPersistence(connection);
var current = phase == "restore" ? new FixtureState(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, Guid.Empty, Guid.Empty) :
    JsonSerializer.Deserialize<FixtureState>(await File.ReadAllTextAsync(stateFile))!;
const string rule = "isolated-diagnostic", operation = "read-fixture-marker";
var binding = Convert.ToHexStringLower(SHA256.HashData("orchestrix-isolated-diagnostic"u8));

Task<GuardrailDecision> Decide(GuardrailRequestKind kind, Guid grant = default, Guid? request = null,
    Guid? actor = null, Guid? workspace = null, int version = 1, string resource = operation,
    string? proof = null, int seconds = 120, CancellationToken token = default) =>
    store.RecordGuardrailRequestAsync(new(kind, workspace ?? current.Workspace, actor ?? current.Owner,
        rule, resource, version, request ?? (kind is GuardrailRequestKind.Activate or GuardrailRequestKind.Revoke
            ? grant : Guid.NewGuid()), grant, proof ?? binding, seconds), token);

try
{
    switch (phase)
    {
        case "restore":
        {
            var preview = await Decide(GuardrailRequestKind.Preview);
            var stale = await Decide(GuardrailRequestKind.Preview);
            var active = await Decide(GuardrailRequestKind.Activate, preview.Grant);
            Check(preview.Allowed && stale.Allowed && active.Allowed && active.Grant != preview.Grant, "exact-grant");
            Check((await Decide(GuardrailRequestKind.Use, active.Grant)).Allowed, "active-use");
            Check(!(await Decide(GuardrailRequestKind.Revoke, active.Grant, actor: Guid.NewGuid())).Allowed, "actor");
            Check(!(await Decide(GuardrailRequestKind.Revoke, active.Grant, workspace: Guid.NewGuid())).Allowed, "workspace");
            Check(!(await Decide(GuardrailRequestKind.Revoke, active.Grant, version: 2)).Allowed, "policy-version");
            Check(!(await Decide(GuardrailRequestKind.Revoke, active.Grant, resource: "another-operation")).Allowed, "operation");
            Check(!(await Decide(GuardrailRequestKind.Revoke, active.Grant, proof: new string('b', 64))).Allowed, "binding");
            var decisions = await Task.WhenAll(Enumerable.Range(0, 4)
                .Select(_ => Decide(GuardrailRequestKind.Revoke, active.Grant)));
            Check(decisions.Count(decision => decision.Allowed) == 1, "one-restoration");
            Check(!(await Decide(GuardrailRequestKind.Use, active.Grant)).Allowed, "restored-use-denied");
            Check(!(await Decide(GuardrailRequestKind.Activate, stale.Grant)).Allowed, "pre-restoration-preview-denied");
            using var stopped = new CancellationTokenSource();
            stopped.Cancel();
            try
            {
                await Decide(GuardrailRequestKind.Preview, token: stopped.Token);
                Check(false, "cancelled-request-returned");
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("guardrail-native invariant=cancel-before-transaction category=cancelled commit=not-attempted");
            }
            var fresh = await Decide(GuardrailRequestKind.Preview);
            var replacement = await Decide(GuardrailRequestKind.Activate, fresh.Grant);
            Check(replacement.Allowed && replacement.Grant != active.Grant, "fresh-exact-grant");
            await File.WriteAllTextAsync(stateFile, JsonSerializer.Serialize(current with
            {
                Restored = active.Grant, Stale = stale.Grant, Replacement = replacement.Grant
            }));
            break;
        }
        case "restart":
            Check(!(await Decide(GuardrailRequestKind.Use, current.Restored)).Allowed, "restart-restored-use-denied");
            Check(!(await Decide(GuardrailRequestKind.Revoke, current.Restored)).Allowed, "restart-replay-denied");
            Check(!(await Decide(GuardrailRequestKind.Activate, current.Stale)).Allowed, "restart-stale-preview-denied");
            Check((await Decide(GuardrailRequestKind.Use, current.Replacement)).Allowed, "restart-replacement-allowed");
            break;
        case "journal-refusal":
            if (!legacy)
            {
                // Portable checkout verifies journal privileges before a guardrail transaction starts.
                try
                {
                    await using var unexpected = await connection.OpenConnectionAsync();
                    Check(false, "portable-checkout-returned");
                }
                catch (InvalidOperationException error)
                    when (error.Message == "The portable PostgreSQL runtime boundary could not be verified.")
                {
                    Console.WriteLine("guardrail-native invariant=mandatory-journal-denied category=checkout sqlstate=unreported commit=not-attempted");
                }
            }
            try
            {
                await Decide(GuardrailRequestKind.Use, current.Replacement);
                Check(false, "unacknowledged-use-returned");
            }
            catch (PostgreSqlPersistenceException error)
                when (!error.CommitMayHaveSucceeded && (legacy ? error.SqlState == "42501" : error.SqlState is null))
            {
                if (legacy)
                    Console.WriteLine("guardrail-native invariant=mandatory-journal-denied category=persistence sqlstate=42501 commit=rollback");
            }
            break;
        case "expiry":
        {
            const string cleanup = "automatic-expiry";
            var preview = await Decide(GuardrailRequestKind.Preview, resource: cleanup);
            var active = await Decide(GuardrailRequestKind.Activate, preview.Grant, resource: cleanup, seconds: 1);
            Check(active.Allowed, "automatic-expiry-activation");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            int expired;
            do
            {
                await Task.Delay(100, deadline.Token);
                expired = await store.RecordExpiredGuardrailsAsync(deadline.Token);
            } while (expired == 0);
            Check(expired == 1 && await store.RecordExpiredGuardrailsAsync(deadline.Token) == 0, "one-expiry");
            Check(!(await Decide(GuardrailRequestKind.Revoke, active.Grant, resource: cleanup)).Allowed,
                "expiry-wins-over-later-restoration");
            break;
        }
    }
    Console.WriteLine($"guardrail-native phase={phase} outcome=passed");
    return 0;
}
catch (PostgreSqlPersistenceException error)
{
    var state = error.SqlState is "23514" or "42501" or "40001" or "40P01" ? error.SqlState : "unreported";
    Console.WriteLine($"guardrail-native phase={phase} category=persistence sqlstate={state} commit=" +
        (error.CommitMayHaveSucceeded ? "uncertain" : "rollback"));
    return 1;
}
catch (Exception)
{
    Console.WriteLine($"guardrail-native phase={phase} category=invalid-state");
    return 1;
}

static void Check(bool success, string invariant)
{
    if (success) return;
    Console.WriteLine($"guardrail-native invariant={invariant} outcome=failed");
    throw new InvalidOperationException("guardrail-invariant");
}

sealed record FixtureState(Guid Workspace, Guid Owner, Guid Restored, Guid Stale, Guid Replacement);
