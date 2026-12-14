using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Npgsql;

if (args is not [var portText, var ca] || !int.TryParse(portText, out var port) ||
    port is not (> 0 and <= 65535) || !Path.IsPathFullyQualified(ca) || !File.Exists(ca))
    throw new ArgumentException("Supply the disposable PostgreSQL port and absolute fixture CA path.");
var password = Console.ReadLine() ?? throw new InvalidOperationException("Missing the disposable fixture password.");
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
var token = deadline.Token;
var identity = PostgreSqlDeploymentIdentity.Orchestrix;
const string firstCaller = "confluxor-v06-membership-first";
const string secondCaller = "confluxor-v06-membership-second";

await using var migrator = Connect(PostgreSqlConnectionPurpose.TestMigration, "confluxor-v06-membership-migrate");
var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
var migration = await new MigrationRunner(catalog).RunAsync(migrator, new(MigrationAction.Apply, AllowMigration: true), token);
Need(migration.Error == MigrationError.None && migration.Committed.Select(row => (row.Id, row.Checksum))
    .SequenceEqual(catalog.Migrations.Select(row => (row.Id, row.Checksum))),
    "The empty disposable cluster must apply the exact current portable migration catalog over VerifyFull.");
await using var first = Connect(PostgreSqlConnectionPurpose.TestRuntime, firstCaller);
await using var second = Connect(PostgreSqlConnectionPurpose.TestRuntime, secondCaller);
await using var observation = Connect(PostgreSqlConnectionPurpose.TestRuntime, "confluxor-v06-membership-observe");
await using var observer = await observation.OpenConnectionAsync(token);
// The migration runner deliberately does not expose an owner checkout. Open a separate verified
// fixture-only session for the fault injection and independent archive assertions.
var fixtureOptions = new NpgsqlConnectionStringBuilder
{
    Host = "127.0.0.1", Port = port, Database = identity.Test.Database, Username = identity.Test.Migrator,
    Password = password, SslMode = SslMode.VerifyFull, RootCertificate = ca,
    GssEncryptionMode = GssEncryptionMode.Disable, Pooling = false, RequireAuth = "ScramSHA256",
};
await using var owner = new NpgsqlConnection(fixtureOptions.ConnectionString);
await owner.OpenAsync(token);
using (var role = new NpgsqlCommand("SET ROLE orchestrix_test_owner", owner))
    await role.ExecuteNonQueryAsync(token);
var firstStore = new PostgreSqlOrchestrationPersistence(first);
var secondStore = new PostgreSqlOrchestrationPersistence(second);
var readStore = new PostgreSqlOrchestrationPersistence(observation);
var revoked = Guid.NewGuid();
var retained = Guid.NewGuid();
var admin = Guid.NewGuid();
var member = Guid.NewGuid();

foreach (var workspace in new[] { revoked, retained })
{
    Need(await firstStore.BootstrapDeclaredWorkspaceAsync(workspace, admin, token) == SchedulingStatus.Applied,
        "Bootstrap each declared workspace through production persistence.");
    Need(await firstStore.TransactAsync(tx =>
        tx.ChangeMembership(workspace, admin, member, 0, MembershipChange.Invite) == SchedulingStatus.Applied &&
        tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept) == SchedulingStatus.Applied, token),
        "Enrol the same active engineer in both workspaces.");
}

var baseline = await readStore.ReadAsync(token);
var cutoff = baseline.MembershipEvents.Max(row => row.RecordedAt);
var changedAt = cutoff.AddTicks(TimeSpan.TicksPerMicrosecond);
var observed = changedAt.AddTicks(TimeSpan.TicksPerMicrosecond);
var expected = new SchedulingTransaction(baseline, changedAt);
Need(expected.ChangeMembership(revoked, admin, member, 2, MembershipChange.Disable) == SchedulingStatus.Applied &&
    expected.ChangeMembership(retained, admin, member, 2, MembershipChange.ChangeRole, WorkspaceRole.Administrator) ==
    SchedulingStatus.Applied, "Prepare two distinct authorized post-cutoff transitions.");
