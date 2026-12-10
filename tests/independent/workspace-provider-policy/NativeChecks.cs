using System.Collections.Immutable;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

internal static class NativeChecks
{
    internal static async Task RunAsync(string chain, int port, Action<bool, string> check)
    {
        if (port is < 1024 or > 65535 || !Console.IsInputRedirected)
            throw new ArgumentException("Isolated test fixture port and synthetic password required.");
        var lineage = chain switch
        {
            "legacy" => PostgreSqlMigrationLineage.Legacy,
            "portable" => PostgreSqlMigrationLineage.PortableV1,
            _ => throw new ArgumentException("Unsupported test lineage.")
        };
        var identity = lineage == PostgreSqlMigrationLineage.Legacy ?
            PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
        var password = Console.ReadLine() ?? throw new InvalidDataException("Missing synthetic password.");
        PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) =>
            new(new PostgreSqlConnectionOptions(purpose, PostgreSqlTlsMode.DisableOnLoopback, identity, lineage)
            {
                Host = "127.0.0.1", Port = port, Database = identity.Test.Database,
                Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime
            }, password);

        await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration))
        {
            var answer = await new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage))
                .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
            check(answer.Error == MigrationError.None, "isolated native migration applied");
        }
        await using var connection = Connect(PostgreSqlConnectionPurpose.TestRuntime);
        var store = new PostgreSqlOrchestrationPersistence(connection);
        var workspace = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var delegated = Guid.NewGuid();
        var deployment = Guid.NewGuid();
        var revision = new string('a', 64);
        var grant = new string('b', 64);
        await store.TransactAsync(tx =>
        {
            tx.BootstrapWorkspace(workspace, owner);
            tx.BootstrapWorkspace(foreign, owner);
            tx.ChangeMembership(workspace, owner, delegated, 0, MembershipChange.Invite);
            tx.ChangeMembership(workspace, delegated, delegated, 1, MembershipChange.Accept);
            return tx.ChangeMembership(workspace, owner, delegated, 2, MembershipChange.ChangeRole, WorkspaceRole.Administrator);
        });
        Task<WorkspaceProviderPolicyResult> Set(Guid op, long expected, ImmutableArray<string> allowed,
            Func<bool>? current = null, string? baseline = null) =>
            store.SetWorkspaceProviderPolicyAsync(workspace, delegated, deployment, grant, revision, ["primary", "alternate"],
                new(op, expected, baseline ?? revision, allowed), current ?? (() => true), default);
        Task<WorkspaceProviderPolicyResult> Read(PostgreSqlOrchestrationPersistence storage, Guid scope, Guid actor) =>
            storage.ReadWorkspaceProviderPolicyAsync(scope, actor, () => true, default);
        check(await Read(store, workspace, delegated) is { Status: 200, Policy: null },
            "no revision inherits the installation provider envelope");
        check((await Set(Guid.NewGuid(), 0, ["unknown"])).Status == 422 &&
            (await Set(Guid.NewGuid(), 0, ["primary"], baseline: new string('c', 64))).Status == 409,
            "uninstalled provider and stale installation digest rejected");
        var operation = Guid.NewGuid();
        var receipt = await Set(operation, 0, ["primary"]);
        check(receipt is { Status: 200, Policy.Revision: 1 } && (await Set(operation, 0, [])).Status == 409,
            "first mutation commits one immutable revision and conflicting UUID reuse is rejected");
        var winners = await Task.WhenAll(Set(Guid.NewGuid(), 1, ["alternate"]), Set(Guid.NewGuid(), 1, []));
        check(winners.Select(answer => answer.Status).Order().SequenceEqual([200, 409]), "one winner at concurrent workspace CAS");
        var replay = await Set(operation, 0, ["primary"]);
        check(replay is { Status: 200, Policy.Revision: 1 } && replay.Policy.Operation == operation &&
            replay.Policy.AllowedProviderRefs.SequenceEqual(["primary"]), "exact retry returns prior receipt after another revision");
        var assertions = 0;
        var refusedProviderOperation = Guid.NewGuid();
        check((await Set(refusedProviderOperation, 2, ["primary"], () => ++assertions == 1)).Status == 404 &&
            (await Read(store, workspace, delegated)).Policy?.Revision == 2, "effect-time identity withdrawal rolls back the appended revision");
        await NativeGovernanceChecks.RunAsync(store, identity.Test, port, password, workspace, owner, delegated,
            deployment, revision, grant, refusedProviderOperation, check);
        await using var newConnection = Connect(PostgreSqlConnectionPurpose.TestRuntime);
        var reopened = new PostgreSqlOrchestrationPersistence(newConnection);
        check(await Read(reopened, workspace, delegated) is { Status: 200, Policy.Revision: 2 } &&
            await Read(reopened, foreign, owner) is { Status: 200, Policy: null }, "fresh database checkout sees the acknowledged scope only");
        await store.TransactAsync(tx => tx.ChangeMembership(workspace, owner, delegated, 3, MembershipChange.Disable));
        check((await Set(operation, 0, ["primary"])).Status == 404 && (await Read(reopened, workspace, delegated)).Status == 404,
            "membership withdrawal denies mutation replay and disclosure");
    }
}
