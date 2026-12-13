using System.Text.Json;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Npgsql;

if (args is not [var portValue, var ca] || !int.TryParse(portValue, out var port) ||
    port is < 1024 or > 65535 || !Path.IsPathFullyQualified(ca) || !File.Exists(ca))
    return 2;
var password = Console.ReadLine();
if (string.IsNullOrWhiteSpace(password))
    return 2;

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(65));
var token = deadline.Token;
var identity = PostgreSqlDeploymentIdentity.Orchestrix;
const string firstName = "confluxor-membership-race-first-fixture";
const string secondName = "confluxor-membership-race-second-fixture";

PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose, string application) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, RootCertificateFile = ca, Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime, ApplicationName = application,
}, password);

await using (var migrate = Connect(PostgreSqlConnectionPurpose.TestMigration, "confluxor-membership-race-migrate-fixture"))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var migrated = await new MigrationRunner(catalog)
        .RunAsync(migrate, new(MigrationAction.Apply, AllowMigration: true), token);
    Need(migrated.Error == MigrationError.None && catalog.Migrations.Length >= 40 &&
        migrated.Committed.Select(row => (row.Id, row.Checksum))
            .SequenceEqual(catalog.Migrations.Select(row => (row.Id, row.Checksum))),
        "Fixture did not verify the complete ordered portable migrations.");
}

await using var firstSource = Connect(PostgreSqlConnectionPurpose.TestRuntime, firstName);
await using var secondSource = Connect(PostgreSqlConnectionPurpose.TestRuntime, secondName);
await using var observerSource = Connect(PostgreSqlConnectionPurpose.TestRuntime, "confluxor-membership-race-observer-fixture");
var first = new PostgreSqlOrchestrationPersistence(firstSource);
var second = new PostgreSqlOrchestrationPersistence(secondSource);
var observer = new PostgreSqlOrchestrationPersistence(observerSource);
var auditFixture = new NpgsqlConnectionStringBuilder
{
    Host = "127.0.0.1", Port = port, Database = identity.Test.Database, Username = identity.Test.Migrator,
    Password = password, SslMode = SslMode.VerifyFull, RootCertificate = ca, Pooling = false,
    ApplicationName = "confluxor-membership-race-audit-fixture",
};

await MutualDisableAsync();
await ConflictingRevisionAsync();
await WithdrawalBeforeCommitAsync();

Console.WriteLine("V05 native membership races: 3 passed, 0 failed, 0 skipped.");
return 0;

async Task MutualDisableAsync()
{
    var (workspace, owner, manager) = await WorkspaceAsync();
    var original = await HistoryAsync(workspace, owner);
    var result = await CompeteAsync(
        tx => tx.ChangeMembership(workspace, owner, manager, 3, MembershipChange.Disable),
        tx => tx.ChangeMembership(workspace, manager, owner, 1, MembershipChange.Disable));

    var current = await HistoryAsync(workspace, owner);
    var rows = await observer.ReadMembersPageAsync(workspace, owner, Guid.Empty, 10, token);
    Need(result == (SchedulingStatus.Applied, SchedulingStatus.Denied) &&
        current.Length == original.Length + 1 && current.Except(original).Single() is
            { Actor: var actor, Membership: { Principal: var principal, Status: MembershipStatus.Disabled, Revision: 4 } } &&
        actor == owner && principal == manager &&
        rows?.Count(row => row is { Status: MembershipStatus.Active, Role: WorkspaceRole.Administrator }) == 1 &&
        await observer.ReadMembersPageAsync(workspace, manager, Guid.Empty, 10, token) is null &&
        await observer.ReadMembershipHistoryAsync(workspace, manager, token) is null,
        "Mutual disable did not preserve a single active administrator and contemporaneous read authority.");
    await CheckOneAuditAsync(workspace, manager, 4, owner, MembershipStatus.Active, MembershipStatus.Disabled);
    Console.WriteLine("PASS blocking mutual administrator disables preserve one authority and one exact audit event");
}