var currentAuthority = Ordered(expected.Snapshot.MembershipEvents);
var authorityDigest = Digest(currentAuthority);
var cutoffDigest = Digest(cutoff);
var staleAuthority = Ordered(baseline.MembershipEvents);
var staleDigest = Digest(staleAuthority);
var baselineArchive = await ArchiveAsync();

// Fail the real durable acknowledgement after the production transaction has written its membership changes.
// Only this disposable cluster's owner can introduce the fault. It is not a migration or runtime permission.
using (var installFault = new NpgsqlCommand($"""
    ALTER TABLE observability.governance_archive ADD CONSTRAINT fixture_fail_recovery_ack
    CHECK ((governance ->> 'policyDigest') IS DISTINCT FROM '{authorityDigest}')
    """, owner))
    await installFault.ExecuteNonQueryAsync(token);
try
{
    await RequireFailedAsync(firstStore.ReconcileRecoveredMembershipAsync(currentAuthority, cutoff, observed,
        authorityDigest, cutoffDigest, token), PostgresErrorCodes.CheckViolation);
    var directory = await readStore.ReadDirectoryAsync(member, Guid.Empty, 10, token);
    Need((await readStore.ReadAsync(token)).MembershipEvents.ToHashSet().SetEquals(baseline.MembershipEvents) &&
        directory.Length == 2 && directory.All(row =>
            row is { Revision: 2, Role: WorkspaceRole.Engineer, Status: MembershipStatus.Active }) &&
        (await ArchiveAsync()).SequenceEqual(baselineArchive),
        "Acknowledgement failure must roll back both workspace updates and leave no success audit.");
}
finally
{
    using var removeFault = new NpgsqlCommand("""
        ALTER TABLE observability.governance_archive DROP CONSTRAINT fixture_fail_recovery_ack
        """, owner);
    await removeFault.ExecuteNonQueryAsync(token);
}
Console.WriteLine("PASS PostgreSQL acknowledgement failure rolls back both workspace membership changes");

await using (var hold = await observer.BeginTransactionAsync(token))
{
    using var holdScheduler = new NpgsqlCommand("""
        SELECT format_version FROM orchestration.scheduler_state WHERE singleton FOR UPDATE
        """, observer, hold);
    Need(await holdScheduler.ExecuteScalarAsync(token) is not null, "Hold the real scheduler writer lock.");
    var a = firstStore.ReconcileRecoveredMembershipAsync(currentAuthority, cutoff, observed, authorityDigest, cutoffDigest, token);
    var b = secondStore.ReconcileRecoveredMembershipAsync(currentAuthority, cutoff, observed, authorityDigest, cutoffDigest, token);
    using var waiting = new NpgsqlCommand("""
        SELECT count(*) FROM pg_stat_activity
        WHERE datname=current_database() AND application_name IN ($1,$2)
          AND query LIKE 'SELECT format_version FROM orchestration.scheduler_state%'
          AND cardinality(pg_blocking_pids(pid)) > 0
        """, observer, hold);
    waiting.Parameters.Add(new NpgsqlParameter<string> { TypedValue = firstCaller });
    waiting.Parameters.Add(new NpgsqlParameter<string> { TypedValue = secondCaller });
    while (await waiting.ExecuteScalarAsync(token) is not 2L)
    {
        // PostgreSQL caches pg_stat_activity inside a transaction. Refresh it before the next observation.
        using var clearStats = new NpgsqlCommand("SELECT pg_stat_clear_snapshot()", observer, hold);
        await clearStats.ExecuteNonQueryAsync(token);
        await Task.Delay(15, token);
    }
    await hold.RollbackAsync(token);
    Need((await Task.WhenAll(a, b)).Order().SequenceEqual(new[] { 0, 2 }),
        "Two overlapping exact recoveries must commit one two-membership revision and one no-effect replay.");
}
var archived = await ArchiveAsync();
var recoveryRecords = archived.Except(baselineArchive).ToArray();
var acknowledgements = recoveryRecords.Where(row => row.Outcome == GovernanceOutcome.Resolved).ToArray();
var transitions = recoveryRecords.Where(row => row.Outcome == GovernanceOutcome.Changed).ToArray();
Need(baselineArchive.All(archived.Contains) && recoveryRecords.Length == 4 &&
    acknowledgements.Select(row => row.Changes).Order().SequenceEqual(new int?[] { 0, 2 }) &&
    acknowledgements.Select(row => row.Request).Distinct().Count() == 2 &&
    acknowledgements.All(row => row.Authority == authorityDigest && row.Cutoff == cutoffDigest) &&
    transitions.Length == 2 && transitions.Select(row => row.Workspace).ToHashSet().SetEquals([revoked, retained]) &&
    transitions.All(row => row.Principal == member && row.Revision == 3),
    "Persist one application and replay acknowledgement with both input digests, plus one attributed change per workspace.");
