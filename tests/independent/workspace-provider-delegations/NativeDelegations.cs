using Npgsql;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

internal static class NativeDelegations
{
    internal static async Task Run(string chain, int port)
    {
        if (port is < 1024 or > 65535 || !Console.IsInputRedirected)
            throw new ArgumentException("Only an isolated loopback test database and synthetic stdin password are supported.");
        var lineage = chain switch
        {
            "legacy" => PostgreSqlMigrationLineage.Legacy,
            "portable" => PostgreSqlMigrationLineage.PortableV1,
            _ => throw new ArgumentException("Unknown database lineage.")
        };
        var identity = lineage == PostgreSqlMigrationLineage.Legacy
            ? PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
        var password = Console.ReadLine() ?? throw new InvalidDataException();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = timeout.Token;

        PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) => new(new PostgreSqlConnectionOptions(purpose,
            PostgreSqlTlsMode.DisableOnLoopback, identity, lineage)
        {
            Host = "127.0.0.1", Port = port, Database = identity.Test.Database,
            Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime
        }, password);

        await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration))
        {
            var result = await new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage))
                .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
            Check(result.Error == MigrationError.None, "disposable protected catalog applies both-lineage migration sequences");
        }

        await using var connection = Connect(PostgreSqlConnectionPurpose.TestRuntime);
        var store = new PostgreSqlOrchestrationPersistence(connection);
        var workspace = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var recipient = Guid.NewGuid();
        var deployment = Guid.NewGuid();
        var activation = Guid.NewGuid();
        var revision = new string('a', 64);
        var policy = await store.TransactAsync(tx => tx.BootstrapWorkspace(workspace, actor), token);
        Check(policy == SchedulingStatus.Applied, "canonical first Administrator");
        await store.TransactAsync(tx => tx.ChangeMembership(workspace, actor, recipient, 0, MembershipChange.Invite), token);
        await store.TransactAsync(tx => tx.ChangeMembership(workspace, recipient, recipient, 1, MembershipChange.Accept), token);

        var cmd = new WorkspaceProviderDelegationRequest(Guid.NewGuid(), 0, revision, true, null);
        var pair = await Task.WhenAll(Change(cmd), Change(cmd));
        var admitted = pair.Single(item => item.Status == 201).Grant!;
        Check(pair.Single(item => item.Status == 200).Grant == admitted, "competing native exact commands append a single grant");
        var fresh = new PostgreSqlOrchestrationPersistence(connection);
        Check((await fresh.ReadDelegatedProviderPolicyAsync(workspace, recipient, _ => true, token))?.Grant == admitted &&
            await fresh.ReadDelegatedProviderPolicyAsync(workspace, Guid.NewGuid(), _ => true, token) is null,
            "fresh store grants only the exact canonical recipient");
        Check((await Change(cmd with { ExpectedRevision = 1 })).Status == 409,
            "mismatched replays cannot overwrite committed authority");
        var elapsedExpiry = cmd with { Operation = Guid.NewGuid(), ExpectedRevision = 1, ExpiresAt = DateTimeOffset.UnixEpoch };
        Check((await Change(elapsedExpiry)).Status == 422, "native database clock rejects already expired active grants");

        var beforeWithdrawal = await fresh.ReadDelegatedProviderPolicyAsync(workspace, recipient, _ => true, token);
        var revoke = cmd with { Operation = Guid.NewGuid(), ExpectedRevision = 1, Active = false };
        var checks = 0;
        Check((await Change(revoke, () => ++checks < 3)).Status == 404 &&
            (await fresh.ReadDelegatedProviderPolicyAsync(workspace, recipient, _ => true, token)) == beforeWithdrawal,
            "outer authority withdrawal before commit rolls back the staged decision and grant revision");
        Check((await Change(revoke)).Status == 201, "authorized withdrawal appends a new revision");
        var entered = false;
        var delivery = await fresh.DeliverWorkspaceResponseAsync(recipient, new WorkspaceProjection.DelegatedProviderRead(admitted, 0),
            new byte[] { 1 }, () => true, _ => { entered = true; return Task.CompletedTask; }, token);
        Check(delivery == SchedulingStatus.Denied && !entered, "native response gate refuses stale pre-withdrawal projection bytes");
        var renewed = await Change(cmd with { Operation = Guid.NewGuid(), ExpectedRevision = 2 });
        Check(renewed.Status == 201, "authorized admin reissues after an explicit withdrawal");
        await store.TransactAsync(tx => tx.ChangeMembership(workspace, actor, recipient, 2, MembershipChange.Disable), token);
        Check(await fresh.ReadDelegatedProviderPolicyAsync(workspace, recipient, _ => true, token) is null,
            "canonical member withdrawal denies previously issued read");
        await using var auditConnection = await connection.OpenConnectionAsync(token);
        await using var audit = new NpgsqlCommand("""
            SELECT EXISTS(SELECT FROM observability.operational_events
                WHERE kind='security-decision' AND governance->>'workspace'=$1 AND governance->>'request'=$2
                    AND governance->>'actor'=$3 AND governance->>'recipient'=$4
                    AND (governance->>'outcome')::int=$5)
            """, auditConnection);
        audit.Parameters.AddWithValue(workspace.ToString("D"));
        audit.Parameters.AddWithValue(cmd.Operation.ToString("D"));
        audit.Parameters.AddWithValue(actor.ToString("D"));
        audit.Parameters.AddWithValue(recipient.ToString("D"));
        audit.Parameters.AddWithValue((int)GovernanceOutcome.Changed);
        Check(await audit.ExecuteScalarAsync(token) is true, "native journal binds the exact mutation and Administrator");

        await NativeScopedWorkspace.Run(connection, Check, token);

        Task<WorkspaceProviderDelegationOutcome> Change(WorkspaceProviderDelegationRequest input, Func<bool>? current = null) =>
            store.ChangeProviderDelegationAsync(deployment, workspace, actor, recipient, activation, revision, null,
                input, current ?? (() => true), token);
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidDataException(label);
        Console.WriteLine("PASS " + label);
    }
}
