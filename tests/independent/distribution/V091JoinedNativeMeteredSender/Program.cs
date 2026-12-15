using System.Net;
using System.Security.Cryptography;
using System.Text;
using Confluxor.Worker.Workflows;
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
if (args is not [var portText, var ca, var serverEvidence] || !int.TryParse(portText, out int port) ||
    !File.Exists(ca) || !File.Exists(serverEvidence))
    throw new ArgumentException("The disposable PostgreSQL listener, trust root and server evidence are required.");
string password = Console.ReadLine() ?? throw new InvalidOperationException("The disposable database password is required.");
string custody = Environment.GetEnvironmentVariable("CONFLUXOR_ENGINEERING_CUSTODY")
    ?? throw new InvalidOperationException("Persistent engineering custody is required.");
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(70));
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
const string senderRole = "v091_joined_metered";
const string provider = "joined-metered";
const string model = "fixture-model";
const string prompt = "Confirm the bounded synthetic check.";
const string responseText = """
    {"findings":["synthetic proof"],"breakdown":["inspect"],"reproduction":["run fixture"],"acceptance":["pass"],"risks":[],"automationVersusAssistance":"review"}
    """;
const string substitutedText = """
    {"findings":["unverified replacement"],"breakdown":["inspect"],"reproduction":["run fixture"],"acceptance":["pass"],"risks":[],"automationVersusAssistance":"review"}
    """;
string senderPassword = RandomNumberGenerator.GetHexString(48);
using var native = new MeteredFixture(custody, ca, port, identity.Test.Database, senderRole, senderPassword,
    provider, model, deployment, senderEpoch, workspace);
var gateway = native.Gateway;
var options = new PostgreSqlMeteredSenderAuthorityOptions("127.0.0.1", port, identity.Test.Database, senderRole, ca,
    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ca))), senderEpoch, deployment, workspace,
    gateway.EvidenceDigest, gateway.EvidenceDigest);
await using var concreteAuthority = new PostgreSqlMeteredSenderDispatchAuthority(options, senderPassword);
var route = gateway.Evidence.Native!;
using var converseContent = BedrockConverseProvider.CreateContent(prompt, route.OutputTokens);
var converse = await converseContent.ReadAsByteArrayAsync(token);
var count = BedrockSignedTransport.CountedInput(converse, route.OutputTokens, prompt);
var providerReceipt = Guid.NewGuid();
int counts = 0;
int sends = 0;
await using var listener = DedicatedSubscriptionNativeHost.BuildMetered(native.Selection, concreteAuthority.BeginAsync,
    (endpoint, policy) =>
    {
        Require(policy == "tls13" && (endpoint == route.CountTokensEndpoint || endpoint == route.Endpoint),
            "receiver-side synthetic transport allowlist");
        return new SyntheticHandler(async (message, ct) =>
        {
            var isCount = endpoint == route.CountTokensEndpoint;
            var key = isCount ? MeteredWire.CountKey : MeteredWire.ConverseKey;
            var session = isCount ? MeteredWire.CountSession : MeteredWire.ConverseSession;
            Require(message.RequestUri == endpoint && message.Method == HttpMethod.Post &&
                message.Headers.GetValues("Authorization").Single().Contains($"Credential={key}/", StringComparison.Ordinal) &&
                message.Headers.GetValues("x-amz-security-token").Single() == session && message.Content is not null &&
                (await message.Content.ReadAsByteArrayAsync(ct)).SequenceEqual(isCount ? count : converse),
                "native signed message must use exactly the corresponding synthetic stage identity and bytes");
            if (isCount)
            {
                Interlocked.Increment(ref counts);
                return Json(new { inputTokens = 5 });
            }
            Require(counts == 1, "Converse must follow an exact authenticated count");
            Interlocked.Increment(ref sends);
            var response = Json(new { usage = new { inputTokens = 5, outputTokens = 3, totalTokens = 8 },
                stopReason = "end_turn", output = new { message = new { role = "assistant",
                    content = new[] { new { text = responseText } } } } });
            response.Headers.Add("x-amzn-requestid", providerReceipt.ToString("D"));
            return response;
        });
    });
