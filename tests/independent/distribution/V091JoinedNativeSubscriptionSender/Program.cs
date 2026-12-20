using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Confluxor.Worker.Inference;
using Npgsql;

if (!OperatingSystem.IsMacOS()) return 77;
if (args is ["--crash-worker", var childPort, var childCa, var childConfiguration, var childJob])
    return await RunCrashWorkerAsync(int.Parse(childPort), childCa, childConfiguration, Guid.Parse(childJob));
if (args is not [var portText, var ca, var serverEvidence] || !int.TryParse(portText, out int port) ||
    !File.Exists(ca) || !File.Exists(serverEvidence))
    throw new ArgumentException("The disposable PostgreSQL listener, trust root and server evidence are required.");
string password = Console.ReadLine() ?? throw new InvalidOperationException("The disposable database password is required.");
string custody = Environment.GetEnvironmentVariable("CONFLUXOR_ENGINEERING_CUSTODY")
    ?? throw new InvalidOperationException("Persistent engineering custody is required.");
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(100));
var token = deadline.Token;
var identity = PostgreSqlDeploymentIdentity.Orchestrix;
await using (var migration = ConnectionSource(PostgreSqlConnectionPurpose.TestMigration, identity.Test.Migrator))
{
    var catalog = MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1);
    var result = await new MigrationRunner(catalog).RunAsync(migration,
        new(MigrationAction.Apply, AllowMigration: true), token);
    Require(result.Error == MigrationError.None && result.Committed.Select(x => (x.Id, x.Checksum))
        .SequenceEqual(catalog.Migrations.Select(x => (x.Id, x.Checksum))), "exact disposable PostgreSQL migration lineage");
}

await using var runtime = ConnectionSource(PostgreSqlConnectionPurpose.TestRuntime, identity.Test.Runtime);
var store = new PostgreSqlOrchestrationPersistence(runtime);
var scheduler = new DurableScheduling(store);
var workspace = Guid.NewGuid();
var admin = Guid.NewGuid();
var member = Guid.NewGuid();
var deployment = Guid.NewGuid();
var senderEpoch = Guid.NewGuid();
const string senderRole = "v091_joined_sender";
const string provider = "joined-subscription";
const string model = "fixture-model";
const string prompt = "Confirm the bounded synthetic check.";
string senderPassword = RandomNumberGenerator.GetHexString(48);
using var native = new NativeFixture(custody, ca, port, identity.Test.Database, senderRole, senderPassword,
    provider, model, deployment, senderEpoch);
var gateway = native.Gateway;
await using var concreteAuthority = new PostgreSqlSenderDispatchAuthority(native.Selection.DatabaseOptions, senderPassword);
var wire = OpenAiResponsesProvider.SubscriptionPayload(model, prompt);
int sends = 0;
bool truncate = false;
await using var listener = DedicatedSubscriptionNativeHost.Build(native.Selection, concreteAuthority,
    (endpoint, policy) =>
    {
        Require(endpoint == gateway.DedicatedSubscriptionRoute.Endpoint && policy == "tls13", "bounded fake provider selection");
        return new SyntheticProvider(endpoint, wire, model, () => Interlocked.Increment(ref sends), () => Volatile.Read(ref truncate));
    });
