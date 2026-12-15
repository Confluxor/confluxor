using System.Collections.Immutable;
using System.Security.Cryptography;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Npgsql;

if (args is not [var portText, var ca, _] || !int.TryParse(portText, out var port) || !File.Exists(ca))
    throw new ArgumentException("Expected disposable PostgreSQL port and exact fixture CA.");
var password = Console.ReadLine() ?? throw new InvalidOperationException("Expected fixture password.");
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
var token = timeout.Token;
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
var identity = PostgreSqlDeploymentIdentity.Orchestrix;
PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose, string name) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, RootCertificateFile = ca, Database = identity.Test.Database,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? identity.Test.Migrator : identity.Test.Runtime,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime, ApplicationName = name
}, password);

await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration, "v091-metered-migrate"))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var migrated = await new MigrationRunner(catalog).RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true), token);
    Require(migrated.Error == MigrationError.None && migrated.Committed.Select(row => (row.Id, row.Checksum))
        .SequenceEqual(catalog.Migrations.Select(row => (row.Id, row.Checksum))), "exact fixture migration lineage");
}
await using var runtime = Connect(PostgreSqlConnectionPurpose.TestRuntime, "v091-metered-runtime");
var store = new PostgreSqlOrchestrationPersistence(runtime);
var scheduler = new DurableScheduling(store);
var now = DateTimeOffset.UtcNow;
now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
var workspace = Guid.NewGuid();
var admin = Guid.NewGuid();
var member = Guid.NewGuid();
const string route = "fixture-metered";
const string senderRole = "v091_fixture_metered";
var senderPassword = RandomNumberGenerator.GetHexString(48);
var deployment = Guid.NewGuid();
var authorityEpoch = Guid.NewGuid();
const string model = "fixture";
var qualification = new string('A', 64);
var fundingAuthority = new string('B', 64);
NpgsqlConnection FixtureConnection(string user, string secret) => new(new NpgsqlConnectionStringBuilder
{
    Host = "127.0.0.1", Port = port, Database = identity.Test.Database, Username = user, Password = secret,
    RootCertificate = ca, SslMode = SslMode.VerifyFull, RequireAuth = "ScramSHA256", Pooling = false,
    // Provisioning and lock observation use separate explicit transactions during the provider callback.
    Enlist = false, IncludeErrorDetail = false, LogParameters = false
}.ConnectionString);

async Task SetEnrollmentAsync(bool enabled)
{
    await using var provisioner = FixtureConnection("postgres", password);
    await provisioner.OpenAsync(token);
    await using var transaction = await provisioner.BeginTransactionAsync(token);
    if (enabled)
    {
        await using var create = new NpgsqlCommand($"""
            CREATE ROLE v091_fixture_metered LOGIN NOINHERIT NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION
                NOBYPASSRLS CONNECTION LIMIT 2 PASSWORD '{senderPassword}'
            """, provisioner, transaction);
        await create.ExecuteNonQueryAsync(token);
    }
    await using (var owner = new NpgsqlCommand("""
        SET LOCAL ROLE orchestrix_test_owner;
        SELECT singleton FROM orchestration.scheduler_state WHERE singleton FOR UPDATE;
        """, provisioner, transaction))
        await owner.ExecuteNonQueryAsync(token);
    if (enabled)
    {
        await using var grant = new NpgsqlCommand("""
            GRANT CONNECT ON DATABASE orchestrix_test TO v091_fixture_metered;
            GRANT USAGE ON SCHEMA orchestration TO v091_fixture_metered;
            GRANT EXECUTE ON FUNCTION orchestration.read_metered_sender_dispatch(
                uuid,uuid,text,text,uuid,uuid,bigint,uuid,uuid,text,text,text,text,text,numeric,text,timestamptz)
                TO v091_fixture_metered;
            """, provisioner, transaction);
        await grant.ExecuteNonQueryAsync(token);
    }
    var sql = enabled ? """
        INSERT INTO orchestration.metered_sender_authority
          (login_role,deployment_id,workspace_id,provider_ref,qualification_sha256,funding_authority_sha256,authority_epoch,enabled)
        VALUES ('v091_fixture_metered',$1,$2,$3,$4,$5,$6,true)
        """ : """
        UPDATE orchestration.metered_sender_authority SET enabled=false
        WHERE login_role='v091_fixture_metered' AND deployment_id=$1 AND workspace_id=$2
          AND provider_ref=$3 AND qualification_sha256=$4 AND funding_authority_sha256=$5 AND authority_epoch=$6
        """;
    await using var bind = new NpgsqlCommand(sql, provisioner, transaction);
    foreach (var argument in new object[] { deployment, workspace, route, qualification, fundingAuthority, authorityEpoch })
        bind.Parameters.Add(new NpgsqlParameter { Value = argument });
    Require(await bind.ExecuteNonQueryAsync(token) == 1, "exact dedicated fixture enrollment");
    await transaction.CommitAsync(token);
}