async Task ConflictingRevisionAsync()
{
    var (workspace, owner, manager) = await WorkspaceAsync();
    var member = await AddMemberAsync(workspace, owner, administrator: false);
    var original = await HistoryAsync(workspace, owner);
    var result = await CompeteAsync(
        tx => tx.ChangeMembership(workspace, owner, member, 2, MembershipChange.ChangeRole, WorkspaceRole.Administrator),
        tx => tx.ChangeMembership(workspace, manager, member, 2, MembershipChange.Disable));
    var current = await HistoryAsync(workspace, owner);
    Need(result == (SchedulingStatus.Applied, SchedulingStatus.Conflict) &&
        current.Length == original.Length + 1 && current.Except(original).Single() is
            { Actor: var actor, Membership: { Principal: var principal, Status: MembershipStatus.Active,
                Role: WorkspaceRole.Administrator, Revision: 3 } } && actor == owner && principal == member,
        "Stale concurrent disable overwrote the exact promoted revision.");
    await CheckOneAuditAsync(workspace, member, 3, owner, MembershipStatus.Active, MembershipStatus.Active);
    Console.WriteLine("PASS stale cross-connection revision loses to exact role update without another membership write");
}

async Task WithdrawalBeforeCommitAsync()
{
    var (workspace, owner, manager) = await WorkspaceAsync();
    var member = await AddMemberAsync(workspace, owner, administrator: false);
    var original = await HistoryAsync(workspace, owner);
    var result = await CompeteAsync(
        tx => tx.ChangeMembership(workspace, owner, member, 2, MembershipChange.ChangeRole, WorkspaceRole.Administrator),
        tx => tx.ChangeMembership(workspace, manager, member, 2, MembershipChange.Disable), withdrawAtCommit: true);
    var current = await HistoryAsync(workspace, owner);
    Need(result == (SchedulingStatus.NotFound, SchedulingStatus.Applied) &&
        current.Length == original.Length + 1 && current.Except(original).Single() is
            { Actor: var actor, Membership: { Principal: var principal, Status: MembershipStatus.Disabled,
                Role: WorkspaceRole.Engineer, Revision: 3 } } && actor == manager && principal == member,
        "Withdrawal failed to roll back tentative membership or blocked the legitimate waiting request.");
    await CheckOneAuditAsync(workspace, member, 3, manager, MembershipStatus.Active, MembershipStatus.Disabled);
    Console.WriteLine("PASS commit-time withdrawal rolls back tentative membership and audit before the waiter commits");
}

async Task<(Guid Workspace, Guid Owner, Guid Manager)> WorkspaceAsync()
{
    var workspace = Guid.NewGuid();
    var owner = Guid.NewGuid();
    Need(await first.TransactAsync(tx => tx.BootstrapWorkspace(workspace, owner), token) == SchedulingStatus.Applied,
        "Fixture did not establish bootstrap authority.");
    return (workspace, owner, await AddMemberAsync(workspace, owner, administrator: true));
}

async Task<Guid> AddMemberAsync(Guid workspace, Guid owner, bool administrator)
{
    var member = Guid.NewGuid();
    var initialized = await first.TransactAsync(tx =>
    {
        Need(tx.ChangeMembership(workspace, owner, member, 0, MembershipChange.Invite) == SchedulingStatus.Applied &&
            tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept) == SchedulingStatus.Applied,
            "Fixture did not establish the exact admitted member revision.");
        return administrator ? tx.ChangeMembership(workspace, owner, member, 2, MembershipChange.ChangeRole,
            WorkspaceRole.Administrator) : SchedulingStatus.Applied;
    }, token);
    Need(initialized == SchedulingStatus.Applied, "Fixture failed to establish selected role.");
    return member;
}

async Task<MembershipEvent[]> HistoryAsync(Guid workspace, Guid owner) =>
    (await observer.ReadMembershipHistoryAsync(workspace, owner, token))?.ToArray()
    ?? throw new InvalidOperationException("Expected a current administrator to read exact membership history.");

