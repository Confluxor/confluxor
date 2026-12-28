using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;

internal static class NativeFunding
{
    internal static async Task Run(string chain, int port, Action<bool, string> check)
    {
        if (port is < 1024 or > 65535 || !Console.IsInputRedirected) throw new ArgumentException("Isolated test fixture port and synthetic password required.");
        var lineage = chain switch { "legacy" => PostgreSqlMigrationLineage.Legacy, "portable" => PostgreSqlMigrationLineage.PortableV1, _ => throw new ArgumentException("Unknown test lineage.") };
        var identity = lineage == PostgreSqlMigrationLineage.Legacy ? PostgreSqlDeploymentIdentity.Legacy : PostgreSqlDeploymentIdentity.Orchestrix;
        var password = Console.ReadLine() ?? throw new InvalidDataException();
        PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) => new(new PostgreSqlConnectionOptions(purpose,
            PostgreSqlTlsMode.DisableOnLoopback, identity, lineage)
        {
            Host = "127.0.0.1",
            Port = port,
            Database = identity.Test.Database,
            Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime
        }, password);
        await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration))
        {
            var result = await new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage)).RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
            check(result.Error == MigrationError.None, "isolated test schema migrated");
        }
        await using var connection = Connect(PostgreSqlConnectionPurpose.TestRuntime);
        var store = new PostgreSqlOrchestrationPersistence(connection);
        var empty = await store.ReadAsync();
        if (!empty.Accounts.IsEmpty || !empty.Jobs.IsEmpty) throw new InvalidOperationException("A fresh disposable test database is required.");
        var deployment = Guid.NewGuid(); var actor = Guid.NewGuid(); var key = new ResourceKey(ResourceKind.MonetarySpend, "USD");
        var global = new CapacityDefinition(Guid.NewGuid(), CapacityScope.Global, null, key, 1000);
        var provider = new CapacityDefinition(Guid.NewGuid(), CapacityScope.Provider, "fixture", key, 1000);
        await store.TransactAsync(tx => tx.Configure(global)); await store.TransactAsync(tx => tx.Configure(provider));
        foreach (var d in new[] { global, provider })
            await store.TransactAsync(tx => tx.Configure(d with { Id = Guid.NewGuid(), Resource = new(ResourceKind.ConcurrentExecutions) }));
        Task<FundingCeilingChange> Change(Guid op, long expected, decimal amount, Func<bool>? current = null) =>
            store.SetCeilingAsync(deployment, actor, new string('a', 64), new(op, global.Id, expected, amount), current ?? (() => true), default);
        var operation = Guid.NewGuid();
        check((await Change(operation, 0, 0)).Status == 201 && (await Change(operation, 0, 0)).Status == 200, "native exact replay and initial restrictive ceiling");
        var wins = await Task.WhenAll(Change(Guid.NewGuid(), 1, 5), Change(Guid.NewGuid(), 1, 6));
        check(wins.Select(x => x.Status).Order().SequenceEqual([201, 409]), "simultaneous native edits serialize with one CAS winner");
        while (await store.AdvanceFundingWaitersAsync(default)) { }
        var task = "funding-" + Guid.NewGuid().ToString("N");
        var utc = DateTimeOffset.UtcNow.AddSeconds(-1);
        var now = utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond));
        await store.RegisterTaskAsync(new(task, null, now), default);
        var ids = new List<Guid>();
        for (var n = 0; n < 130; n++)
        {
            var work = new ScheduledWork(Guid.NewGuid(), "fixture", task, null, "funding-work", "v1", ExecutionFunding.MeteredMonetary, [new(key, 11)], now);
            ids.Add(work.Id);
            await store.TransactAsync(tx => tx.Enqueue(work));
            var deferral = await store.TransactAsync(tx => tx.Acquire(work.Id, "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(30)));
            if (deferral is not { Status: SchedulingStatus.Deferred, Reason: SchedulingReason.CapacityExhausted }) throw new InvalidOperationException("Expected bounded refusal.");
        }
        check((await Change(Guid.NewGuid(), 2, 100)).Status == 201, "ceiling change succeeds before waiting population is processed");
        var sizes = new List<int>();
        while (await store.AdvanceFundingWaitersAsync(default))
        {
            var state = await store.ReadAsync();
            sizes.Add(state.Jobs.Count(j => j.EligibleAt != null));
        }
        check(sizes.SequenceEqual([64, 128, 130]), "three bounded page transactions resume 130 recorded waiters");
        var lease = await store.TransactAsync(tx => tx.Acquire(ids[0], "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(30)));
        check(lease.Status == SchedulingStatus.Applied && (await Change(Guid.NewGuid(), 3, 10)).Status == 422, "unsettled native reservations constrain lowering");
        var snapshot = await store.ReadAsync(); var account = snapshot.Accounts.Single(a => a.Definition.Id == global.Id);
        check(account.Definition.Limit == 1000 && account.EffectiveLimit == 100 && account.Reserved == 11 && account.Consumed == 0, "native effective ceiling and actual conservation");
        int calls = 0;
        check((await Change(Guid.NewGuid(), 3, 11, () => Interlocked.Increment(ref calls) == 1)).Status == 403 &&
            (await store.ReadGlobalFundingAsync(Guid.Empty, 10, default)).Single().Version == 3, "late withdrawal rolls back mutation and audit transaction");
        var cut = Change(Guid.NewGuid(), 3, 11);
        var reserve = store.TransactAsync(tx => tx.Acquire(ids[1], "fixture", Guid.NewGuid(), TimeSpan.FromSeconds(30)));
        await Task.WhenAll(cut, reserve);
        var final = (await store.ReadAsync()).Accounts.Single(a => a.Definition.Id == global.Id);
        var serialized = cut.Result.Status == 201 && reserve.Result.Status == SchedulingStatus.Deferred &&
            final.Reserved == 11 && final.EffectiveLimit == 11 ||
            cut.Result.Status == 422 && reserve.Result.Status == SchedulingStatus.Applied &&
            final.Reserved == 22 && final.EffectiveLimit == 100;
        check(serialized, "concurrent reservation and administrative cut have one consistent serial outcome");
        await NativeWorkspaceFunding.Run(store, connection, check);
    }
}
