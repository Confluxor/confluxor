using System.Collections.Immutable;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;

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

        await CheckSubscriptionOverridesAsync(store, reopened, foreign, owner, delegated, deployment, revision, grant, check);
    }

    private static async Task CheckSubscriptionOverridesAsync(PostgreSqlOrchestrationPersistence store,
        PostgreSqlOrchestrationPersistence reopened, Guid workspace, Guid owner, Guid withdrawn, Guid deployment,
        string revision, string grant, Action<bool, string> check)
    {
        var operation = Guid.NewGuid();
        var ceiling = new WorkspaceSubscriptionInputLimit("primary", 2000, 16384);
        var tighter = new WorkspaceSubscriptionInputLimit("primary", 1200, 7000);
        var initial = new WorkspaceProviderChange(operation, 0, revision, ["primary", "alternate"])
        {
            PreserveProviderEligibility = true,
            InstallationSubscriptionInputCeilings = [ceiling],
            SubscriptionInputLimitOverrides = [tighter]
        };
        Task<WorkspaceProviderPolicyResult> Submit(WorkspaceProviderChange change, Guid actor) =>
            store.SetWorkspaceProviderPolicyAsync(workspace, actor, deployment, grant, revision, ["primary", "alternate"],
                change, () => true, default);
        check((await Submit(initial, withdrawn)).Status == 404, "subscription override preserves workspace administration checks");
        check((await Submit(initial with { SubscriptionInputLimitOverrides = [tighter with { MaximumWords = 2001 }] }, owner)).Status == 422 &&
            (await Submit(initial with { SubscriptionInputLimitOverrides = [tighter with { Provider = "alternate" }] }, owner)).Status == 422,
            "subscription override cannot raise a ceiling or target a route without subscription limits");
        var admin = new SubscriptionInputLimitChange(Guid.NewGuid(), 0, "primary", new(1000, 7600));
        check(await store.ChangeSubscriptionInputLimitsAsync(deployment, owner, grant, admin, () => true, default) == 200 &&
            (await Submit(initial, owner)).Status == 422 &&
            await store.ChangeSubscriptionInputLimitsAsync(deployment, owner, grant,
                admin with { Operation = Guid.NewGuid(), ExpectedRevision = 1, Limits = ceiling.Limits }, () => true, default) == 200,
            "stored installation ceiling is checked within the workspace mutation despite a stale baseline");
        var first = await Submit(initial, owner);
        var persisted = await reopened.ReadWorkspaceProviderPolicyAsync(workspace, owner, () => true, default);
        check(first is { Status: 200, Policy.InheritsProviderEligibility: true } &&
            persisted.Policy is { Revision: 1, InheritsProviderEligibility: true, AllowedProviderRefs.IsEmpty: true } policy &&
            policy.SubscriptionInputLimitOverrides.SequenceEqual([tighter]),
            "first override persists on a fresh connection while provider eligibility stays inherited");
        var clear = await Submit(initial with { Operation = Guid.NewGuid(), ExpectedRevision = 1, SubscriptionInputLimitOverrides = [] }, owner);
        var replay = await Submit(initial, owner);
        check(clear is { Status: 200, Policy.InheritsProviderEligibility: true, Policy.SubscriptionInputLimitOverrides.IsEmpty: true } &&
            replay.Policy?.SubscriptionInputLimitOverrides.SequenceEqual([tighter]) == true &&
            (await Submit(initial with { SubscriptionInputLimitOverrides = [] }, owner)).Status == 409,
            "override clear follows revision order and replay compares the original explicit override");
    }
}
