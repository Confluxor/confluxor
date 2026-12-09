using System.Text.Json;
using Npgsql;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

internal static class NativeWorkspaceMutationCommit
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

        var count = 0;
        await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration))
        {
            var result = await new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage))
                .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
            Check(result.Error == MigrationError.None, "apply exact isolated migration lineage");
        }
        await using var connections = Connect(PostgreSqlConnectionPurpose.TestRuntime);
        await using var observerConnections = Connect(PostgreSqlConnectionPurpose.TestRuntime);
        var store = new PostgreSqlOrchestrationPersistence(connections);
        var observer = new PostgreSqlOrchestrationPersistence(observerConnections);
        // Use a separate disposable archive observer. READ COMMITTED gives each audit query a fresh snapshot.
        await using var auditObserver = new NpgsqlConnection(new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = port, Database = identity.Test.Database, Username = identity.Test.Migrator,
            Password = password, SslMode = SslMode.Disable, Pooling = false
        }.ConnectionString);
        await auditObserver.OpenAsync(token);
        await using var auditRead = await auditObserver.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
        using var identifiers = new NpgsqlCommandBuilder();
        await using var auditRole = new NpgsqlCommand(
            "SET TRANSACTION READ ONLY; SET LOCAL ROLE " + identifiers.QuoteIdentifier(identity.Test.Owner), auditObserver, auditRead);
        await auditRole.ExecuteNonQueryAsync(token);
        await using var fixture = await WorkspaceFixture.Start(store, token);

        var workspace = fixture.Workspace;
        var membershipRoute = $"/members/{fixture.Invited:D}/invitation?revision=0";
        var legacyRoute = $"/members/{fixture.Member:D}/credit";
        var clientRoute = $"/members/{fixture.Member:D}/credit-adjustments";
        var grant = Guid.NewGuid();
        var topUp = Guid.NewGuid();
        var grantBody = JsonSerializer.Serialize(new { operation = grant, change = 0, usd = 25m, reason = "synthetic" });
        var topUpBody = JsonSerializer.Serialize(new { version = 1, operation = topUp, change = 1, usd = 10m, reason = "synthetic" });

        var original = await Revision();
        var rejectedInvite = await WithdrawAtCommit(() => fixture.Send(HttpMethod.Put, membershipRoute),
            () => fixture.Identity.InvitationTargetCurrent = false);
        Check(rejectedInvite == (404, "") && await Revision() == original &&
            (await observer.ReadAsync(token)).MembershipEvents.All(row => row.Membership.Principal != fixture.Invited) &&
            (await AuditEvents(fixture.Invited)).Count == 0, "late invite target withdrawal leaves no membership or success audit");

        fixture.Identity.InvitationTargetCurrent = true;
        Check(await fixture.Send(HttpMethod.Put, membershipRoute) == (204, "") &&
            (await AuditEvents(fixture.Invited)).Single() is
                { SourceVersion: 1, Governance: { Rule: GovernanceRule.MembershipAuthority, Outcome: GovernanceOutcome.Changed, Actor: var inviter } } &&
            inviter == fixture.Administrator && await Revision() == original + 1,
            "restored invitation commits exact actor, target and revision once");

        var invitedRevision = await Revision();
        var rejectedGrant = await WithdrawAtCommit(() => fixture.Send(HttpMethod.Post, legacyRoute, grantBody),
            () => fixture.Identity.Withdraw("manager"));
        Check(rejectedGrant == (404, "") && await Revision() == invitedRevision &&
            (await observer.ReadAsync(token)).Accounts.All(row => row.Definition.Id != grant) &&
            (await AuditEvents(grant)).Count == 0, "late legacy credit actor withdrawal rolls back allowance and success audit");

        fixture.Identity.Restore();
        Check(await fixture.Send(HttpMethod.Post, legacyRoute, grantBody) == (204, "") &&
            await fixture.Send(HttpMethod.Post, legacyRoute, grantBody) == (204, "") && await Revision() == invitedRevision + 1 &&
            (await AuditEvents(grant)).Single(row => row.Kind == "member-credit").Governance is
                { Outcome: GovernanceOutcome.Changed, Actor: var granter, Request: var grantedOperation } &&
            granter == fixture.Administrator && grantedOperation == grant,
            "exact legacy command commits once and retains its original acknowledgement");

        var balanceRevision = await Revision();
        var rejectedTopUp = await WithdrawAtCommit(() => fixture.Send(HttpMethod.Post, clientRoute, topUpBody),
            () => fixture.Identity.Withdraw("manager"));
        Check(rejectedTopUp == (404, "") && await Revision() == balanceRevision &&
            (await observer.ReadAsync(token)).MemberCreditEvents.All(row => row.Command.Operation != topUp) &&
            (await AuditEvents(topUp)).Count == 0, "late client credit actor withdrawal rolls back adjustment and success audit");

        fixture.Identity.Restore();
        var adjusted = await fixture.Send(HttpMethod.Post, clientRoute, topUpBody);
        using (var receipt = JsonDocument.Parse(adjusted.Body))
            Check(adjusted.Code == 200 && receipt.RootElement.GetProperty("version").GetInt64() == 2 &&
                receipt.RootElement.GetProperty("before").GetProperty("availableUsd").GetDecimal() == 25m &&
                receipt.RootElement.GetProperty("after").GetProperty("availableUsd").GetDecimal() == 35m &&
                (await AuditEvents(topUp)).Single(row => row.Kind == "member-credit").Governance is
                    { Outcome: GovernanceOutcome.Changed, Request: var committed, Actor: var creditedBy } &&
                committed == topUp && creditedBy == fixture.Administrator,
                "exact client retry commits one adjustment and returns canonical before and after");

        var manager = fixture.Administrator;
        var alternate = Guid.NewGuid();
        await observer.TransactAsync(tx =>
        {
            tx.ChangeMembership(workspace, manager, alternate, 0, MembershipChange.Invite);
            tx.ChangeMembership(workspace, alternate, alternate, 1, MembershipChange.Accept);
            return tx.ChangeMembership(workspace, manager, alternate, 2, MembershipChange.ChangeRole, WorkspaceRole.Administrator);
        }, token);
        var withdrawManager = await observer.TransactAsync(tx =>
            tx.ChangeMembership(workspace, alternate, manager, 1, MembershipChange.ChangeRole, WorkspaceRole.Engineer), token);
        var demotedRevision = await Revision();
        Check(withdrawManager == SchedulingStatus.Applied &&
            await fixture.Send(HttpMethod.Post, clientRoute, topUpBody) == (404, "") &&
            await fixture.Send(HttpMethod.Post, legacyRoute, grantBody) == (404, "") &&
            await fixture.Send(HttpMethod.Put, $"/members/{fixture.Invited:D}/disabled?revision=1") == (404, "") &&
            await Revision() == demotedRevision, "previous writer's demotion prevents membership and both credit paths");

        Console.WriteLine($"Native workspace mutation {chain}: {count} passed, 0 failed, 0 skipped.");

        async Task<List<(string Kind, long? SourceVersion, GovernanceAttribution? Governance)>> AuditEvents(Guid source)
        {
            await using var query = new NpgsqlCommand("""
                SELECT kind, source_version, governance::text FROM observability.governance_archive
                WHERE workspace_id=$1 AND source_id=$2 ORDER BY sequence
                """, auditObserver, auditRead);
            query.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = workspace });
            query.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = source });
            await using var rows = await query.ExecuteReaderAsync(token);
            var results = new List<(string, long?, GovernanceAttribution?)>();
            while (await rows.ReadAsync(token))
                results.Add((rows.GetString(0), rows.IsDBNull(1) ? null : rows.GetInt64(1), rows.IsDBNull(2) ? null :
                    JsonSerializer.Deserialize<GovernanceAttribution>(rows.GetString(2), JsonSerializerOptions.Web)));
            return results;
        }
        async Task<long> Revision() => (await observer.ObserveWorkspaceResourceAsync(
            _ => new WorkspaceResourceValue<bool>(true), token)).SchedulerVersion;

        async Task<(int Code, string Body)> WithdrawAtCommit(Func<Task<(int Code, string Body)>> send, Action withdraw)
        {
            var selected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim(false);
            var checkedManager = 0;
            fixture.Identity.Verify = bearer =>
            {
                if (bearer != "manager" || Interlocked.Increment(ref checkedManager) != 3) return;
                selected.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(8), token))
                    throw new InvalidOperationException("Commit authority barrier stalled.");
            };
            var response = send();
            try
            {
                await selected.Task.WaitAsync(TimeSpan.FromSeconds(8), token);
                await using var probe = await observerConnections.OpenConnectionAsync(token);
                await using var lockProbe = new NpgsqlCommand(
                    "SELECT format_version FROM orchestration.scheduler_state WHERE singleton FOR UPDATE NOWAIT", probe);
                var writerHeld = false;
                try { await lockProbe.ExecuteScalarAsync(token); }
                catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
                {
                    writerHeld = true;
                }
                Check(writerHeld, "the effect-time callback still holds the scheduler writer lock");
                withdraw();
            }
            finally
            {
                release.Set();
            }
            try { return await response; }
            finally { fixture.Identity.Verify = null; }
        }

        void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidDataException(label);
            count++;
            Console.WriteLine("PASS " + label);
        }
    }
}
