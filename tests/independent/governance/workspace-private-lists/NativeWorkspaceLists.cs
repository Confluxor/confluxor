using Npgsql;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

internal static class NativeWorkspaceLists
{
    internal static async Task Run(string chain, int port)
    {
        if (port is < 1024 or > 65535 || !Console.IsInputRedirected)
            throw new ArgumentException("Isolated loopback test database and synthetic stdin password required.");
        var lineage = chain switch
        {
            "legacy" => PostgreSqlMigrationLineage.Legacy,
            "portable" => PostgreSqlMigrationLineage.PortableV1,
            _ => throw new ArgumentException("Unknown migration lineage.")
        };
        var identity = lineage == PostgreSqlMigrationLineage.Legacy ? PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
        var password = Console.ReadLine() ?? throw new InvalidDataException("Missing fixture password.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) => new(new PostgreSqlConnectionOptions(purpose,
            PostgreSqlTlsMode.DisableOnLoopback, identity, lineage)
        {
            Host = "127.0.0.1", Port = port, Database = identity.Test.Database,
            Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime
        }, password);
        await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration))
        {
            var applied = await new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage))
                .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
            Check(applied.Error == MigrationError.None, "apply complete isolated migration lineage");
        }
        await using var connections = Connect(PostgreSqlConnectionPurpose.TestRuntime);
        await using var observer = Connect(PostgreSqlConnectionPurpose.TestRuntime);
        var store = new PostgreSqlOrchestrationPersistence(connections);
        await using var fixture = await ListFixture.Start(store, token);
        var workspace = fixture.Workspace;
        var member = fixture.Member;
        var admin = fixture.Admin;
        var first = fixture.Runs.Min();
        var source = fixture.Source;
        var question = await store.ObserveQuestionPageAsync(workspace, member, Guid.Empty, 1, token);
        Check(question.Value is { Data: [{ JobId: var selected }], ExpiresAt: { } cutoff } &&
            selected == first && cutoff > DateTimeOffset.UtcNow, "real PostgreSQL scopes the first question and binds its source deadline");
        Check((await fixture.Get("/questions?limit=1")).Code == 200 &&
            (await fixture.Get("/runs?limit=1")).Code == 200 &&
            (await fixture.Get("/work-sources?limit=1", "admin")).Code == 200 &&
            (await fixture.Get($"/work-sources/{source.Connection:D}/mappings?container=fixture", "admin")).Code == 200,
            "stock HTTP bounded list routes return pages");

        var bound = new WorkspaceProjection.SchedulerResource.Questions(workspace, Guid.Empty, 1,
            question.SchedulerVersion, question.Value!.ExpiresAt);
        var released = 0;
        Check(await Deliver(bound, member, async ct =>
        {
            await using var peer = await observer.OpenConnectionAsync(ct);
            await using var lockProbe = new NpgsqlCommand(
                "SELECT version FROM orchestration.scheduler_state WHERE singleton FOR UPDATE NOWAIT", peer);
            try { await lockProbe.ExecuteScalarAsync(ct); }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable) { return; }
            throw new InvalidDataException("Handoff did not hold the database scheduler writer lock.");
        }) == SchedulingStatus.Applied && released == 1, "native question handoff holds the scheduler writer until bytes advance");
        var mappings = new WorkspaceProjection.SchedulerResource.Mappings(source, null, 10, question.SchedulerVersion);
        Check(await Deliver(mappings, member) == SchedulingStatus.Denied && released == 1,
            "native scoped mapping validator requires existing administrator role");

        await store.TransactAsync(tx => tx.SetSourceMapping(source, admin, "owner", null,
            tx.ReadWorkSource(source, admin)!.Version), token);
        Check(await Deliver(bound, member) == SchedulingStatus.Conflict &&
            await Deliver(mappings, admin) == SchedulingStatus.Conflict && released == 1,
            "committed mapping update invalidates both question and administrator mapping selections");
        Check((await store.ObserveQuestionPageAsync(workspace, member, Guid.Empty, 1, token)).Value is { Data: [] },
            "stock question SQL omits the formerly assigned task after mapping withdrawal");

        Task<SchedulingStatus> Deliver(WorkspaceProjection.SchedulerResource projection, Guid actor,
            Func<CancellationToken, Task>? probe = null) =>
            store.DeliverCheckedResponseAsync(actor, projection, "[]"u8.ToArray(), () => true, async (current, ct) =>
            {
                if (!current()) throw new InvalidDataException("Current native authority unavailable on a positive handoff.");
                if (probe is not null) await probe(ct);
                released++;
            }, token);
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidDataException(label);
        Console.WriteLine("PASS " + label);
    }
}