{
    await SetEnrollmentAsync(true);
    await using var dedicated = FixtureConnection(senderRole, senderPassword);
    await dedicated.OpenAsync(token);
    foreach (var sql in new[] { "SELECT * FROM accounting.resource_reservations",
        "UPDATE orchestration.scheduler_state SET singleton=true",
        "SELECT * FROM orchestration.metered_sender_authority" })
    {
        await using var command = new NpgsqlCommand(sql, dedicated);
        try { await command.ExecuteNonQueryAsync(token); }
        catch (PostgresException error) when (error.SqlState == "42501") { continue; }
        throw new InvalidOperationException("The dedicated identity obtained direct scheduler, reservation or enrollment access.");
    }
    Console.WriteLine("PASS dedicated database identity cannot directly read reservations or enrollment or write scheduler state");
}

var output = new ResourceKey(ResourceKind.OutputTokens);
var monetary = new ResourceKey(ResourceKind.MonetarySpend, "USD");
var workspaceAccount = CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), workspace, monetary, 10);
var providerAccount = Guid.NewGuid();
const decimal maximumUsd = 0.025m;
const string priceVersion = "fixture-price-v1";
var work = new ScheduledWork(Guid.NewGuid(), route, Guid.NewGuid().ToString("D"), null, "fixture", "r1",
    ExecutionFunding.MeteredMonetary, [new(output, 10), new(monetary, maximumUsd)], now);
var scope = new StepInputScope(workspace.ToString("D"), work.TaskId, work.WorkVersion);
var inputs = new ScheduledStepInputs(new(1, "fixture", "analysis", WorkflowMode.Analyze,
    [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch],
    [new("ready", "Ready?", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "fixture")], ["yes"])]),
    new(scope, member, member, []), "fixture",
    [new(scope, "ready", "yes", new(ContextOrigin.Repository, "fixture", now, "v1"))])
    { UsageQuote = new(priceVersion, now.AddMinutes(-1), now.AddMinutes(4), maximumUsd, true) };
Require(await store.TransactAsync(tx =>
{
    Require(tx.BootstrapWorkspace(workspace, admin) == SchedulingStatus.Applied, "workspace bootstrap");
    Require(tx.ChangeMembership(workspace, admin, member, 0, MembershipChange.Invite) == SchedulingStatus.Applied, "member invite");
    Require(tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept) == SchedulingStatus.Applied, "member acceptance");
    foreach (var level in new[] { CapacityScope.Global, CapacityScope.Provider })
    foreach (var resource in new[] { output, new ResourceKey(ResourceKind.ConcurrentExecutions) })
        Require(tx.Configure(new(Guid.NewGuid(), level, level == CapacityScope.Global ? null : route, resource, 10)).Status
            == SchedulingStatus.Applied, "capacity configured");
    Require(tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, monetary, 10)).Status == SchedulingStatus.Applied, "global USD");
    Require(tx.Configure(new(providerAccount, CapacityScope.Provider, route, monetary, 10)).Status == SchedulingStatus.Applied, "provider USD");
    Require(tx.Configure(workspaceAccount).Status == SchedulingStatus.Applied, "workspace USD");
    return tx.ChangeMemberCredit(workspace, admin, member, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 10, "fixture"));
}, token) == SchedulingStatus.Applied, "member allowance enrollment");
Require(await store.RegisterTaskAsync(new TaskMetadata(work.TaskId, null, now), token)
    == PersistenceWriteResult.Applied, "durable task registration");
