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

if (args is not [var portText, var ca] || !int.TryParse(portText, out var port) || !File.Exists(ca))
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

await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration, "v091-binding-migrate"))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var migrated = await new MigrationRunner(catalog).RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true), token);
    Require(migrated.Error == MigrationError.None && migrated.Committed.Select(row => (row.Id, row.Checksum))
        .SequenceEqual(catalog.Migrations.Select(row => (row.Id, row.Checksum))), "exact fixture migration lineage");
}
await using var runtime = Connect(PostgreSqlConnectionPurpose.TestRuntime, "v091-binding-runtime");
var store = new PostgreSqlOrchestrationPersistence(runtime);
var scheduler = new DurableScheduling(store);
var now = DateTimeOffset.UtcNow;
now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
var workspace = Guid.NewGuid();
var admin = Guid.NewGuid();
var member = Guid.NewGuid();
const string route = "fixture-subscription";
const string senderRole = "v091_fixture_sender";
var senderPassword = RandomNumberGenerator.GetHexString(48);
var deployment = Guid.NewGuid();
var authorityEpoch = Guid.NewGuid();
const string model = "fixture";
var qualification = new string('A', 64);
var variant = Environment.GetEnvironmentVariable("CONFLUXOR_QUALIFIED_INTENT_FIXTURE");
var engineeringScopeTest = variant == "engineering-scope";
var scopedTest = variant == "scoped" || engineeringScopeTest;
NpgsqlConnection FixtureConnection(string user, string secret) => new(new NpgsqlConnectionStringBuilder
{
    Host = "127.0.0.1", Port = port, Database = identity.Test.Database, Username = user, Password = secret,
    RootCertificate = ca, SslMode = SslMode.VerifyFull, RequireAuth = "ScramSHA256", Pooling = false,
    // Provisioning and lock observation use separate explicit transactions during the provider callback.
    Enlist = false, IncludeErrorDetail = false, LogParameters = false
}.ConnectionString);

async Task SetEnrollmentAsync(bool enabled, Func<int, Task>? beforeCommit = null)
{
    await using var provisioner = FixtureConnection("postgres", password);
    await provisioner.OpenAsync(token);
    await using var transaction = await provisioner.BeginTransactionAsync(token);
    if (enabled)
    {
        await using var create = new NpgsqlCommand($"""
            CREATE ROLE v091_fixture_sender LOGIN NOINHERIT NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION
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
            GRANT CONNECT ON DATABASE orchestrix_test TO v091_fixture_sender;
            GRANT USAGE ON SCHEMA orchestration TO v091_fixture_sender;
            GRANT EXECUTE ON FUNCTION orchestration.read_subscription_sender_dispatch(
                uuid,uuid,text,text,uuid,uuid,bigint,uuid,uuid,text,text,text,text,timestamptz)
                TO v091_fixture_sender;
            """, provisioner, transaction);
        await grant.ExecuteNonQueryAsync(token);
    }
    var sql = enabled ? """
        INSERT INTO orchestration.subscription_sender_authority
          (login_role,deployment_id,workspace_id,provider_ref,qualification_sha256,authority_epoch,enabled)
        VALUES ('v091_fixture_sender',$1,$2,$3,$4,$5,true)
        """ : """
        UPDATE orchestration.subscription_sender_authority SET enabled=false
        WHERE login_role='v091_fixture_sender' AND deployment_id=$1 AND workspace_id=$2
          AND provider_ref=$3 AND qualification_sha256=$4 AND authority_epoch=$5
        """;
    await using var bind = new NpgsqlCommand(sql, provisioner, transaction);
    foreach (var argument in new object[] { deployment, workspace, route, qualification, authorityEpoch })
        bind.Parameters.Add(new NpgsqlParameter { Value = argument });
    Require(await bind.ExecuteNonQueryAsync(token) == 1, "exact dedicated fixture enrollment");
    if (beforeCommit is not null)
        await beforeCommit(provisioner.ProcessID);
    await transaction.CommitAsync(token);
}

if (scopedTest)
{
    await SetEnrollmentAsync(true);
    await using var dedicated = FixtureConnection(senderRole, senderPassword);
    await dedicated.OpenAsync(token);
    foreach (var sql in new[] { "SELECT * FROM accounting.resource_reservations",
        "UPDATE orchestration.scheduler_state SET singleton=true",
        "SELECT * FROM orchestration.subscription_sender_authority" })
    {
        await using var command = new NpgsqlCommand(sql, dedicated);
        try { await command.ExecuteNonQueryAsync(token); }
        catch (PostgresException error) when (error.SqlState == "42501") { continue; }
        throw new InvalidOperationException("The dedicated identity obtained direct scheduler, reservation or enrollment access.");
    }
    Console.WriteLine("PASS dedicated database identity cannot directly read reservations or enrollment or write scheduler state");
}