Console.WriteLine("PASS Contended exact recovery applies two revisions once and records digest-bound replay");

await RequireFailedAsync(secondStore.ReconcileRecoveredMembershipAsync(staleAuthority, cutoff, observed,
    staleDigest, cutoffDigest, token), null);
Need(await readStore.ReadMembershipAsync(revoked, member, token) ==
    new WorkspaceMembership(revoked, member, 3, WorkspaceRole.Engineer, MembershipStatus.Disabled) &&
    await readStore.ReadMembershipAsync(retained, member, token) ==
    new WorkspaceMembership(retained, member, 3, WorkspaceRole.Administrator, MembershipStatus.Active) &&
    (await readStore.ReadDirectoryAsync(member, Guid.Empty, 10, token)).Select(row => row.Workspace).SequenceEqual([retained]) &&
    (await readStore.ReadAsync(token)).MembershipEvents.ToHashSet().SetEquals(currentAuthority) &&
    (await ArchiveAsync()).SequenceEqual(archived),
    "Stale authority cannot reverse either workspace revision or produce an acknowledgement.");
Console.WriteLine("PASS Stale recovery refuses restored access and preserves workspace-specific authority");
return 0;

PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose, string application) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, RootCertificateFile = ca, Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime, ApplicationName = application,
}, password);

async Task<ImmutableArray<Acknowledgement>> ArchiveAsync()
{
    using var command = new NpgsqlCommand("""
        SELECT (governance ->> 'request')::uuid, (governance ->> 'outcome')::integer,
               governance ->> 'policyDigest', governance ->> 'artifactDigest', (governance ->> 'after')::integer,
               workspace_id, source_id, source_version
        FROM observability.governance_archive WHERE (governance ->> 'rule')::integer = $1
        ORDER BY workspace_id, sequence
        """, owner);
    command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = (int)GovernanceRule.MembershipAuthority });
    await using var rows = await command.ExecuteReaderAsync(token);
    var results = ImmutableArray.CreateBuilder<Acknowledgement>();
    while (await rows.ReadAsync(token))
        results.Add(new(rows.GetGuid(0), (GovernanceOutcome)rows.GetInt32(1),
            rows.IsDBNull(2) ? null : rows.GetString(2), rows.IsDBNull(3) ? null : rows.GetString(3),
            rows.IsDBNull(4) ? null : rows.GetInt32(4), rows.GetGuid(5), rows.IsDBNull(6) ? null : rows.GetGuid(6),
            rows.IsDBNull(7) ? null : rows.GetInt64(7)));
    return results.ToImmutable();
}

static async Task RequireFailedAsync(Task<int> recovery, string? sqlState)
{
    try { await recovery; }
    catch (PostgreSqlPersistenceException failure) when (!failure.CommitMayHaveSucceeded && !failure.IsTransient &&
        failure.SqlState == sqlState)
    {
        return;
    }
    throw new InvalidOperationException("Expected confirmed failure to commit authoritative membership.");
}

static ImmutableArray<MembershipEvent> Ordered(ImmutableArray<MembershipEvent> events) =>
    events.OrderBy(row => row.RecordedAt).ThenBy(row => row.Membership.Workspace)
        .ThenBy(row => row.Membership.Principal).ThenBy(row => row.Membership.Revision).ToImmutableArray();

static string Digest<T>(T input) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input)));

static void Need(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
}

sealed record Acknowledgement(Guid Request, GovernanceOutcome Outcome, string? Authority, string? Cutoff, int? Changes,
    Guid Workspace, Guid? Principal, long? Revision);