try
{
    var admission = await scheduler.EnqueueWorkspaceAsync(work, inputs, token);
    Require(admission.Status == SchedulingStatus.Applied, $"qualified workspace task enqueue {admission.Status}/{admission.Reason}");
}
catch (PostgreSqlPersistenceException error)
{
    throw new InvalidOperationException($"Fixture enqueue PostgreSQL state {error.SqlState ?? "unavailable"}.", error);
}


var acquired = await scheduler.AcquireAsync(work.Id, "fixture-worker", Guid.NewGuid(), TimeSpan.FromMinutes(1), token);
Require(acquired.Status == SchedulingStatus.Applied && acquired.Job?.Lease is not null, "atomic production reservation");
var lease = acquired.Job!.Lease!;
var proposed = new ProviderDispatchBinding(workspace, member, work.Id, Guid.NewGuid(), lease.Epoch, route, model,
    ExecutionFunding.MeteredMonetary, qualification, fundingAuthority, work.WorkVersion, "");
var promptSha256 = Convert.ToHexString(SHA256.HashData("committed synthetic prompt"u8));
var context = new ExecutionContextReceipt(1, work.WorkVersion, new string('D', 64), model,
    "fixture-recipient", "analysis", new(128, 128, 10, 4), [], promptSha256);
var dispatch = new SchedulingMutation.GovernedDispatch(acquired.Job, proposed.Dispatch,
    inputs with { ContextReceipt = context });
typeof(SchedulingMutation.GovernedDispatch).GetProperty("Provider",
    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(dispatch, proposed);
Require((await store.ApplyAsync(dispatch, token)).Status == SchedulingStatus.Applied, "production dispatch commit");
var checkpoint = await store.ReadCheckpointAsync(work.Id, lease.Epoch, token);
var binding = checkpoint.Current?.ProviderDispatch ?? throw new InvalidOperationException("Missing committed dispatch.");
Require(binding.ReservationDigest.Length == 64 && checkpoint.Current?.Inputs.ContextReceipt?.PromptSha256 == promptSha256,
    "durable reservation and exact prompt commitment");

var rootHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ca)));
var options = new PostgreSqlMeteredSenderAuthorityOptions("127.0.0.1", port, identity.Test.Database, senderRole, ca,
    rootHash, authorityEpoch, deployment, workspace, qualification, fundingAuthority);
await using var sender = new PostgreSqlMeteredSenderDispatchAuthority(options, senderPassword);
var starts = 0;
Task<int> Start(CancellationToken stage)
{
    stage.ThrowIfCancellationRequested();
    return Task.FromResult(++starts);
}
Task<Task<int>?> Begin(ProviderDispatchBinding candidate, decimal amount = maximumUsd, string price = priceVersion,
    string? prompt = null)
    => sender.BeginAsync(candidate, work.TaskId, prompt ?? promptSha256, amount, price,
        DateTimeOffset.UtcNow.AddSeconds(20), Start, token);

foreach (var tampered in new[] { binding with { FundingAuthority = new string('C', 64) },
    binding with { Qualification = new string('C', 64) }, binding with { ReservationDigest = new string('C', 64) },
    binding with { Workspace = Guid.NewGuid() }, binding with { Model = "different" } })
    Require(await Begin(tampered) is null, "changed binding reached launch");
Require(await Begin(binding, maximumUsd + 0.001m) is null &&
    await Begin(binding, maximumUsd, "other-pricing") is null && starts == 0, "changed price or ceiling reached launch");
var changedPrompt = Convert.ToHexString(SHA256.HashData("different synthetic prompt"u8));
Require(await Begin(binding, prompt: changedPrompt) is null && await Begin(binding, prompt: "") is null && starts == 0,
    "changed or absent prompt digest reached launch with an otherwise exact held dispatch");
await SetPromptCommitmentAsync(null);
Require(await Begin(binding) is null && starts == 0, "missing committed prompt hash reached launch");
await SetPromptCommitmentAsync(promptSha256);
Console.WriteLine("PASS changed identity, funding, reservation, ceiling, pricing and prompt commitment refused before launch");