var output = new ResourceKey(ResourceKind.OutputTokens);
var work = new ScheduledWork(Guid.NewGuid(), route, Guid.NewGuid().ToString("D"), null, "fixture", "r1",
    ExecutionFunding.Subscription, [new(output, 10)], now);
var scope = new StepInputScope(workspace.ToString("D"), work.TaskId, work.WorkVersion);
var inputs = new ScheduledStepInputs(new(1, "fixture", "analysis", WorkflowMode.Analyze,
    [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch],
    [new("ready", "Ready?", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "fixture")], ["yes"])]),
    new(scope, member, member, []), "fixture",
    [new(scope, "ready", "yes", new(ContextOrigin.Repository, "fixture", now, "v1"))])
    { UsageQuote = new("included", now.AddMinutes(-1), now.AddMinutes(4), 1, true) };
Require(await store.TransactAsync(tx =>
{
    Require(tx.BootstrapWorkspace(workspace, admin) == SchedulingStatus.Applied, "workspace bootstrap");
    Require(tx.ChangeMembership(workspace, admin, member, 0, MembershipChange.Invite) == SchedulingStatus.Applied, "member invite");
    Require(tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept) == SchedulingStatus.Applied, "member acceptance");
    foreach (var level in new[] { CapacityScope.Global, CapacityScope.Provider })
    foreach (var resource in new[] { output, new ResourceKey(ResourceKind.ConcurrentExecutions) })
        Require(tx.Configure(new(Guid.NewGuid(), level, level == CapacityScope.Global ? null : route, resource, 10)).Status
            == SchedulingStatus.Applied, "capacity configured");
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

var starts = 0;
var clock = new AuthorityWatchClock();
var provider = new FixtureProvider(route, async (request, ct) =>
{
    var binding = request.DurableProviderDispatch ?? throw new InvalidOperationException("Missing production commitment.");
    var checkpoint = await store.ReadCheckpointAsync(binding.Job, binding.LeaseEpoch, ct);
    var lease = checkpoint.Job?.Lease ?? throw new InvalidOperationException("Missing durable lease.");
    Require(checkpoint.Current?.ProviderDispatch == binding && binding.Job == work.Id && binding.Workspace == workspace &&
        binding.Principal == member && binding.Qualification == qualification && binding.Model == model &&
        binding.Funding == ExecutionFunding.Subscription && binding.ReservationDigest.Length == 64 &&
        checkpoint.Reservations.Any(row => row.Held > 0), "provider sees exact committed booking and reservation digest");
    Console.WriteLine("PASS ordinary governed scheduling supplies the persisted subscription binding without an outcome authority");

    var check = new SubscriptionInputDispatchCheck(route, SubscriptionInputLimits.Default, 1, 16)
        { CommittedDispatch = binding, PromptSha256 = Convert.ToHexString(SHA256.HashData("fixture"u8)) };
    foreach (var tampered in new[] { binding with { ReservationDigest = new string('0', 64) },
        binding with { Qualification = new string('B', 64) }, binding with { Principal = Guid.NewGuid() } })
        Require(await store.BeginSubscriptionInputHandoffAsync(lease, binding.Dispatch,
            check with { CommittedDispatch = tampered }, Start, ct) is null && starts == 0, "tampered binding reached transport");
    Console.WriteLine("PASS PostgreSQL refuses changed reservation, principal and qualification before transport");

    try
    {
        await ExecutionRequest.ForPureInference("fixture", model).StartSubscriptionProviderOperationAsync(check, Start, ct);
        throw new InvalidOperationException("An ungoverned request reached the committed sender boundary.");
    }
    catch (Exception denied) when (denied.GetType().FullName == "Confluxor.Core.Scheduling.ProviderHandoffDeniedException")
    {
        Require(starts == 0, "unguarded request invoked transport before refusal");
    }
    Console.WriteLine("PASS request without a scheduler-owned handoff cannot use a committed dispatch check");

    if (scopedTest)
    {
        var rootHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ca)));
        await using var sender = new PostgreSqlSenderDispatchAuthority(
            new("127.0.0.1", port, identity.Test.Database, senderRole, ca, rootHash, authorityEpoch), senderPassword);
        var scoped = check with { Deployment = deployment };
        var until = DateTimeOffset.UtcNow.AddSeconds(20);
        var transmitted = 0;
        Task<int> Send(CancellationToken launch)
        {
            launch.ThrowIfCancellationRequested();
            return Task.FromResult(++transmitted);
        }

        var observed = await sender.BeginAsync(binding, task: work.TaskId, scoped, until, Send, token);
        Require(observed is not null && await observed == 1, "exact signed-scope definer read authorizes transport callback");
        Console.WriteLine("PASS scoped authority reads the exact committed reservation and starts under the production scheduler lock");
        foreach (var changed in new[] { binding with { ReservationDigest = new string('0', 64) },
            binding with { Workspace = Guid.NewGuid() }, binding with { Dispatch = Guid.NewGuid() } })
            Require(await sender.BeginAsync(changed, work.TaskId, scoped with { CommittedDispatch = changed },
                until, Send, token) is null && transmitted == 1, "forged or foreign committed identity started transport");
        Require(await sender.BeginAsync(binding, work.TaskId, scoped, DateTimeOffset.UtcNow.AddSeconds(-1), Send, token) is null &&
            transmitted == 1, "expired authority started transport");
        Require(await sender.BeginAsync(binding, work.TaskId, scoped with { PromptSha256 = new string('0', 64) },
            until, Send, token) is null && transmitted == 1, "changed exact prompt started transport");
        Require(await sender.BeginAsync(binding, work.TaskId, scoped with { PromptSha256 = null },
            until, Send, token) is null && transmitted == 1, "missing committed prompt started transport");
        Console.WriteLine("PASS scoped entry refuses forged reservation, foreign workspace, changed dispatch and expired authority");

        if (engineeringScopeTest)
        {
            // These checks commit corrupt rows, then restore them. The scheduler's one-second authority watch would
            // rightly stop this invocation meanwhile, so its next poll waits and reads the restored rows instead.
            clock.Hold();
            try
            {
                await EngineeringScopeChecks.RunAsync(() => FixtureConnection("postgres", password),
                    () => FixtureConnection(senderRole, senderPassword), binding, work.TaskId, deployment, authorityEpoch, token);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Engineering projection fixture: {error.GetType().Name} ({(error as PostgresException)?.SqlState}). {error.StackTrace}");
                throw;
            }
            finally
            {
                clock.Release();
            }
        }

        Task<Task<int>?>? concurrentLaunch = null;
        await SetEnrollmentAsync(false, async blocker =>
        {
            concurrentLaunch = sender.BeginAsync(binding, work.TaskId, scoped, until, Send, token);
            await using var observer = FixtureConnection("postgres", password);
            await observer.OpenAsync(token);
            using var observation = CancellationTokenSource.CreateLinkedTokenSource(token);
            observation.CancelAfter(TimeSpan.FromSeconds(1));
            await using var waiting = new NpgsqlCommand("""
                SELECT EXISTS (SELECT 1 FROM pg_stat_activity a
                  WHERE a.usename='v091_fixture_sender' AND $1=ANY(pg_blocking_pids(a.pid)))
                """, observer);
            waiting.Parameters.Add(new NpgsqlParameter<int> { TypedValue = blocker });
            while (await waiting.ExecuteScalarAsync(observation.Token) is not true)
                await Task.Delay(15, observation.Token);
            Require(!concurrentLaunch.IsCompleted && transmitted == 1, "transport started while recipient authority was being withdrawn");
        });
        Require(concurrentLaunch is not null && await concurrentLaunch is null && transmitted == 1,
            "revoked sender enrollment started transport");
        Console.WriteLine("PASS enrollment revocation serialized before a competing sender launch and refused the original reservation");
    }

    var accepted = await store.BeginSubscriptionInputHandoffAsync(lease, binding.Dispatch, check, Start, ct);
    Require(accepted is not null && await accepted == 1 && starts == 1, "current exact binding may begin once");
    Console.WriteLine("PASS current exact reservation passes the actual PostgreSQL launch fence");

    Require(await store.TransactAsync(tx => tx.ChangeMembership(workspace, admin, member, 2, MembershipChange.Disable), ct)
        == SchedulingStatus.Applied, "fixture withdrawal");
    Require(await store.BeginSubscriptionInputHandoffAsync(lease, binding.Dispatch, check, Start, token) is null && starts == 1,
        "committed binding retained authority after withdrawal");
    Console.WriteLine("PASS authority withdrawal fences the same previously committed reservation before transport");
    return new(ExecutionStatus.UnknownProviderOutcome, null, null, null, TimeSpan.Zero, null);

    Task<int> Start(CancellationToken launch)
    {
        launch.ThrowIfCancellationRequested();
        return Task.FromResult(Interlocked.Increment(ref starts));
    }
}, now);
await using var registry = new ProviderRegistry();
registry.Register(provider.Capabilities, true, _ => Task.FromResult<IProviderCapabilitySource>(provider),
    null, null, null, qualification);