async Task CheckOneAuditAsync(Guid workspace, Guid member, long revision, Guid actor, MembershipStatus before, MembershipStatus after)
{
    var events = await observer.ReadEventsAsync(workspace, null, 0, 100, DateTimeOffset.UtcNow.AddMinutes(-10), token);
    var projected = events.Single(row => row.Kind == "membership" && row.SourceId == member && row.SourceVersion == revision);
    Need(projected.Workspace == workspace && projected.Governance is null, "Runtime report disclosed custodian-only attribution.");

    // This independent fixture observer is not an application runtime connection.
    await using var sql = new NpgsqlConnection(auditFixture.ConnectionString);
    await sql.OpenAsync(token);
    await using var read = await sql.BeginTransactionAsync(token);
    using var identifiers = new NpgsqlCommandBuilder();
    await using var role = new NpgsqlCommand("SET TRANSACTION READ ONLY; SET LOCAL ROLE " +
        identifiers.QuoteIdentifier(identity.Test.Owner), sql, read);
    await role.ExecuteNonQueryAsync(token);
    await using var query = new NpgsqlCommand("""
        SELECT governance::text FROM observability.governance_archive
        WHERE workspace_id=$1 AND source_id=$2 AND source_version=$3 AND kind='membership'
        """, sql, read);
    query.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = workspace });
    query.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = member });
    query.Parameters.Add(new NpgsqlParameter<long> { TypedValue = revision });
    await using var durable = await query.ExecuteReaderAsync(token);
    Need(await durable.ReadAsync(token), "No committed custody record for exact membership revision.");
    var actual = JsonSerializer.Deserialize<GovernanceAttribution>(durable.GetString(0), JsonSerializerOptions.Web);
    Need(actual is { Rule: GovernanceRule.MembershipAuthority, Outcome: GovernanceOutcome.Changed,
        Actor: var recorded, Before: var was, After: var now } && recorded == actor &&
        was == (int)before && now == (int)after && actual.Request != Guid.Empty && !await durable.ReadAsync(token),
        "Committed winner was not attributed once at the exact prior and current membership state.");

}

async Task<(SchedulingStatus First, SchedulingStatus Second)> CompeteAsync(
    Func<SchedulingTransaction, SchedulingStatus> left, Func<SchedulingTransaction, SchedulingStatus> right,
    bool withdrawAtCommit = false)
{
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var checks = 0;
    var writer = Task.Run(() => first.TransactWorkspaceMutationAsync(tx =>
    {
        var result = left(tx);
        if (!withdrawAtCommit) HoldWriter();
        return result;
    }, () =>
    {
        if (!withdrawAtCommit || Interlocked.Increment(ref checks) != 2) return true;
        HoldWriter();
        return false;
    }, SchedulingStatus.NotFound, token), token);
    Task<SchedulingStatus>? waiter = null;
    try
    {
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        waiter = second.TransactWorkspaceMutationAsync(right, () => true, SchedulingStatus.NotFound, token);
        await RequireBlockingAsync();
    }
    finally
    {
        release.TrySetResult();
    }
    return (await writer, await waiter!);

    void HoldWriter()
    {
        entered.TrySetResult();
        release.Task.WaitAsync(TimeSpan.FromSeconds(15), token).GetAwaiter().GetResult();
    }
}

async Task RequireBlockingAsync()
{
    await using var sql = await observerSource.OpenConnectionAsync(token);
    await using var query = new NpgsqlCommand("""
        SELECT EXISTS (
          SELECT 1 FROM pg_stat_activity waiter
          JOIN pg_stat_activity holder ON holder.pid = ANY(pg_blocking_pids(waiter.pid))
          WHERE waiter.datname=current_database() AND holder.datname=current_database()
          AND waiter.application_name=$1 AND holder.application_name=$2)
        """, sql);
    query.Parameters.Add(new NpgsqlParameter<string> { TypedValue = secondName });
    query.Parameters.Add(new NpgsqlParameter<string> { TypedValue = firstName });
    var until = DateTimeOffset.UtcNow.AddSeconds(8);
    do
    {
        if (await query.ExecuteScalarAsync(token) is true) return;
        await Task.Delay(20, token);
    } while (DateTimeOffset.UtcNow < until);
    throw new InvalidOperationException("PostgreSQL did not independently observe the second writer blocked by the first.");
}

static void Need(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