native.Selection.RequireUnusedSocket();
await listener.StartAsync(token);
using var frontend = await DedicatedSubscriptionNativeHost.StartMacIngressAsync(native.Selection, native.Selection.MacSocket!, token);
await using var registry = new ProviderRegistry();
gateway.Register(registry, custody: null, artifacts: new FileEngineeringCandidateStore(native.WorkerArtifacts, workspace),
    deployment: deployment);
try
{
    Require(registry.ListEnabled().Count() == 1, "metered qualified Worker registration is enabled");
    using (var transport = new GatewayInferenceProvider(gateway, registry.ListEnabled().Single().Capabilities).CreateTransport())
    using (var client = new HttpClient(transport))
    {
        using var denied = await client.PostAsync(gateway.Endpoint,
            new StringContent("null", Encoding.UTF8, "application/json"), token);
        Require(denied.StatusCode == HttpStatusCode.Forbidden, "native HTTPS rejects unauthenticated metered handoff");
    }
    Require(new[] { "AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY", "AWS_SESSION_TOKEN", route.CredentialVariable }
        .All(key => Environment.GetEnvironmentVariable(key) is null), "Worker process receives no ambient AWS credentials");
    var workerCredential = JsonSerializer.Deserialize<GatewayInferenceProvider.Credential>(native.SerializedHandoffCredential,
        QualifiedGateway.Json)!;
    Require(workerCredential.Endpoint == gateway.Endpoint.AbsoluteUri &&
        !native.SerializedHandoffCredential.Contains(MeteredWire.CountKey, StringComparison.Ordinal) &&
        !native.SerializedHandoffCredential.Contains(MeteredWire.ConverseKey, StringComparison.Ordinal),
        "Worker composition only receives the pinned loopback handoff bearer");
    Environment.SetEnvironmentVariable(gateway.CredentialVariable, native.SerializedHandoffCredential);
    await CreateEnrollmentAsync();
    await BootstrapAsync();
    var held = await RunAsync();
    var checkpoint = await store.ReadCheckpointAsync(held.Job, 0, token);
    var binding = checkpoint.Current?.ProviderDispatch ?? throw new InvalidOperationException($"No committed metered dispatch: {Describe(held.Result)}");
    Require(checkpoint.Current is { RetainsEngineeringOutput: true } &&
        !JsonSerializer.Serialize(binding).Contains("RetainsEngineeringOutput", StringComparison.Ordinal),
        "disclosure mode persists outside the exact SQL provider binding");
    var observedPath = Path.Combine(native.WorkerArtifacts, $"{binding.Dispatch:N}.dedicated-metered-usage");
    Require(held.Result.Execution is { ProviderStatus: ExecutionStatus.UnknownProviderOutcome, FinalResponse: null } &&
        counts == 1 && sends == 1 && File.Exists(observedPath), $"definitive use remains held without debit: {Describe(held.Result)}");
    var reserved = await store.ReadCheckpointAsync(held.Job, binding.LeaseEpoch, token);
    Require(reserved.Reservations.Any(row => row.Resource == new ResourceKey(ResourceKind.MonetarySpend, "USD") &&
        row.Held == MeteredFixture.MaximumUsd), "monetary hold remains durable after the upstream receipt");
    Console.WriteLine("PASS scheduled Worker traverses native TLS and scoped PostgreSQL, counts once and sends once, with no AWS credential in Worker config");

    using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(observedPath, token));
    var observation = document.RootElement;
    Require(observation.GetProperty("terminalReceipt").GetGuid() == providerReceipt &&
        observation.GetProperty("inputTokens").GetInt64() == 5 && observation.GetProperty("outputTokens").GetInt64() == 3 &&
        observation.GetProperty("reservedUsd").GetDecimal() == MeteredFixture.MaximumUsd,
        "actual synthetic receipt and usage are durably retained");
    var inbox = Path.Combine(native.WorkerArtifacts, $"{binding.Dispatch:N}.dedicated-metered-debit-inbox");
    var finalPath = Path.Combine(native.WorkerArtifacts, $"{binding.Dispatch:N}.dedicated-metered-debit");
    Require(await scheduler.ReconcileProviderOutcomeAsync(workspace, held.Job, binding.Dispatch, registry, token) == SchedulingStatus.Deferred,
        "reconciliation must hold without independent signed debit");
    var debit = new DedicatedMeteredOutcomeJournal.FinalizedDebit(1, DedicatedMeteredOutcomeJournal.FinalizationOperation,
        binding, observation.GetProperty("permitSha256").GetString()!, providerReceipt, ProviderTerminalOutcome.Succeeded,
        5, 3, 0.000002m, MeteredFixture.Price, "USD");
    using (var forged = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        await StageAsync(debit, forged);
    Require(await scheduler.ReconcileProviderOutcomeAsync(workspace, held.Job, binding.Dispatch, registry, token) == SchedulingStatus.Deferred,
        "foreign signing authority must leave the exact hold");
    Console.WriteLine("PASS exact observed provider usage produces no charge or output before an independently signed debit");

    await StageAsync(debit, native.Reconciler);
    Require(await scheduler.ReconcileProviderOutcomeAsync(workspace, held.Job, binding.Dispatch, registry, token) == SchedulingStatus.Applied,
        "signed debit is recorded by the actual scheduler");
    var after = await store.ReadCheckpointAsync(held.Job, binding.LeaseEpoch, token);
    await using (var accounting = OwnerConnection())
    {
        await accounting.OpenAsync(token);
        const string sql = """
            SELECT a.scope, r.held_amount, r.actual_amount, a.scope_id
            FROM accounting.resource_reservations r JOIN accounting.capacity_accounts a USING (account_id)
            WHERE r.job_id=$1 AND r.lease_epoch=$2 AND a.resource_kind=$3 AND a.currency='USD'
            """;
        await using var command = new NpgsqlCommand(sql, accounting);
        foreach (var value in new object[] { held.Job, binding.LeaseEpoch, (short)ResourceKind.MonetarySpend })
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        await using var reader = await command.ExecuteReaderAsync(token);
        var debitedScopes = new HashSet<CapacityScope>();
        while (await reader.ReadAsync(token))
        {
            Require(reader.GetDecimal(1) == 0 && reader.GetDecimal(2) == debit.Amount,
                "durable accounting settled the exact independently signed amount");
            var scope = (CapacityScope)reader.GetInt16(0);
            if (scope == CapacityScope.Project)
                Require(reader.GetString(3) == CapacityDefinition.WorkspaceFundingScope(workspace),
                    "the project-scoped account is the exact workspace funding account");
            Require(debitedScopes.Add(scope), "one reservation record per monetary scope");
        }
        Require(debitedScopes.SetEquals([CapacityScope.Global, CapacityScope.Provider, CapacityScope.Project]),
            "all three monetary scopes have independently verified exact settlement");
    }
    Require(after.Reservations.All(row => row.Resource != new ResourceKey(ResourceKind.MonetarySpend, "USD") || row.Held == 0) &&
        File.Exists(inbox) && !File.Exists(finalPath) && counts == 1 && sends == 1,
        "settlement releases exact monetary hold while read-only journal leaves the inbox and never invokes upstream again");
    Console.WriteLine("PASS independently signed debit settles PostgreSQL exactly without publishing a journal finalization or retrying a provider");
    var recovered = await store.ReadEngineeringRunAsync(held.Job, token);
    var retainedOutputs = (IEngineeringOutputStore)new FileEngineeringCandidateStore(native.WorkerArtifacts, workspace);
    Require(recovered.HasExactReceipt && !recovered.HasConflictingReceipt &&
        recovered.Job is { State: ScheduledState.Completed, TerminalConfirmed: true } &&
        await retainedOutputs.ReadAsync(binding.Dispatch, token) == responseText && counts == 1 && sends == 1,
        "the authorized continuation has the exact retained output and execution receipt without another dispatch");
    var workflow = new EngineeringWorkflowService(store, store, registry, null!, null!, TimeProvider.System,
        outputs: retainedOutputs);
    var disclosure = await workflow.ReadOutputDisclosureAsync(workspace, held.Task, member, held.Job, token);
    Require(disclosure is { Mode: WorkflowMode.Analyze, Output: EngineeringModeOutput.Analysis analysis } &&
        disclosure.Dispatch == binding.Dispatch && analysis.Findings.SequenceEqual(["synthetic proof"]),
        "Core disclosure must return the original signed and hash-matched Analysis");
    var substitute = Guid.NewGuid();
    await retainedOutputs.StageAsync(substitute, substitutedText, token);
    var responseReference = Path.Combine(native.WorkerArtifacts, $"{binding.Dispatch:N}.response-ref");
    var originalReference = await File.ReadAllBytesAsync(responseReference, token);
    try
    {
        var substituteReference = await File.ReadAllBytesAsync(
            Path.Combine(native.WorkerArtifacts, $"{substitute:N}.response-ref"), token);
        await File.WriteAllBytesAsync(responseReference, substituteReference, token);
        Require(await retainedOutputs.ReadAsync(binding.Dispatch, token) == substitutedText &&
            await workflow.ReadOutputDisclosureAsync(workspace, held.Task, member, held.Job, token) is null,
            "Core disclosure must refuse a different valid Analysis after successful settlement");
    }
    finally
    {
        await File.WriteAllBytesAsync(responseReference, originalReference, CancellationToken.None);
    }
    Require(await workflow.ReadOutputDisclosureAsync(workspace, held.Task, member, held.Job, token) is
        { Output: EngineeringModeOutput.Analysis restored } && restored.Findings.SequenceEqual(["synthetic proof"]) &&
        counts == 1 && sends == 1, "read-only rejection does not alter the original result or launch another provider call");
    Console.WriteLine("PASS authentic delayed settlement preserves exact Core disclosure and rejects post-settlement substitution");
    Require(File.ReadLines(serverEvidence).Any(line => line.Contains(
        "connection authorized: user=v091_joined_metered database=orchestrix_test application_name=ConfluxorMeteredSender",
        StringComparison.Ordinal) && line.Contains("SSL enabled (protocol=TLSv1.3,", StringComparison.Ordinal)),
        "the receiver independently used its separate scoped PostgreSQL role with TLS 1.3");
    Console.WriteLine("PASS PostgreSQL independently reports TLS 1.3 for the separately scoped metered sender login");

    async Task StageAsync(DedicatedMeteredOutcomeJournal.FinalizedDebit payload, ECDsa signer)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, QualifiedGateway.Json);
        var signature = signer.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        await using var staged = new FileStream(inbox, new FileStreamOptions
        {
            Mode = FileMode.Create, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
        await JsonSerializer.SerializeAsync(staged, new QualifiedGateway.Envelope(1, "ES256", bytes, signature), QualifiedGateway.Json, token);
        staged.Flush(flushToDisk: true);
    }
}
finally
{
    Environment.SetEnvironmentVariable(gateway.CredentialVariable, null);
    if (!frontend.HasExited) frontend.Kill();
    await listener.StopAsync();
}
Console.WriteLine("PASS V09.1 joined native metered authority (5 checks)");
return 0;

