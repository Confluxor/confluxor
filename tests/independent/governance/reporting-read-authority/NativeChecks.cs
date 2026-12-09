using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

internal static class NativeChecks
{
    internal static async Task Run(string lineage, int port)
    {
        if (port is < 1024 or > 65535 || !Console.IsInputRedirected)
            throw new ArgumentException("A private disposable database and synthetic credential are required.");
        var ids = lineage switch
        {
            "legacy" => PostgreSqlDeploymentIdentity.Legacy,
            "portable" => PostgreSqlDeploymentIdentity.Orchestrix,
            _ => throw new ArgumentException("Unknown disposable lineage.")
        };
        var options = new PostgreSqlConnectionOptions(PostgreSqlConnectionPurpose.TestRuntime,
            PostgreSqlTlsMode.DisableOnLoopback, ids, lineage == "legacy" ? PostgreSqlMigrationLineage.Legacy : PostgreSqlMigrationLineage.PortableV1)
            { Host = "127.0.0.1", Port = port, Database = ids.Test.Database, Username = ids.Test.Runtime };
        var password = Console.ReadLine() ?? throw new InvalidOperationException("Missing disposable credential.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var migrationOptions = new PostgreSqlConnectionOptions(PostgreSqlConnectionPurpose.TestMigration,
            PostgreSqlTlsMode.DisableOnLoopback, ids, options.Lineage)
            { Host = "127.0.0.1", Port = port, Database = ids.Test.Database, Username = ids.Test.Migrator };
        await using (var migration = new PostgreSqlConnectionSource(migrationOptions, password))
        {
            var migrationResult = await new MigrationRunner(MigrationCatalog.LoadEmbedded(options.Lineage))
                .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
            if (migrationResult.Error != MigrationError.None) throw new InvalidOperationException("Disposable migrations failed.");
        }
        await using var connections = new PostgreSqlConnectionSource(options, password);
        var store = new PostgreSqlOrchestrationPersistence(connections);
        var workspace = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var count = 0;
        var writes = 0;
        Check(await store.TransactAsync(tx => tx.BootstrapWorkspace(workspace,actor), ct) == SchedulingStatus.Applied, "workspace");
        async Task<long> Revision() => (await store.ObserveWorkspaceResourceAsync(
            tx => new WorkspaceResourceValue<bool>(tx.IsActiveMember(workspace,actor)), ct)).SchedulerVersion;
        WorkspaceProjection Binding(long at) => new WorkspaceProjection.OutcomeReport(workspace,"self",actor,null,at,null);
        var first = await Revision();
        var eventAt = DateTimeOffset.UtcNow;
        var entry = new ReportingEntry(workspace,Guid.NewGuid(),ReportingEntryKind.Redaction,Guid.NewGuid(),1,eventAt,"{}");
        Check(await store.AppendReportingAsync(entry,0,tx => tx.IsActiveMember(workspace,actor),ct) == ReportingWriteStatus.Applied,
            "redaction persisted");
        var second = await Revision();
        Check(second > first, "redaction invalidates earlier selection");
        Check(await store.DeliverCheckedResponseAsync(actor,Binding(first),"redacted"u8.ToArray(),()=>true,Write,ct) ==
            SchedulingStatus.Conflict && writes == 0, "old report denied before write");
        var aggregate = entry with { Kind = ReportingEntryKind.Release, EventId = Guid.NewGuid(), LogicalId = Guid.NewGuid() };
        var selection = new WorkspaceProjection.OutcomeReport(workspace,"aggregate",null,null,first,null);
        Check(await store.AppendSelectedReleaseAsync(aggregate,0,selection,_=>true,ct) == ReportingWriteStatus.Conflict,
            "obsolete selection cannot freeze an aggregate");
        selection = selection with { SchedulerVersion = second, Until = DateTimeOffset.UtcNow.AddMinutes(-1) };
        Check(await store.AppendSelectedReleaseAsync(aggregate,0,selection,_=>true,ct) == ReportingWriteStatus.Denied &&
            !(await store.ReadReportingAsync(workspace,ct)).Any(r => r.Kind == ReportingEntryKind.Release),
            "elapsed retention cannot create an immutable release");
        Check(await store.AppendSelectedReleaseAsync(aggregate,0,selection with { Until = DateTimeOffset.UtcNow.AddMinutes(10) },_=>true,ct)
            == ReportingWriteStatus.Applied && await Revision() == second,"current release freezes once without changing source");
        var audit = entry with { Kind = ReportingEntryKind.AccessAudit, LogicalId = Guid.NewGuid(), EventId = Guid.NewGuid() };
        Check(await store.AppendReportingAsync(audit,0,_=>true,ct) == ReportingWriteStatus.Applied && await Revision() == second,
            "access audit preserves source revision");
        var handoff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = store.DeliverCheckedResponseAsync(actor,Binding(second),"current"u8.ToArray(),()=>true, async (current, token) =>
        {
            if (!current()) throw new InvalidOperationException("Lost recipient.");
            handoff.TrySetResult();
            await release.Task.WaitAsync(token);
            await Write(current, token);
        },ct);
        await handoff.Task.WaitAsync(ct);
        var prune = store.PruneReportingAsync(workspace, eventAt.AddMinutes(1), ct);
        try
        {
            await Task.Delay(100,ct);
            Check(!prune.IsCompleted, "retention writer serialized behind report handoff");
        }
        finally { release.TrySetResult(); }
        Check(await pending == SchedulingStatus.Applied && writes == 1, "sealed current report written once");
        Check(await prune == 3 && await Revision() > second, "prune and revision committed");
        Check(await store.DeliverCheckedResponseAsync(actor,Binding(second),"expired"u8.ToArray(),()=>true,Write,ct)
            == SchedulingStatus.Conflict && writes == 1,"expired selection held");
        Console.WriteLine($"Reporting native {lineage}: {count} passed.");

        Task Write(Func<bool> current, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!current()) throw new InvalidOperationException("Lost recipient.");
            Interlocked.Increment(ref writes);
            return Task.CompletedTask;
        }
        void Check(bool value, string name)
        {
            if (!value) throw new InvalidOperationException(name);
            Console.WriteLine("PASS " + name);
            count++;
        }
    }
}