native.Selection.RequireUnusedSocket();
await listener.StartAsync(token);
using var frontend = await DedicatedSubscriptionNativeHost.StartMacIngressAsync(native.Selection, native.Selection.MacSocket!, token);
await using var registry = new ProviderRegistry();
gateway.Register(registry);
try
{
    // Prove the real Worker's HTTPS stack reaches the private receiver before adjudicating database denials.
    using (var transport = new GatewayInferenceProvider(gateway, registry.ListRegistered().Single().Capabilities).CreateTransport())
    using (var client = new HttpClient(transport))
    {
        var verify = transport.SslOptions.RemoteCertificateValidationCallback!;
        transport.SslOptions.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) =>
        {
            bool trusted = verify(sender, certificate, chain, errors);
            if (!trusted)
                Console.Error.WriteLine($"Synthetic loopback certificate validation: {errors}; " +
                    string.Join(", ", chain?.ChainStatus.Select(item => item.Status) ?? []));
            return trusted;
        };
        using var denied = await client.PostAsync(gateway.Endpoint,
            new StringContent("null", System.Text.Encoding.UTF8, "application/json"), token);
        Require(denied.StatusCode == System.Net.HttpStatusCode.Forbidden, "native HTTPS handshake or authentication refusal");
    }
    Environment.SetEnvironmentVariable(gateway.CredentialVariable, native.SerializedHandoffCredential);
    await CreateEnrollmentAsync();
    await BootstrapAsync();
    var refused = await RunAsync();
    Require(refused.Result.Execution?.ProviderStatus is ExecutionStatus.AuthenticationUnavailable &&
        sends == 0 && !Directory.EnumerateFileSystemEntries(native.Ledger).Any(), $"foreign qualification fence: {Describe(refused.Result)}");
    Console.WriteLine("PASS wrong scoped PostgreSQL qualification prevents claim and transport on the native HTTPS handoff");

    await ChangeEnrollmentAsync("qualification_sha256", gateway.EvidenceDigest);
    var accepted = await RunAsync();
    Require(accepted.Result.Execution is { ProviderStatus: ExecutionStatus.Succeeded, FinalResponse: "synthetic proof" } &&
        sends == 1 && Directory.EnumerateDirectories(native.Ledger).Select(Path.GetFileName)
            .SequenceEqual([$"{accepted.Job:N}.inference-permit"]), $"exact booking reaches one bounded synthetic provider effect: {Describe(accepted.Result)}");
    Console.WriteLine("PASS ordinary committed dispatch traverses native TLS and scoped PostgreSQL and returns one synthetic provider result");

    // The scoped client closes its nonpooled connection at the launch boundary.
    // Server-side authorization evidence survives and identifies the authenticated role and actual TLS version.
    Require(File.ReadLines(serverEvidence).Any(line => line.Contains(
        "connection authorized: user=v091_joined_sender database=orchestrix_test application_name=ConfluxorSubscriptionSender",
        StringComparison.Ordinal) && line.Contains("SSL enabled (protocol=TLSv1.3,", StringComparison.Ordinal)),
        "the native receiver used the separate scoped role over PostgreSQL TLS 1.3");
    Console.WriteLine("PASS PostgreSQL independently reports TLS 1.3 on the dedicated sender role");

    await ChangeEnrollmentAsync("enabled", false);
    var withdrawn = await RunAsync();
    Require(withdrawn.Result.Execution?.ProviderStatus is ExecutionStatus.AuthenticationUnavailable &&
        sends == 1 && Directory.EnumerateDirectories(native.Ledger).Select(Path.GetFileName)
            .SequenceEqual([$"{accepted.Job:N}.inference-permit"]), $"authority withdrawal preserves original claim and refuses new send: {Describe(withdrawn.Result)}");
    Console.WriteLine("PASS withdrawn scoped authority refuses a second native HTTPS launch without consuming its claim");

    await ChangeEnrollmentAsync("enabled", true);
    Volatile.Write(ref truncate, true);
    var interrupted = await RunAsync(replay: true);
    var uncertain = await store.ReadEngineeringRunAsync(interrupted.Job, token);
    var snapshot = await store.ReadAsync(token);
    var holds = snapshot.Reservations.Where(row => row.JobId == interrupted.Job).ToArray();
    Require(sends == 2 && uncertain.Job is { State: ScheduledState.ReconciliationRequired, TerminalConfirmed: false } &&
        holds.Length > 0 && holds.All(row => row.Actual is null && row.Held == row.Reserved) &&
        File.Exists(Path.Combine(native.Ledger, $"{interrupted.Job:N}.inference-permit", "request.sha256")),
        "the truncated native stream preserves its consumed permit, unresolved usage and original reservations");
    Console.WriteLine("PASS truncated native SSE keeps the exact consumed permit and unknown usage across scheduler reopen");

    Volatile.Write(ref truncate, false);
    await VerifyCrashBeforeSettlementAsync();
    Console.WriteLine("PASS native Worker crash fences replay before lease expiry and retains the consumed permit and exposure after recovery");
}
finally
{
    Environment.SetEnvironmentVariable(gateway.CredentialVariable, null);
    if (!frontend.HasExited) frontend.Kill();
    await listener.StopAsync();
}
Console.WriteLine("PASS V09.1 joined native subscription authority (6 checks)");
return 0;

PostgreSqlConnectionSource ConnectionSource(PostgreSqlConnectionPurpose purpose, string username) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, RootCertificateFile = ca, Database = identity.Test.Database, Username = username,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime, ApplicationName = "joined-native-fixture"
}, password);

NpgsqlConnection OwnerConnection() => new(new NpgsqlConnectionStringBuilder
{
    Host = "127.0.0.1", Port = port, Database = identity.Test.Database, Username = "postgres", Password = password,
    RootCertificate = ca, SslMode = SslMode.VerifyFull, RequireAuth = "ScramSHA256", Pooling = false, IncludeErrorDetail = false
}.ConnectionString);