static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
{
    Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
};

PostgreSqlConnectionSource ConnectionSource(PostgreSqlConnectionPurpose purpose, string username) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, identity, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, RootCertificateFile = ca, Database = identity.Test.Database, Username = username,
    RequireDecisionRetention = purpose == PostgreSqlConnectionPurpose.TestRuntime, ApplicationName = "joined-metered-fixture"
}, password);

NpgsqlConnection OwnerConnection() => new(new NpgsqlConnectionStringBuilder
{
    Host = "127.0.0.1", Port = port, Database = identity.Test.Database, Username = "postgres", Password = password,
    RootCertificate = ca, SslMode = SslMode.VerifyFull, RequireAuth = "ScramSHA256", Pooling = false, Enlist = false, IncludeErrorDetail = false
}.ConnectionString);

async Task CreateEnrollmentAsync()
{
    await using var connection = OwnerConnection();
    await connection.OpenAsync(token);
    // The only formatted SQL value is a freshly generated hex secret for this disposable role.
    await using (var role = new NpgsqlCommand($"""
        CREATE ROLE v091_joined_metered LOGIN NOINHERIT NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION
            NOBYPASSRLS CONNECTION LIMIT 2 PASSWORD '{senderPassword}'
        """, connection))
        await role.ExecuteNonQueryAsync(token);
    await using var transaction = await connection.BeginTransactionAsync(token);
    await using (var grants = new NpgsqlCommand("""
        SET LOCAL ROLE orchestrix_test_owner;
        GRANT CONNECT ON DATABASE orchestrix_test TO v091_joined_metered;
        GRANT USAGE ON SCHEMA orchestration TO v091_joined_metered;
        GRANT EXECUTE ON FUNCTION orchestration.read_metered_sender_dispatch(
            uuid,uuid,text,text,uuid,uuid,bigint,uuid,uuid,text,text,text,text,text,numeric,text,timestamptz)
            TO v091_joined_metered;
        SELECT singleton FROM orchestration.scheduler_state WHERE singleton FOR UPDATE;
        """, connection, transaction))
        await grants.ExecuteNonQueryAsync(token);
    await using var binding = new NpgsqlCommand("""
        INSERT INTO orchestration.metered_sender_authority
            (login_role,deployment_id,workspace_id,provider_ref,qualification_sha256,funding_authority_sha256,authority_epoch,enabled)
        VALUES ('v091_joined_metered',$1,$2,$3,$4,$5,$6,true)
        """, connection, transaction);
    foreach (var value in new object[] { deployment, workspace, provider, gateway.EvidenceDigest, gateway.EvidenceDigest, senderEpoch })
        binding.Parameters.Add(new NpgsqlParameter { Value = value });
    Require(await binding.ExecuteNonQueryAsync(token) == 1, "disposable enrollment inserted");
    await transaction.CommitAsync(token);
}