await using (var wrongEpoch = new PostgreSqlMeteredSenderDispatchAuthority(
    options with { AuthorityEpoch = Guid.NewGuid() }, senderPassword))
    Require(await wrongEpoch.BeginAsync(binding, work.TaskId, promptSha256, maximumUsd, priceVersion,
        DateTimeOffset.UtcNow.AddSeconds(20), Start, token) is null && starts == 0, "foreign epoch reached launch");
Require(await sender.BeginAsync(binding, work.TaskId, promptSha256, maximumUsd, priceVersion,
    DateTimeOffset.UtcNow.AddSeconds(-1), Start, token) is null && starts == 0, "expired handoff reached launch");
Console.WriteLine("PASS separately pinned epoch and current handoff deadline required");

await using var observer = FixtureConnection("postgres", password);
await observer.OpenAsync(token);
await using var locked = new NpgsqlCommand(
    "SELECT singleton FROM orchestration.scheduler_state WHERE singleton FOR UPDATE NOWAIT", observer);
var launched = await sender.BeginAsync(binding, work.TaskId, promptSha256, maximumUsd, priceVersion,
    DateTimeOffset.UtcNow.AddSeconds(20), stage =>
    {
        try { locked.ExecuteScalar(); }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return Start(stage);
        }
        throw new InvalidOperationException("The scheduler lock was absent at the synchronous launch.");
    }, token);
Require(launched is not null && await launched == 1 && starts == 1, "exact scoped metered launch refused");
Console.WriteLine("PASS exact metered dispatch launches while scheduler lock is held");

await SetProviderHoldAsync(0);
Require(await Begin(binding) is null && starts == 1, "missing provider hold reached launch");
await SetProviderHoldAsync(maximumUsd);
await SetEnrollmentAsync(false);
Require(await Begin(binding) is null && starts == 1, "withdrawn identity reached launch");
Console.WriteLine("PASS current hold loss and enrollment withdrawal refuse a second stage");
Console.WriteLine("PASS V09.1 scoped PostgreSQL metered sender authority (5 checks)");

async Task SetPromptCommitmentAsync(string? digest)
{
    await using var provisioner = FixtureConnection("postgres", password);
    await provisioner.OpenAsync(token);
    await using var transaction = await provisioner.BeginTransactionAsync(token);
    await using (var gate = new NpgsqlCommand(
        "SELECT singleton FROM orchestration.scheduler_state WHERE singleton FOR UPDATE", provisioner, transaction))
        await gate.ExecuteScalarAsync(token);
    await using var command = new NpgsqlCommand("""
        UPDATE orchestration.clarification_events
        SET payload = jsonb_set(payload, '{Inputs,ContextReceipt,PromptSha256}', coalesce(to_jsonb($1::text), 'null'::jsonb))
        WHERE job_id=$2 AND event_kind=7
        """, provisioner, transaction);
    command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text, Value = (object?)digest ?? DBNull.Value });
    command.Parameters.Add(new NpgsqlParameter { Value = binding.Job });
    Require(await command.ExecuteNonQueryAsync(token) == 1, "controlled mutation of fixture prompt commitment");
    await transaction.CommitAsync(token);
}

async Task SetProviderHoldAsync(decimal amount)
{
    await using var provisioner = FixtureConnection("postgres", password);
    await provisioner.OpenAsync(token);
    await using var transaction = await provisioner.BeginTransactionAsync(token);
    await using (var gate = new NpgsqlCommand(
        "SELECT singleton FROM orchestration.scheduler_state WHERE singleton FOR UPDATE", provisioner, transaction))
        await gate.ExecuteScalarAsync(token);
    await using var command = new NpgsqlCommand(
        "UPDATE accounting.resource_reservations SET held_amount=$1 WHERE job_id=$2 AND lease_epoch=$3 AND account_id=$4",
        provisioner, transaction);
    foreach (var value in new object[] { amount, binding.Job, binding.LeaseEpoch, providerAccount })
        command.Parameters.Add(new NpgsqlParameter { Value = value });
    Require(await command.ExecuteNonQueryAsync(token) == 1, "controlled mutation of fixture hold");
    await transaction.CommitAsync(token);
}

static void Require(bool passed, string message)
{
    if (!passed) throw new InvalidOperationException(message);
}