async Task CreateEnrollmentAsync()
{
    await using var connection = OwnerConnection();
    await connection.OpenAsync(token);
    // The only formatted SQL value is a freshly generated hex secret for this disposable role.
    await using (var role = new NpgsqlCommand($"""
        CREATE ROLE v091_joined_sender LOGIN NOINHERIT NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION
            NOBYPASSRLS CONNECTION LIMIT 2 PASSWORD '{senderPassword}'
        """, connection))
        await role.ExecuteNonQueryAsync(token);
    await using var transaction = await connection.BeginTransactionAsync(token);
    await using (var grants = new NpgsqlCommand("""
        SET LOCAL ROLE orchestrix_test_owner;
        GRANT CONNECT ON DATABASE orchestrix_test TO v091_joined_sender;
        GRANT USAGE ON SCHEMA orchestration TO v091_joined_sender;
        GRANT EXECUTE ON FUNCTION orchestration.read_subscription_sender_dispatch(
            uuid,uuid,text,text,uuid,uuid,bigint,uuid,uuid,text,text,text,text,timestamptz)
            TO v091_joined_sender;
        SELECT singleton FROM orchestration.scheduler_state WHERE singleton FOR UPDATE;
        """, connection, transaction))
        await grants.ExecuteNonQueryAsync(token);
    await using var binding = new NpgsqlCommand("""
        INSERT INTO orchestration.subscription_sender_authority
            (login_role,deployment_id,workspace_id,provider_ref,qualification_sha256,authority_epoch,enabled)
        VALUES ('v091_joined_sender',$1,$2,$3,$4,$5,true)
        """, connection, transaction);
    foreach (var value in new object[] { deployment, workspace, provider, new string('B', 64), senderEpoch })
        binding.Parameters.Add(new NpgsqlParameter { Value = value });
    Require(await binding.ExecuteNonQueryAsync(token) == 1, "disposable enrollment inserted");
    await transaction.CommitAsync(token);
}

async Task ChangeEnrollmentAsync(string column, object value)
{
    await using var connection = OwnerConnection();
    await connection.OpenAsync(token);
    await using var transaction = await connection.BeginTransactionAsync(token);
    await using (var fence = new NpgsqlCommand("""
        SET LOCAL ROLE orchestrix_test_owner;
        SELECT singleton FROM orchestration.scheduler_state WHERE singleton FOR UPDATE
        """, connection, transaction))
        await fence.ExecuteNonQueryAsync(token);
    var sql = column == "qualification_sha256"
        ? "UPDATE orchestration.subscription_sender_authority SET qualification_sha256=$1"
        : "UPDATE orchestration.subscription_sender_authority SET enabled=$1";
    await using var command = new NpgsqlCommand(sql + " WHERE login_role='v091_joined_sender' AND authority_epoch=$2",
        connection, transaction);
    command.Parameters.Add(new NpgsqlParameter { Value = value });
    command.Parameters.Add(new NpgsqlParameter { Value = senderEpoch });
    Require(await command.ExecuteNonQueryAsync(token) == 1, "exact disposable enrollment changed");
    await transaction.CommitAsync(token);
}

async Task BootstrapAsync()
{
    var output = new ResourceKey(ResourceKind.OutputTokens);
    Require(await store.TransactAsync(tx =>
    {
        Require(tx.BootstrapWorkspace(workspace, admin) == SchedulingStatus.Applied, "workspace created");
        Require(tx.ChangeMembership(workspace, admin, member, 0, MembershipChange.Invite) == SchedulingStatus.Applied,
            "member invited");
        Require(tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept) == SchedulingStatus.Applied,
            "member accepted");
        foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
        foreach (var resource in new[] { output, new ResourceKey(ResourceKind.ConcurrentExecutions) })
            Require(tx.Configure(new(Guid.NewGuid(), scope, scope == CapacityScope.Global ? null : provider, resource, 100)).Status ==
                SchedulingStatus.Applied, "capacity configured");
        return tx.ChangeMemberCredit(workspace, admin, member,
            new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 100, "disposable fixture"));
    }, token) == SchedulingStatus.Applied, "member allowance enrolled");
}