async Task BootstrapAsync()
{
    var output = new ResourceKey(ResourceKind.OutputTokens);
    var money = new ResourceKey(ResourceKind.MonetarySpend, "USD");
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
        Require(tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, money, 10)).Status == SchedulingStatus.Applied,
            "global monetary capacity");
        Require(tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, provider, money, 10)).Status == SchedulingStatus.Applied,
            "provider monetary capacity");
        Require(tx.Configure(CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), workspace, money, 10)).Status == SchedulingStatus.Applied,
            "workspace monetary capacity");
        return tx.ChangeMemberCredit(workspace, admin, member,
            new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 100, "disposable fixture"));
    }, token) == SchedulingStatus.Applied, "member allowance enrolled");
}

async Task<(Guid Job, Guid Task, ScheduledExecutionResult Result)> RunAsync()
{
    var now = DateTimeOffset.UtcNow;
    now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
    var taskAuthority = await store.TransactAsync(tx =>
    {
        tx.ConfigureWorkSources([new(source, "fixture", TimeSpan.FromMinutes(5), [member])]);
        Require(tx.ApplyWorkSourcePage(source, admin, 0, new([
            new("metered", "METERED-1", "https://fixture.invalid/issues/metered", now, now, "v1",
                "Synthetic authorized metered disclosure", null, "open", ["owner"])
        ]), now, null) == SchedulingStatus.Applied, "synthetic work source synchronized");
        Require(tx.SetSourceMapping(source, admin, "owner", member, tx.ReadWorkSource(source, admin)!.Version) ==
            SchedulingStatus.Applied, "disclosure requester mapped to current source owner");
        var task = tx.ReadBacklog(workspace, member, Guid.Empty, 10)!.Value.Single();
        return (task, authority: tx.ResolveBacklogAuthority(workspace, task.Id, member)!);
    }, token);
    var work = new ScheduledWork(Guid.NewGuid(), provider, taskAuthority.task.Id.ToString("D"), null, "fixture",
        taskAuthority.task.Revision, ExecutionFunding.MeteredMonetary,
        [new(new(ResourceKind.OutputTokens), 10), new(new(ResourceKind.MonetarySpend, "USD"), MeteredFixture.MaximumUsd)], now);
    var scope = new StepInputScope(workspace.ToString("D"), work.TaskId, work.WorkVersion);
    var inputs = new ScheduledStepInputs(new(1, "fixture", "analysis", WorkflowMode.Analyze,
        [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch],
        [new("ready", "Ready?", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "fixture")], ["yes"])]),
        taskAuthority.authority, "fixture",
        [new(scope, "ready", "yes", new(ContextOrigin.Repository, "fixture", now, work.WorkVersion))])
    {
        EngineeringPolicyDigest = new string('F', 64),
        UsageQuote = new(MeteredFixture.Price, now.AddMinutes(-1), now.AddMinutes(4), MeteredFixture.MaximumUsd, true)
    };
    Require(await store.RegisterTaskAsync(new TaskMetadata(work.TaskId, null, now), token) ==
        PersistenceWriteResult.Applied, "durable task registered");
    Require((await scheduler.EnqueueWorkspaceAsync(work, inputs, token)).Status == SchedulingStatus.Applied, "workspace task enqueued");
    var authorized = new MonetaryRouteAuthorisation(workspace, member, work.Id, work.TaskId, work.WorkVersion,
        gateway.Route, ExecutionFunding.MeteredMonetary, gateway.PriceVersion, new(MeteredFixture.MaximumUsd, "USD"),
        now.AddSeconds(-1), gateway.StatusExpiresAt);
    var request = new CoordinatedExecutionRequest(provider, work.TaskId,
        ExecutionRequest.ForPureInference(prompt, model, TimeSpan.FromSeconds(8)) with
        {
            AuthorityExpiresAt = gateway.StatusExpiresAt,
            ContextReceipt = new(1, "fixture", new string('F', 64), model, gateway.Recipient, "analyze",
                new(4096, 4096, 10, 1), [], new string('0', 64))
        },
        new(ExecutionMode.PureInference), new() { AllowedModes = [ExecutionMode.PureInference] }, new() { MaximumOutputTokens = 10 },
        new() { MonetaryApiSpending = true, MonetaryRoute = authorized, MonetaryCeiling = authorized.Maximum },
        new() { MeteredSpend = authorized.Maximum, InputTokens = 4096, OutputTokens = 10 },
        TimeSpan.FromSeconds(8));
    var coordinated = new ScheduledExecution(scheduler, store, registry, new Resolver(request), TimeProvider.System);
    return (work.Id, taskAuthority.task.Id, await coordinated.RunAsync(work.Id, "fixture-worker", TimeSpan.FromSeconds(25), token));
}

string Describe(ScheduledExecutionResult result) =>
    $"{result.Scheduling.Status}/{result.Scheduling.Reason}/{result.Execution?.Outcome}/{result.Execution?.Reason}/{result.Execution?.ProviderStatus}; counts={counts}, sends={sends}";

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

sealed class SyntheticHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
}