var run = new CoordinatedExecutionRequest(route, work.TaskId, ExecutionRequest.ForPureInference("fixture", model) with
    { ContextReceipt = new(1, "fixture", new string('F', 64), model, route, "analyze", new(64, 64, 10, 1), [], new string('0', 64)) },
    new(ExecutionMode.PureInference), new() { AllowedModes = [ExecutionMode.PureInference] },
    new() { MaximumOutputTokens = 10 }, new() { SubscriptionInference = true, RequireNoUsageCreditConsumption = true },
    new() { OutputTokens = 10 }, TimeSpan.FromSeconds(10));
var result = await new ScheduledExecution(scheduler, store, registry, new Resolver(run), clock)
    .RunAsync(work.Id, "fixture", TimeSpan.FromSeconds(35), token);
Require(starts == 1 && (await store.ReadCheckpointAsync(work.Id, 0, token)).Job?.State == ScheduledState.ReconciliationRequired,
    $"expected one call with unresolved original exposure, actual {starts}/{result.Scheduling.Status}/{result.Execution?.Reason}");
Console.WriteLine("PASS uncertain provider outcome retains original exposure");
Console.WriteLine(engineeringScopeTest ? "PASS V09.1 committed subscription dispatch (20 checks)" :
    scopedTest ? "PASS V09.1 committed subscription dispatch (10 checks)" :
    "PASS V09.1 committed subscription dispatch (6 checks)");