async Task<ScheduledWork> PrepareAsync()
{
    var now = DateTimeOffset.UtcNow;
    now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    var work = new ScheduledWork(Guid.NewGuid(), provider, Guid.NewGuid().ToString("D"), null, "fixture", "r1",
        ExecutionFunding.Subscription, [new(new(ResourceKind.OutputTokens), 10)], now);
    var scope = new StepInputScope(workspace.ToString("D"), work.TaskId, work.WorkVersion);
    var inputs = new ScheduledStepInputs(new(1, "fixture", "analysis", WorkflowMode.Analyze,
        [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch],
        [new("ready", "Ready?", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "fixture")], ["yes"])]),
        new(scope, member, member, []), "fixture",
        [new(scope, "ready", "yes", new(ContextOrigin.Repository, "fixture", now, "v1"))])
    { UsageQuote = new("included", now.AddMinutes(-1), now.AddMinutes(4), 1, true) };
    Require(await store.RegisterTaskAsync(new TaskMetadata(work.TaskId, null, now), token) ==
        PersistenceWriteResult.Applied, "durable task registered");
    Require((await scheduler.EnqueueWorkspaceAsync(work, inputs, token)).Status == SchedulingStatus.Applied, "workspace task enqueued");
    return work;
}

async Task<(Guid Job, ScheduledExecutionResult Result)> RunAsync(bool replay = false)
{
    var work = await PrepareAsync();
    var request = Request(gateway, work.TaskId);
    var coordinated = new ScheduledExecution(scheduler, store, registry, new Resolver(request), TimeProvider.System);
    var result = await coordinated.RunAsync(work.Id, "fixture-worker", TimeSpan.FromSeconds(25), token);
    if (replay)
    {
        var reopened = new PostgreSqlOrchestrationPersistence(runtime);
        var restarted = new ScheduledExecution(new DurableScheduling(reopened), reopened, registry,
            new Resolver(request), TimeProvider.System);
        var initialSends = sends;
        var repeated = await restarted.RunAsync(work.Id, "fixture-reopened-worker", TimeSpan.FromSeconds(25), token);
        Require(sends == initialSends && repeated.Execution is null, "reopening the uncertain stage must send nothing");
    }
    return (work.Id, result);
}

async Task VerifyCrashBeforeSettlementAsync()
{
    var work = await PrepareAsync();
    var start = new ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
    foreach (var argument in new[] { typeof(Resolver).Assembly.Location, "--crash-worker", portText, ca,
                 native.ConfigurationDirectory, work.Id.ToString("D") })
        start.ArgumentList.Add(argument);
    using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the disposable Worker.");
    var expectedSends = sends + 1;
    ScheduledJob? inFlight;
    try
    {
        await child.StandardInput.WriteLineAsync(password);
        await child.StandardInput.WriteLineAsync(native.SerializedHandoffCredential);
        child.StandardInput.Close();
        Require(await child.StandardOutput.ReadLineAsync(token) == "native-result-before-settlement",
            "the Worker received the real sender outcome before its settlement write");
        inFlight = (await store.ReadEngineeringRunAsync(work.Id, token)).Job;
        Require(inFlight is { State: ScheduledState.Dispatching, DispatchId: not null, LeaseExpiresAt: not null, TerminalConfirmed: false } &&
            sends == expectedSends && File.Exists(Path.Combine(native.Ledger, $"{work.Id:N}.inference-permit", "request.sha256")),
            "the real sender consumed exactly one permit and the Worker still owns its durable dispatch");
    }
    finally
    {
        if (!child.HasExited) child.Kill();
        await child.WaitForExitAsync(token);
    }
    Require(child.ExitCode != 0, "the disposable Worker was interrupted rather than settled");
    var dispatch = inFlight!;
    var reopened = new PostgreSqlOrchestrationPersistence(runtime);
    var reopenedScheduler = new DurableScheduling(reopened);
    var restarted = new ScheduledExecution(reopenedScheduler, reopened, registry, new Resolver(Request(gateway, work.TaskId)), TimeProvider.System);
    var before = await reopened.ReadAsync(token);
    var held = before.Reservations.Where(row => row.JobId == work.Id).OrderBy(row => row.AccountId).ToArray();
    Require(held.Length > 0 && held.All(row => row.Actual is null && row.Held == row.Reserved),
        "all original legacy holds remain unsettled after the process crash");
    var repeated = await restarted.RunAsync(work.Id, "fixture-before-lease-expiry", TimeSpan.FromSeconds(25), token);
    Require(repeated is { Scheduling: { Status: SchedulingStatus.Denied, Reason: SchedulingReason.NotEligible }, Execution: null } &&
        sends == expectedSends, $"the scheduler lease fences pre-expiry replay: {Describe(repeated)}");
    var remaining = dispatch.LeaseExpiresAt!.Value - DateTimeOffset.UtcNow;
    if (remaining > TimeSpan.Zero) await Task.Delay(remaining + TimeSpan.FromMilliseconds(50), token);
    Require(await reopenedScheduler.RecoverAsync(token) > 0, "recover the expired dispatch under the scheduler lock");
    var recovered = (await reopened.ReadEngineeringRunAsync(work.Id, token)).Job;
    var after = await reopened.ReadAsync(token);
    Require(recovered is { State: ScheduledState.ReconciliationRequired, Reason: SchedulingReason.UncertainDispatch, TerminalConfirmed: false } &&
        recovered.DispatchId == dispatch.DispatchId && held.SequenceEqual(after.Reservations.Where(row => row.JobId == work.Id)
            .OrderBy(row => row.AccountId)) && sends == expectedSends,
        "lease recovery keeps the exact original dispatch and holds without another send");
    var afterExpiry = await restarted.RunAsync(work.Id, "fixture-after-lease-expiry", TimeSpan.FromSeconds(25), token);
    Require(afterExpiry.Execution is null && sends == expectedSends, "post-expiry replay also sends nothing");
}

