using System.Security.Cryptography;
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
    Must(applied.Error == MigrationError.None && applied.Committed.Length == 40, "portable migrations");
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
    var metered = Environment.GetEnvironmentVariable("CONFLUXOR_QUALIFIED_INTENT_FIXTURE") switch
    {
        null or "subscription" => false,
        "metered" => true,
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
    var resources = new PersonalExecutionProvisioning(Guid.NewGuid(), workspace, owner, 0, [new(provider, ExecutionFunding.Subscription)], [.. accounts]);
    Must(await store.ProvisionPersonalExecutionAsync(resources, () => true, default) == SchedulingStatus.Applied, "explicit compute and funding setup");

    using var instrument = ECDsa.Create(ECCurve.NamedCurves.nistP256);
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
            spending is { RequireNoUsageCreditConsumption: true, SubscriptionInference: true, MonetaryApiSpending: false }),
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
static void Must(bool value, string description)
{
    if (!value) throw new InvalidOperationException(description);
}
sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}
