using System.Security.Cryptography;
using System.Net;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Management;
using Confluxor.Worker.Workflows;

if (args is not [var portText, var ca] || !int.TryParse(portText, out var port) || !OperatingSystem.IsMacOS())
    throw new ArgumentException("Supply the disposable PostgreSQL 17 port and exact TLS anchor on macOS.");
string password = Console.ReadLine() ?? throw new InvalidOperationException("Expected fixture credential on stdin.");
AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);
var database = PostgreSqlDeploymentIdentity.Orchestrix;
PostgreSqlConnectionSource Connect(PostgreSqlConnectionPurpose purpose) => new(new(purpose,
    PostgreSqlTlsMode.VerifyFull, database, PostgreSqlMigrationLineage.PortableV1)
{
    Host = "127.0.0.1", Port = port, Database = database.Test.Database, RootCertificateFile = ca,
    Username = purpose == PostgreSqlConnectionPurpose.TestMigration ? database.Test.Migrator : database.Test.Runtime
}, password);
await using (var migration = Connect(PostgreSqlConnectionPurpose.TestMigration))
{
    var applied = await new MigrationRunner(MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1))
        .RunAsync(migration, new(MigrationAction.Apply, AllowMigration: true));
    Must(applied.Error == MigrationError.None && applied.Committed.Length == 60, "portable migrations");
}
await using var connection = Connect(PostgreSqlConnectionPurpose.TestRuntime);
var store = new PostgreSqlOrchestrationPersistence(connection);
var count = 0;
var root = Path.Combine("/private/tmp", $"confluxor-v091-grant-{Guid.NewGuid():N}");
const UnixFileMode privateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
Directory.CreateDirectory(root, privateMode);
var completed = false;
try
{
    var fixtureMode = Environment.GetEnvironmentVariable("CONFLUXOR_QUALIFIED_INTENT_FIXTURE");
    bool legacyMetered = fixtureMode == "metered-legacy";
    bool terminalReceiptUnavailable = fixtureMode == "metered-uncertain";
    var metered = fixtureMode switch
    {
        null or "subscription" => false,
        "metered" or "metered-legacy" or "metered-uncertain" => true,
        _ => throw new InvalidOperationException("Expected subscription or metered synthetic route.")
    };
    string provider = metered ? "instrument-fixture" : "entitlement-fixture";
    var funding = metered ? ExecutionFunding.MeteredMonetary : ExecutionFunding.Subscription;
    decimal maximum = metered ? 0.025m : 0m;
    var now = DateTimeOffset.UtcNow;
    var clock = new FixtureClock(now);
    var owner = Guid.NewGuid();
    var fence = Guid.NewGuid();
    Must(await store.AdvanceOwnerFenceAsync(new(owner, fence, null, new('a', 64), new('b', 64)), default), "synthetic owner fence");
    var personal = await store.ClaimPersonalWorkspaceAsync(owner, fence, new(Guid.NewGuid(), 0, "Exact grant"), () => true, default);
    var workspace = personal.Claim?.Workspace ?? throw new InvalidOperationException("Workspace claim failed.");
    var created = await store.CreateEngineeringProjectAsync(workspace, owner, Guid.NewGuid(), "Authorized source",
        EngineeringProjectVisibility.Personal, () => true, default);
    var project = created.Project?.Id ?? throw new InvalidOperationException("Project creation failed.");
    var accounts = new[] { CapacityScope.Global, CapacityScope.Provider }.SelectMany(scope => new[]
        { ResourceKind.ConcurrentExecutions, ResourceKind.OutputTokens }.Select(kind =>
        new CapacityDefinition(Guid.NewGuid(), scope, scope == CapacityScope.Provider ? provider : null,
            new(kind), kind == ResourceKind.ConcurrentExecutions ? 1 : 4096))).ToArray();
    var resources = new PersonalExecutionProvisioning(Guid.NewGuid(), workspace, owner, maximum, [new(provider, funding)], [.. accounts])
    {
        MeteredCapacity = !metered ? [] :
        [
            new(Guid.NewGuid(), CapacityScope.Global, null, new(ResourceKind.MonetarySpend, "USD"), maximum),
            new(Guid.NewGuid(), CapacityScope.Provider, provider, new(ResourceKind.MonetarySpend, "USD"), maximum)
        ],
        WorkspaceMeteredCapacity = metered && !legacyMetered ? CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), workspace,
            new(ResourceKind.MonetarySpend, "USD"), maximum) : null
    };
    if (metered && !legacyMetered)
    {
        var foreign = resources with { WorkspaceMeteredCapacity = CapacityDefinition.WorkspaceFunding(Guid.NewGuid(),
            Guid.NewGuid(), new(ResourceKind.MonetarySpend, "USD"), maximum) };
        Check(await store.ProvisionPersonalExecutionAsync(foreign, () => true, default) == SchedulingStatus.Denied &&
            (await store.ReadAsync()).Accounts.IsEmpty,
            "foreign workspace funding denies the complete atomic provisioning plan");
    }
    Must(await store.ProvisionPersonalExecutionAsync(resources, () => true, default) == SchedulingStatus.Applied, "explicit compute and funding setup");

    using var instrument = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    if (metered && !legacyMetered)
        Check(await store.ProvisionPersonalExecutionAsync(resources, () => true, default) == SchedulingStatus.AlreadyApplied,
            "exact workspace, member, provider and global financial provisioning replays atomically");
    var fixture = QualifiedGatewayFixture.Write(Folder("qualification"), now, metered ? "metered" : "subscription", provider,
        change: payload =>
        {
            if (!metered) return;
            var native = new NativeInferenceRoute(provider, NativeInferenceRoute.Converse, "fixture-model-v1",
                "scoped-aws", 16384, 4096, 30, "us-east-1");
            payload["maximumUsd"] = maximum;
            payload["version"] = 4;
            payload["contract"] = "bounded-native-inference-v1";
            payload["native"] = JsonSerializer.SerializeToNode(native, QualifiedGateway.Json);
            payload["instrumentPublicKey"] = Convert.ToBase64String(instrument.ExportSubjectPublicKeyInfo());
        });
    var evidence = QualifiedGateway.Load(fixture.Evidence, fixture.PublicKey, clock);
    var repository = Guid.NewGuid();
    var sourceRoot = Folder("source");
    Directory.CreateDirectory(Path.Combine(sourceRoot, "src"), privateMode);
    var sourceFile = Path.Combine(sourceRoot, "src/ranges.py");
    File.WriteAllText(sourceFile, "def twice(x):\n    return x + x\n");
    var policiesDirectory = Folder("source-policies");
    var sourcePolicy = WritePin(policiesDirectory, new {version = 1, repository, directory = sourceRoot, files = new[] { "src/ranges.py" } });
    var capture = new LocalDirectorySourceCapture(policiesDirectory, Folder("capture"));
    var gateway = new EngineeringGatewaySettings([fixture.Evidence], []) { DirectIntents = true };
    var settings = new StockEngineeringSettings(2, StockEngineeringCatalog.QualifiedProfile, workspace, Guid.NewGuid(),
        "private-test", "source", Folder("git"), "/usr/bin/git", new('a', 40), ["src/ranges.py"], [], [], Folder("outputs"), Gateways: gateway);
    var catalogBytes = JsonSerializer.SerializeToUtf8Bytes(settings, StockEngineeringJson.Default.StockEngineeringSettings);
    var catalogPath = Path.Combine(root, "catalog.json");
    File.WriteAllBytes(catalogPath, catalogBytes);
    var catalog = StockEngineeringCatalog.Load(catalogPath, store, clock, fixture.PublicKey);
    catalog.Controls.StopPublication();
    bool qualified = true;
    var qualifiedRoute = catalog.CredentialRoute(provider)!;
    qualifiedRoute.RequireModelQualification(() => qualified);
    await using var registry = new ProviderRegistry();
    catalog.Register(registry);
    var build = new
    {
        version = 3, catalog = catalog.RunningFileDigest, recipient = provider, model = evidence.Route.Model,
        funding = evidence.Funding.ToString(), maximumUsd = maximum, qualifiedEvidence = evidence.EvidenceDigest,
        grantExpiresAt = now.AddMinutes(1), writablePaths = new[] { "src/ranges.py" },
        verification = new BuildBackendConfiguration("docker", "/usr/bin/false", Path.Combine(root, "unused.sock"),
            Folder("docker"), new string('a', 3) + "@sha256:" + new string('b', 64),
            System.Collections.Immutable.ImmutableDictionary<string, System.Collections.Immutable.ImmutableArray<string>>.Empty
                .Add("protected", ["/bin/sh", "-eu", "-c", "exit 0"]), true)
            { OwnershipDirectory = Folder("ownership"), EngineId = new string('c', 64) }
    };
    var policyDir = Folder("build-policies");
    var buildPin = WritePin(policyDir, build);
    var id = Guid.NewGuid();
    var profilesDoc = new { version = 1, policies = new[] { new
    {
        id, workspace, project, repository, sourceKind = "local-directory", sourcePolicy,
        executionPolicy = buildPin, principals = new[] { owner }
    } } };
    var profilesDir = Folder("profiles");
    var profilePin = WritePin(profilesDir, profilesDoc);
    var profiles = EngineeringProfilePolicies.Load(Path.Combine(profilesDir, profilePin + ".json"), profilePin);
    catalog.ConfigureLocalBuild(Path.Combine(policyDir, buildPin + ".json"), buildPin, capture, store, store, profiles, registry);
    var provisioningDir = Folder("startup-provisioning");
    object Document(int version, IEnumerable<CapacityDefinition> capacity, CapacityDefinition? workspaceCeiling) =>
        new
        {
            installation = owner, version, resources.Operation, workspace, memberUsd = maximum,
            resources.Providers, capacity, catalog = metered ? catalog.RunningFileDigest : null,
            meteredCapacity = resources.MeteredCapacity, workspaceMeteredCapacity = workspaceCeiling
        };
    bool StartupAccepts(object document)
    {
        var digest = WritePin(provisioningDir, document);
        try
        {
            var plan = LocalExecutionProvisioning.Read(Path.Combine(provisioningDir, digest + ".json"), digest,
                owner, owner, catalog, registry, rehearsalTls: false);
            return plan.Valid;
        }
        catch (InvalidDataException) { return false; }
    }
    int version = metered ? legacyMetered ? 2 : 3 : 1;
    var underfundedTokens = resources.Capacity.Select(a => a.Resource.Kind == ResourceKind.OutputTokens ?
        a with { Limit = 1 } : a);
    Check(StartupAccepts(Document(version, resources.Capacity, resources.WorkspaceMeteredCapacity)) == !legacyMetered &&
        !StartupAccepts(Document(version, underfundedTokens, resources.WorkspaceMeteredCapacity)),
        "stock startup requires enough tokens and the explicit workspace account when metered");
    var scope = profiles.ResolvePolicy(workspace, project, owner, id)!;
    var saved = await store.SaveEngineeringCodeProfileAsync(workspace, project, owner, null, Guid.NewGuid(), 0,
        "qualified route", scope.Binding, false, () => true, default);
    var profile = saved.Profile ?? throw new InvalidOperationException("Profile creation failed.");
    EngineeringProfilePolicy? Resolve(EngineeringProfileBinding binding) => binding == scope.Binding ? scope : null;
    var minted = await store.CreateEngineeringRunIntentAsync(workspace, owner,
        new(Guid.NewGuid(), project, profile.Id, profile.Revision, WorkflowMode.Build, null, null, "Improve the boundary handling."),
        Resolve, () => true, default);
    var intent = minted.Intent ?? throw new InvalidOperationException("Intent creation failed.");
    var captured = await capture.CaptureAsync(intent, _ => Task.FromResult(true), default) ??
        throw new InvalidOperationException("Source capture failed.");
    var baseline = await store.SealEngineeringSourceAsync(intent, captured, (_, binding) => Resolve(binding), () => true, default)
        ?? throw new InvalidOperationException("Source sealing failed.");
    var workflow = new EngineeringWorkflowService(store, store, registry, catalog, catalog, clock, controls: catalog.Controls);

    var planned = await catalog.PrepareIntentAsync(intent, baseline, intent.DirectAuthority(), default);
    Check(planned is not null && planned.MaximumAllowanceUsd == maximum && planned.Plan.Work.Id == intent.Run &&
        planned.Plan.Work.Funding == funding && planned.Plan.Step.AllowedEgress.SetEquals([provider]),
        "pinned operator policy issues an exact route grant after trusted intent and source");
    var admitted = await workflow.SubmitIntentAsync(intent, baseline, Resolve, () => true, default);
    Check(admitted.Status == SchedulingStatus.Applied && admitted.Job?.Work.ProviderId == provider,
        "ordinary intent is durably admitted through the production scheduler");
    var checkpoint = (await store.ReadAsync()).Clarifications.Last(row => row.JobId == intent.Run);
    var persisted = checkpoint.Inputs.EngineeringIntent ?? throw new InvalidOperationException("Missing durable grant.");
    var resolved = await catalog.ResolveIntentAsync(persisted, admitted.Job!.Work, checkpoint.Inputs, default);
    var spending = resolved?.Execution.SpendingAuthorisation;
    Check(persisted.Intent == intent && persisted.Source == baseline && persisted.GrantRevision == planned!.GrantRevision &&
        persisted.Route == evidence.Route && (metered ?
            spending?.MonetaryRoute is { } mandate && mandate.Workspace == workspace && mandate.Member == owner &&
            mandate.WorkId == intent.Run && mandate.Maximum == new MonetaryAmount(maximum, "USD") :
            spending is { RequireNoUsageCreditConsumption: true, SubscriptionInference: true, MonetaryApiSpending: false }) &&
        resolved!.Execution.Execution.Prompt.Contains("integer 3", StringComparison.Ordinal) &&
        resolved.Execution.Execution.Prompt.Contains("beforeSha256", StringComparison.Ordinal),
        "dispatch resolver reuses the persisted exact route and route-specific funding policy");
    Check(!catalog.IsIntentCurrent(persisted with { Source = baseline with { Digest = new string('f', 64) } }) &&
        !catalog.IsIntentCurrent(persisted with { Intent = intent with { Principal = Guid.NewGuid() } }) &&
        !catalog.IsIntentCurrent(persisted with { Intent = intent with { ProfileRevision = intent.ProfileRevision + 1 } }) &&
        !catalog.IsIntentCurrent(persisted with { Route = new(provider, "changed") }),
        "changed source, requester, profile revision and model refuse the recorded grant");
    var replay = await workflow.SubmitIntentAsync(intent, baseline, Resolve, () => true, default);
    Check(replay.Status == SchedulingStatus.AlreadyApplied && (await store.ReadAsync()).Jobs.Length == 1,
        "exact admission replay leaves one durable job");
    clock.Now = now.AddSeconds(31);
    Check(!catalog.IsIntentCurrent(persisted), "operator grant shorter than the effect horizon refuses dispatch");
    clock.Now = now;
    qualified = false;
    Check(!catalog.IsIntentCurrent(persisted) &&
        (await workflow.SubmitIntentAsync(intent, baseline, Resolve, () => true, default)).Status == SchedulingStatus.Denied &&
        (await store.ReadAsync()).Accounts.All(a => a.Reserved == 0 && a.Consumed == 0),
        "qualification withdrawal refuses grant reuse before reservation or provider effect");
    if (metered)
    {
        qualified = true;
        clock.Now = DateTimeOffset.UtcNow;
        var descriptor = registry.ListEnabled().Single();
        var native = qualifiedRoute.Evidence.Native!;
        var issuerCalls = 0;
        var nativeCalls = 0;
        var finalLookups = 0;
        var dispatch = Guid.Empty;
        string intentDigest = "";
        const decimal actual = 0.008m;
        var instrumentId = new string('A', 64);
        await using var effects = new ProviderRegistry();
        effects.Register(descriptor.Capabilities, true, _ => Task.FromResult<IProviderCapabilitySource>(
            new GatewayInferenceProvider(qualifiedRoute, descriptor.Capabilities, () => new FixtureHandler(async (message, token) =>
            {
                if (message.Method == HttpMethod.Get)
                {
                    finalLookups++;
                    Must(message.RequestUri == NativeInstrumentExecution.FinalChargeUri(qualifiedRoute.Endpoint, dispatch) &&
                        message.Content is null, "exact read-only final charge lookup");
                    if (terminalReceiptUnavailable) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                    return Signed(new NativeInstrumentExecution.FinalCharge(1, "final-native-charge", intentDigest,
                        instrumentId, "metered", qualifiedRoute.PriceVersion, "USD", actual, true));
                }

                issuerCalls++;
                Must(message.Method == HttpMethod.Post && message.RequestUri == qualifiedRoute.Endpoint, "exact qualified issuer");
                var body = await message.Content!.ReadAsByteArrayAsync(token);
                var requested = JsonSerializer.Deserialize<NativeInstrumentExecution.Intent>(body, QualifiedGateway.Json)!;
                var state = await store.ReadAsync(token);
                var job = state.Jobs.Single();
                dispatch = requested.Scope.Dispatch;
                Must(requested.Scope.Workspace == workspace && requested.Scope.Member == owner &&
                    requested.Scope.WorkId == intent.Run && requested.Scope.Task == intent.Task.ToString("D") &&
                    requested.Scope.Revision == intent.TaskRevision && dispatch == job.DispatchId &&
                    requested.Model == native.Model && requested.Maximum == maximum && requested.MaximumRequests == 1 &&
                    requested.MaximumInputTokens == 8192 && requested.MaximumOutputTokens == 4096 &&
                    requested.Deadline > clock.Now && requested.Deadline <= clock.Now.AddSeconds(30) &&
                    state.Accounts.Count(account => account.Definition.Resource.Kind == ResourceKind.MonetarySpend &&
                        account.Reserved == maximum) == 3 &&
                    state.Accounts.Count(account => account.Definition.Resource.Kind == ResourceKind.ConcurrentExecutions &&
                        account.Reserved == 1) == 2,
                    "issuer sees a committed exact dispatch with both upstream and local financial and compute fences");
                intentDigest = Convert.ToHexString(SHA256.HashData(body));
                var credential = JsonSerializer.Serialize(new { provider, endpoint = native.Endpoint.AbsoluteUri,
                    identity = new BedrockSignedTransport.Credential("EXAMPLEACCESS", "fixture-secret", "fixture-session", requested.Deadline) },
                    QualifiedGateway.Json);
                return Signed(new NativeInstrumentExecution.Mandate(1, "upstream-bounded-single-use", intentDigest,
                    instrumentId, now, requested.Deadline, credential));
            }), () => fixture.Credential, endpoint => new FixtureHandler((message, _) =>
            {
                nativeCalls++;
                Must(endpoint == native.Endpoint && message.RequestUri == endpoint &&
                    message.Headers.Contains("x-amz-security-token") && nativeCalls == 1,
                    "one signed native request to the exact configured model");
                return Task.FromResult(Json(new { output = new { message = new { role = "assistant", content = new[]
                {
                    // A valid transport reply that the protected Build parser must reject.
                    new { text = "invalid patch fixture" }
                } } }, stopReason = "end_turn", usage = new { inputTokens = 650, outputTokens = 20, totalTokens = 670 } }));
            }))), descriptor.MonetaryEvidence);
        var artifacts = new FileEngineeringCandidateStore(catalog.OutputDirectory, workspace);
        var execution = new EngineeringWorkflowService(store, store, effects, catalog, catalog, clock,
            controls: catalog.Controls, outputs: artifacts);
        var result = await execution.ContinueAsync(workspace, intent.Task, owner, intent.Run, default);
        if (legacyMetered)
        {
            var observed = await store.ReadAsync();
            Check(result.Status.Reason == SchedulingReason.MissingCapacity && result.Status.RefusedResource?.Kind == ResourceKind.MonetarySpend &&
                issuerCalls == 0 && nativeCalls == 0 && finalLookups == 0 &&
                observed.Accounts.Count(a => a.Definition.Resource.Kind == ResourceKind.MonetarySpend) == 2 &&
                observed.Accounts.All(a => a.Reserved == 0 && a.Consumed == 0),
                "a missing workspace ceiling denies dispatch despite explicit global, provider and member funding");
            Console.WriteLine($"Qualified direct intent grant: {count} passed, 0 failed, 0 skipped.");
            completed = true;
            return;
        }
        if (issuerCalls != 1 || nativeCalls != 1 || finalLookups != 1)
        {
            var diagnostic = await store.ReadAsync();
            var failedDispatch = diagnostic.Jobs.Single().DispatchId;
            var recorded = failedDispatch.HasValue ? await store.GetExecutionAsync(failedDispatch.Value, default) : null;
            Console.Error.WriteLine($"Execution={recorded?.State}/{recorded?.Completion?.Reason}/{recorded?.Completion?.ProviderStatus}; attempts={recorded?.Completion?.Consumption.Attempts}");
            Console.Error.WriteLine($"Continue={result.Status.Status}/{result.Status.Reason}; calls={issuerCalls}/{nativeCalls}/{finalLookups}; jobs={string.Join(',', diagnostic.Jobs.Select(j => $"{j.State}/{j.Claims}/{j.DispatchId.HasValue}"))}; checkpoints={string.Join(',', diagnostic.Clarifications.Select(j => j.Kind))}");
        }
        Check(issuerCalls == 1 && nativeCalls == 1 && finalLookups == 1 && dispatch != Guid.Empty,
            "real scheduler requires one exact signed issuer mandate and final receipt through synthetic transports");
        var settled = await store.ReadAsync();
        if (terminalReceiptUnavailable)
        {
            Check(settled.Jobs.Single() is { State: ScheduledState.ReconciliationRequired, DispatchId: { } original } &&
                original == dispatch && settled.Accounts.Count(account => account.Definition.Resource.Kind == ResourceKind.MonetarySpend &&
                    account.Reserved == maximum && account.Consumed == 0) == 3 &&
                settled.Accounts.Single(account => account.Definition.Resource.Kind == ResourceKind.MemberAllowanceUsd).Reserved == maximum,
                "missing final receipt preserves the exact dispatch and every financial hold without inventing a debit");
            var retried = await execution.ContinueAsync(workspace, intent.Task, owner, intent.Run, default);
            Check(retried.Output is null && issuerCalls == 1 && nativeCalls == 1 && finalLookups == 1 &&
                (await store.ReadAsync()).Accounts.SequenceEqual(settled.Accounts),
                "replay after uncertain provider effect exposes no response and cannot dispatch or settle again");
            Console.WriteLine($"Qualified direct intent grant: {count} passed, 0 failed, 0 skipped.");
            completed = true;
            return;
        }
        Check(settled.Accounts.All(account => account.Reserved == 0) &&
            settled.Accounts.Count(account => account.Definition.Resource.Kind == ResourceKind.MonetarySpend && account.Consumed == actual) == 3 &&
            settled.Jobs.Single().DispatchId == dispatch,
            "exact signed debit settles once against the original financial reservation and releases compute");
        Check(result.Status.Status == SchedulingStatus.Denied &&
            await catalog.ReadAcceptedIntentCandidateAsync(intent, "invalid", default) is null,
            "author transport success and signed settlement do not authorize an invalid protected candidate");
        await execution.ContinueAsync(workspace, intent.Task, owner, intent.Run, default);
        Check(issuerCalls == 1 && nativeCalls == 1 && finalLookups == 1 &&
            (await store.ReadAsync()).Accounts.SequenceEqual(settled.Accounts),
            "continuation replay creates no new issuer request, native effect or settlement");

        HttpResponseMessage Signed<T>(T value)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, QualifiedGateway.Json);
            return Json(new QualifiedGateway.Envelope(1, "ES256", bytes,
                instrument.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
        }
    }
    Console.WriteLine($"Qualified direct intent grant: {count} passed, 0 failed, 0 skipped.");
    completed = true;
}
finally
{
    if (completed) Directory.Delete(root, recursive: true);
    else Console.Error.WriteLine("Retained exact grant fixture at " + root);
}

string Folder(string name)
{
    var path = Path.Combine(root, name);
    Directory.CreateDirectory(path, privateMode);
    return path;
}
string WritePin<T>(string folder, T value)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
    File.WriteAllBytes(Path.Combine(folder, digest + ".json"), bytes);
    return digest;
}
void Check(bool value, string description)
{
    Must(value, description);
    Console.WriteLine("PASS " + description);
    count++;
}
static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK)
{
    Content = new StringContent(JsonSerializer.Serialize(value, QualifiedGateway.Json), Encoding.UTF8, "application/json")
};
static void Must(bool value, string description)
{
    if (!value) throw new InvalidOperationException(description);
}
sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}
sealed class FixtureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        send(request, cancellationToken);
}
