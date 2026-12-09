using System.Text;
using System.Text.Json;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

internal static class NativeReportReceipts
{
    internal static async Task Run(string chain, int port)
    {
        if (port is < 1024 or > 65535 || !Console.IsInputRedirected)
            throw new ArgumentException("Disposable loopback test database and synthetic stdin password required.");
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
            var result = await new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage))
                .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
            Check(result.Error == MigrationError.None, "migrate exact reporting lineage");
        }

        await using var connection = Connect(PostgreSqlConnectionPurpose.TestRuntime);
        var store = new PostgreSqlOrchestrationPersistence(connection);
        var workspace = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var neighbor = Guid.NewGuid();
        var task = Guid.NewGuid();
        var policy = new string('a', 64);
        var now = DateTimeOffset.UtcNow;
        Check(await store.TransactAsync(tx => tx.BootstrapWorkspace(workspace, actor), token) == SchedulingStatus.Applied,
            "canonical report recipient is active");
        await store.TransactAsync(tx => tx.ChangeMembership(workspace, actor, neighbor, 0, MembershipChange.Invite), token);
        await store.TransactAsync(tx => tx.ChangeMembership(workspace, neighbor, neighbor, 1, MembershipChange.Accept), token);
        var operation = Guid.NewGuid();
        var payload = JsonSerializer.Serialize(new { signal = new { actor, task, eventId = operation, source = "human-review" } });
        var signal = new ReportingEntry(workspace, operation, ReportingEntryKind.Signal, Guid.NewGuid(), 1, now, payload);
        Check(await store.AppendReportingAsync(signal, 0, _ => true, token) == ReportingWriteStatus.Applied,
            "canonical review row committed");

        var prepared = signal with { EventId = Guid.NewGuid(), Kind = ReportingEntryKind.Redaction, LogicalId = Guid.NewGuid(),
            PayloadJson = JsonSerializer.Serialize(new { actor }) };
        DateTimeOffset? admission = null;
        var observations = 0;
        var expired = await store.AppendReportingAsync(prepared, 0, tx =>
        {
            admission ??= tx.TransactionTime;
            observations++;
            return tx.TransactionTime <= admission.Value;
        }, token);
        Check(expired == ReportingWriteStatus.Denied && observations == 2 &&
            !(await store.ReadReportingAsync(workspace, token)).Any(row => row.EventId == prepared.EventId),
            "expired authority rolls back the prepared row at the final database clock");

        var accepted = await Deliver(signal, ReportingMutationKind.Confirmation, actor);
        Check(accepted == (SchedulingStatus.Applied, true), "exact actor receives exact persisted confirmation");
        Check(await Deliver(signal, ReportingMutationKind.Confirmation, neighbor) == (SchedulingStatus.Denied, false),
            "active neighbor cannot claim the same persisted confirmation");
        Check(await Deliver(signal with { Revision = 2 }, ReportingMutationKind.Confirmation, actor) == (SchedulingStatus.Denied, false),
            "exact database comparison rejects invented revision");
        Check(await Deliver(signal, ReportingMutationKind.Annotation, actor) == (SchedulingStatus.Denied, false),
            "actor cannot reuse a confirmation as an annotation receipt");
        var redaction = new ReportingEntry(workspace, Guid.NewGuid(), ReportingEntryKind.Redaction, task, 1, now,
            JsonSerializer.Serialize(new { actor }));
        Check(await store.AppendReportingAsync(redaction, 0, _ => true, token) == ReportingWriteStatus.Applied &&
            await Deliver(redaction, ReportingMutationKind.Redaction, actor) == (SchedulingStatus.Applied, true) &&
            await Deliver(signal, ReportingMutationKind.Confirmation, actor) == (SchedulingStatus.Denied, false),
            "exact redaction is disclosed and the older signal receipt is no longer deliverable");
        var confirmed = await store.ObserveWorkspaceResourceAsync(_ => new WorkspaceResourceValue<bool>(true), token);
        await store.TransactAsync(tx => tx.ChangeMembership(workspace, actor, neighbor, 2, MembershipChange.Disable), token);
        var entered = false;
        var stale = await store.DeliverWorkspaceResponseAsync(actor,
            new WorkspaceProjection.OutcomeMutationReceipt(redaction, task, ReportingMutationKind.Redaction, policy,
                confirmed.SchedulerVersion, now.AddMinutes(1)), Encoding.UTF8.GetBytes("{}"), () => true,
            _ => { entered = true; return Task.CompletedTask; }, token);
        Check(stale == SchedulingStatus.Conflict && !entered, "database scheduler revision fences a previously observed receipt");

        async Task<(SchedulingStatus Status, bool Entered)> Deliver(ReportingEntry entry, ReportingMutationKind kind, Guid principal)
        {
            var revision = await store.ObserveWorkspaceResourceAsync(_ => new WorkspaceResourceValue<bool>(true), token);
            var began = false;
            var status = await store.DeliverWorkspaceResponseAsync(principal,
                new WorkspaceProjection.OutcomeMutationReceipt(entry, task, kind, policy, revision.SchedulerVersion, now.AddMinutes(1)),
                Encoding.UTF8.GetBytes("""{"status":"Applied","revision":1}"""), () => true,
                _ => { began = true; return Task.CompletedTask; }, token);
            return (status, began);
        }
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidDataException(label);
        Console.WriteLine("PASS " + label);
    }
}