static void Require(bool value, string assertion)
{
    if (!value) throw new InvalidOperationException(assertion);
}

sealed class Resolver(CoordinatedExecutionRequest request) : IGovernedScheduledExecutionResolver
{
    public Task<ScheduledStepInputs> ResolveInputsAsync(ScheduledWork work, ClarificationEvent? checkpoint,
        CancellationToken token) => Task.FromResult(checkpoint!.Inputs);
    public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, CancellationToken token) =>
        Task.FromResult<CoordinatedExecutionRequest?>(null);
    public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, ScheduledStepInputs inputs,
        CancellationToken token) => Task.FromResult<CoordinatedExecutionRequest?>(request);
}

sealed class FixtureProvider(string id, Func<ExecutionRequest, CancellationToken, Task<ExecutionResult>> act, DateTimeOffset now)
    : IProviderCapabilitySource, IExecutionProvider, IQuotaDiscovery, IProviderHealthCheck
{
    public ProviderCapabilities Capabilities { get; } = new(id,
        ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, CapabilitySupport.Supported),
        CapabilitySupport.Unsupported, CapabilitySupport.Supported, CapabilitySupport.Supported,
        CapabilitySupport.Unsupported, CapabilitySupport.Unsupported, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
        ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty
            .Add(ToolIsolationGuarantee.BlocksAllToolExecution, CapabilitySupport.Supported)
            .Add(ToolIsolationGuarantee.BlocksExternalDataDisclosure, CapabilitySupport.Supported)
            .Add(ToolIsolationGuarantee.BlocksExternalSideEffects, CapabilitySupport.Supported))
        { Funding = ExecutionFunding.Subscription, PreventsAdditionalUsageCredits = CapabilitySupport.Supported };
    public Task<ProviderHealth> CheckHealthAsync(CancellationToken token) => Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy));
    public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken token) => act(request, token);
    public Task<QuotaSnapshot> ReadQuotaAsync(CancellationToken token) =>
        Task.FromResult(new QuotaSnapshot(true, new(Primary: new(10, 60, now.AddMinutes(40)), Credits: new(0, false, false),
            SpendControlReached: false), ImmutableDictionary<string, RateLimitBucket>.Empty, null) { ObservedAt = now });
}

sealed class AuthorityWatchClock : TimeProvider
{
    private volatile TaskCompletionSource? held;

    public void Hold() => held = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release()
    {
        var gate = held;
        held = null;
        gate?.TrySetResult();
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        System.CreateTimer(value =>
        {
            if (dueTime == TimeSpan.FromSeconds(1) && held is { } gate)
                gate.Task.ContinueWith(_ => callback(value), TaskScheduler.Default);
            else
                callback(value);
        }, state, dueTime, period);
}