static async Task<int> RunCrashWorkerAsync(int port, string ca, string configuration, Guid job)
{
    AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
    var password = Console.ReadLine() ?? throw new InvalidOperationException("Disposable database password required.");
    var handoff = Console.ReadLine() ?? throw new InvalidOperationException("Synthetic handoff credential required.");
    var deployment = PostgreSqlDeploymentIdentity.Orchestrix;
    await using var runtime = new PostgreSqlConnectionSource(new(PostgreSqlConnectionPurpose.TestRuntime,
        PostgreSqlTlsMode.VerifyFull, deployment, PostgreSqlMigrationLineage.PortableV1)
    {
        Host = "127.0.0.1", Port = port, RootCertificateFile = ca, Database = deployment.Test.Database,
        Username = deployment.Test.Runtime, RequireDecisionRetention = true, ApplicationName = "joined-native-crash-worker"
    }, password);
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
    var token = deadline.Token;
    var store = new PostgreSqlOrchestrationPersistence(runtime);
    var work = (await store.ReadEngineeringRunAsync(job, token)).Job?.Work
        ?? throw new InvalidOperationException("The crash fixture job is missing.");
    var gateway = QualifiedGateway.Load(File.ReadAllBytes(Path.Combine(configuration, "qualification.json")),
        File.ReadAllBytes(Path.Combine(configuration, "qualification.der")), TimeProvider.System, null);
    Environment.SetEnvironmentVariable(gateway.CredentialVariable, handoff);
    await using var registry = new ProviderRegistry();
    gateway.Register(registry);
    var worker = new ScheduledExecution(new DurableScheduling(store), store, registry, new Resolver(Request(gateway, work.TaskId)),
        TimeProvider.System, stageOutput: async (_, completed, settlement) =>
        {
            Require(completed.FinalResponse == "synthetic proof", "the native response reached the Worker intact");
            Console.WriteLine("native-result-before-settlement");
            Console.Out.Flush();
            await Task.Delay(Timeout.InfiniteTimeSpan, settlement);
        });
    await worker.RunAsync(job, "fixture-crash-worker", TimeSpan.FromSeconds(25), token);
    return 1;
}

static CoordinatedExecutionRequest Request(QualifiedGateway gateway, string task) =>
    new(gateway.Route.ProviderId, task,
        ExecutionRequest.ForPureInference(prompt, gateway.Route.Model, TimeSpan.FromSeconds(8)) with
        {
            AuthorityExpiresAt = gateway.StatusExpiresAt,
            ContextReceipt = new(1, "fixture", new string('F', 64), gateway.Route.Model, gateway.Recipient, "analyze",
                new(4096, 4096, 10, 1), [], new string('0', 64))
        },
        new(ExecutionMode.PureInference), new() { AllowedModes = [ExecutionMode.PureInference] }, new() { MaximumOutputTokens = 10 },
        new() { SubscriptionInference = true, RequireNoUsageCreditConsumption = true }, new() { OutputTokens = 10 },
        TimeSpan.FromSeconds(8));

string Describe(ScheduledExecutionResult result) =>
    $"{result.Scheduling.Status}/{result.Scheduling.Reason}/{result.Execution?.Outcome}/{result.Execution?.Reason}/{result.Execution?.ProviderStatus}; sends={sends}";

static void Require(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
}

sealed class Resolver(CoordinatedExecutionRequest request) : IGovernedScheduledExecutionResolver
{
    public Task<ScheduledStepInputs> ResolveInputsAsync(ScheduledWork work, ClarificationEvent? checkpoint,
        CancellationToken token) => Task.FromResult(checkpoint!.Inputs);
    public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, CancellationToken token) =>
        Task.FromResult<CoordinatedExecutionRequest?>(null);
    public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, ScheduledStepInputs inputs, CancellationToken token) =>
        Task.FromResult<CoordinatedExecutionRequest?>(request);
}
