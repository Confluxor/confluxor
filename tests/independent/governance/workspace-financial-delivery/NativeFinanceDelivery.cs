using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Orchestrix.Core;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

internal static class NativeFinanceDelivery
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
        var count = 0;
        await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration))
        {
            var applied = await new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage))
                .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
            Check(applied.Error == MigrationError.None, "migrate complete isolated database");
        }
        await using var connection = Connect(PostgreSqlConnectionPurpose.TestRuntime);
        await using var peer = Connect(PostgreSqlConnectionPurpose.TestRuntime);
        var store = new PostgreSqlOrchestrationPersistence(connection);
        var peerStore = new PostgreSqlOrchestrationPersistence(peer);
        await using var fixture = await FinanceFixture.Start(store, token, store);
        var workspace = fixture.Workspace;
        var actor = fixture.Identity.Manager;
        var member = fixture.Identity.Member;
        var dispatch = fixture.Job.DispatchId!.Value;
        var received = 0;
        var grant = Guid.NewGuid();
        var route = $"/members/{member:D}/credit-adjustments";
        var valid = FinanceFixture.Credit(grant, 0, 0, 25m);
        var enrolled = await fixture.Post(route, valid);
        using (var receipt = JsonDocument.Parse(enrolled.Body))
            Check(enrolled.Code == 200 && receipt.RootElement.GetProperty("version").GetInt64() == 1 &&
                receipt.RootElement.GetProperty("after").GetProperty("availableUsd").GetDecimal() == 25m,
                "real Worker sends the current exact committed credit receipt");
        var entry = (await store.ReadAsync(token)).MemberCreditEvents.Single(item => item.Command.Operation == grant);
        var version = await Revision();
        var selected = new WorkspaceProjection.Finance.CreditReceipt(entry, 0, 1, false, version);
        Check(await Deliver(selected with { Entry = entry with { Command = entry.Command with { Usd = 45m } } }) ==
            SchedulingStatus.Conflict && received == 0, "durable ledger rejects an altered exact receipt");
        Check(await Deliver(selected, fixture.Identity.Outsider) == SchedulingStatus.Denied && received == 0,
            "durable ledger rejects a different receipt actor");
        Check(await fixture.Post(route, valid) is { Code: 200, Body: var body } && body.Contains("\"replayed\":true", StringComparison.Ordinal),
            "unchanged operation can replay through native receipt delivery");

        var balance = new WorkspaceProjection.Finance.Balance(workspace, member, true, version);
        var topUp = Guid.NewGuid();
        Check((await fixture.Post(route, FinanceFixture.Credit(topUp, 1, 1, 5m))).Code == 200 &&
            await Deliver(balance) == SchedulingStatus.Conflict && received == 0,
            "committed ledger version withdrawal denies the old named balance");

        var activity = new WorkspaceProjection.Finance.Activity(workspace, member, true, fixture.From, fixture.To,
            await Revision(), [new(dispatch, null)]);
        var work = fixture.Job.Work;
        var now = DateTimeOffset.UtcNow;
        var execution = new ExecutionRecord(dispatch, work.TaskId, work.ProjectId, work.ProviderId,
            ExecutionMode.PureInference, now);
        Check(await Deliver(activity, onHandoff: async ct =>
        {
            await using var other = await peer.OpenConnectionAsync(ct);
            await using var probe = new NpgsqlCommand(
                "SELECT pg_try_advisory_xact_lock(hashtextextended($1::uuid::text, 50913))", other);
            probe.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = dispatch });
            Check(await probe.ExecuteScalarAsync(ct) is false, "absent selected dispatch holds shared insertion authority through handoff");
        }) == SchedulingStatus.Applied && received == 1, "unknown activity sends while absence remains authoritative");

        Check(await peerStore.CreateExecutionAsync(execution, token) == PersistenceWriteResult.Applied &&
            await Deliver(activity) == SchedulingStatus.Conflict && received == 1,
            "subsequent insertion invalidates an activity selection even without a scheduler revision change");

        var versionOne = activity with { Executions = [new(dispatch, 1)] };
        Check(await Deliver(versionOne, onHandoff: async ct =>
        {
            await using var other = await peer.OpenConnectionAsync(ct);
            await using var rival = new NpgsqlCommand(
                "SELECT version FROM orchestration.executions WHERE execution_id=$1 FOR NO KEY UPDATE NOWAIT", other);
            rival.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = dispatch });
            try { await rival.ExecuteScalarAsync(ct); }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
            {
                Check(true, "existing selected execution row is locked through actual handoff");
                return;
            }
            throw new InvalidDataException("Execution write was not fenced.");
        }) == SchedulingStatus.Applied && received == 2, "existing activity version remains stable through handoff");
        Check(await peerStore.StartExecutionAsync(dispatch, 1, Guid.NewGuid(), DateTimeOffset.UtcNow, [], token) == PersistenceWriteResult.Applied &&
            await Deliver(versionOne) == SchedulingStatus.Conflict && received == 2,
            "a later committed execution version invalidates activity selected outside the writer");

        var prior = await Revision();
        Check(await store.TransactAsync(tx => tx.ChangeMembership(workspace, actor, member, 2, MembershipChange.Disable), token) ==
            SchedulingStatus.Applied &&
            await Deliver(new WorkspaceProjection.Finance.Balance(workspace, member, false, prior), member) == SchedulingStatus.Denied &&
            received == 2, "late self member disable sends no balance through the real store");
        // The runtime reader omits attribution. The disposable migrator can assume the archive owner in this read-only transaction.
        await using var auditObserver = new NpgsqlConnection(new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = port, Database = identity.Test.Database, Username = identity.Test.Migrator,
            Password = password, SslMode = SslMode.Disable, Pooling = false
        }.ConnectionString);
        await auditObserver.OpenAsync(token);
        await using var auditRead = await auditObserver.BeginTransactionAsync(token);
        using var identifiers = new NpgsqlCommandBuilder();
        await using var auditRole = new NpgsqlCommand(
            "SET TRANSACTION READ ONLY; SET LOCAL ROLE " + identifiers.QuoteIdentifier(identity.Test.Owner), auditObserver, auditRead);
        await auditRole.ExecuteNonQueryAsync(token);
        // Terminal transfer evidence belongs to the system journal, with exact scope in its attribution.
        await using var receiptAudit = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT FROM observability.governance_archive
                WHERE workspace_id=$6 AND kind='security-decision' AND governance->>'workspace'=$1::uuid::text
                  AND governance->>'request'=$2::uuid::text AND governance->>'actor'=$3::uuid::text
                  AND governance->>'recipient'=$3::uuid::text AND governance->>'rule'=$4::integer::text
                  AND governance->>'outcome'=$5::integer::text)
            """, auditObserver, auditRead);
        receiptAudit.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = workspace });
        receiptAudit.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = grant });
        receiptAudit.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = actor });
        receiptAudit.Parameters.Add(new NpgsqlParameter<int> { TypedValue = (int)GovernanceRule.FinancialAuthority });
        receiptAudit.Parameters.Add(new NpgsqlParameter<int> { TypedValue = (int)GovernanceOutcome.Resolved });
        receiptAudit.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = Guid.Empty });
        Check(await receiptAudit.ExecuteScalarAsync(token) is true, "durable successful receipt journals the exact operation and recipient");
        Console.WriteLine($"Native financial delivery {chain}: {count} passed, 0 failed, 0 skipped.");

        async Task<long> Revision() => (await store.ObserveWorkspaceResourceAsync(
            _ => new WorkspaceResourceValue<bool>(true), token)).SchedulerVersion;

        Task<SchedulingStatus> Deliver(WorkspaceProjection.Finance projection, Guid? recipient = null,
            Func<CancellationToken, Task>? onHandoff = null) =>
            store.DeliverCheckedResponseAsync(recipient ?? actor, projection, "{}"u8.ToArray(), () => true,
                async (current, ct) =>
                {
                    if (!current()) throw new InvalidDataException("Current authority unavailable in native handoff.");
                    if (onHandoff is not null) await onHandoff(ct);
                    ++received;
                }, token);

        void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidDataException(label);
            ++count;
            Console.WriteLine("PASS " + label);
        }
    }
}
