#:property PublishAot=false
#:property PackAsTool=false
#:property PackageLicenseExpression=Apache-2.0
#:include ../DatabaseCredentials.cs
#:include ../DeploymentConfiguration.cs
#:include ../HostComposition.cs
#:include NativeInferenceFixture.cs
#:project ../../../src/Orchestrix.Core/Orchestrix.Core.csproj
#:project ../../../src/Orchestrix.Providers.Codex/Orchestrix.Providers.Codex.csproj
#:project ../../../src/Orchestrix.Providers.OpenAICompatible/Orchestrix.Providers.OpenAICompatible.csproj
#:project ../../../src/Orchestrix.Persistence.PostgreSql/Orchestrix.Persistence.PostgreSql.csproj

using System.Text.Json;
using Orchestrix.Core;
using Orchestrix.Host;
using Orchestrix.Host.Verification;
using Orchestrix.Persistence.PostgreSql;
using static Orchestrix.Core.CoordinatedExecutionOutcome;
using static Orchestrix.Persistence.PostgreSql.PostgreSqlConnectionPurpose;

var tests = new (string Name, Func<Task> Test)[]
{
    ("PortableDefaultsHaveNoConnectionsOrProviders", PortableDefaults),
    ("ReferenceProfileKeepsLegacyPurposesAndCodexPreference", ReferenceProfile),
    ("ExplicitEnvironmentOverridesWinOverFileAndProfile", Precedence),
    ("RejectsAmbiguousOrUnknownJson", StrictJson),
    ("RoutingWeightsAndExplicitPreferenceValidated", Routing),
    ("CodexRegistryIsConfiguredWithoutAcquisition", StaticRegistration),
    ("RejectsUnavailableOrContradictoryProviderConfiguration", UnavailableProviders),
    ("RejectsInvalidExecutionEndpoints", BadEndpoints),
    ("NewAndCustomDatabaseNamesAreRepresentableOnly", IdentityMaps),
    ("RejectsDatabasePurposeAndCredentialCrossover", DatabaseCrossover),
    ("RemoteDatabaseRequiresVerifiedTls", TransportSecurity),
    ("KeychainSelectionRequiresNativeMacosAndLiteralLoopback", KeychainBoundary),
    ("EnvironmentCredentialRetrievalUsesOnePurposeBoundReference", CredentialBoundaries),
    ("SyntheticCredentialCreatesLazyPoolForExactPurpose", LazyPool),
    ("NativeInferenceDispatchesWithoutAgentFields", NativeInference),
    ("NativeInferencePreservesExplicitSandboxRequirements", ExplicitSandbox),
    ("NativeInferencePreservesUnknownAndZeroUsage", UnknownUsage),
    ("AgentAndUnconfirmedModesStopBeforeAcquisition", IncompatibleModes),
    ("CancellationBeforeOrDuringDispatchIsForwarded", Cancellation),
    ("TimeoutIsDeterministicAndCancelsDispatch", ExecutionTimeout),
    ("InvalidResultDoesNotReturnOutput", InvalidReply),
    ("ProviderExceptionDoesNotLeakPayloadOrFallback", ProviderError),
    ("CallerPermissionAndHostPolicyAreBothRequired", PolicyDenials),
    ("BudgetAndServiceTierDenialsStopBeforeAcquisition", BudgetDenials),
    ("EnvironmentCredentialNeverEntersCodexProcess", CodexEnvironment)
};

var passed = 0;
foreach (var (name, test) in tests)
{
    try
    {
        await test();
        Console.WriteLine($"MILESTONE P PASS {name}");
        passed++;
    }
    catch (Exception error)
    {
        // The suite uses only synthetic records. Keep even fixture output out of the transcript.
        var detail = error is VerificationFailure failure ? $" at assertion line {failure.Line}" : "";
        Console.Error.WriteLine($"MILESTONE P FAIL {name} ({error.GetType().Name}{detail})");
    }
}

Console.WriteLine($"Milestone P independent .NET tests: {passed} passed, {tests.Length - passed} failed, 0 skipped.");
return passed == tests.Length ? 0 : 1;

static void Check(bool result, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
{
    if (!result)
        throw new VerificationFailure(line);
}

static async Task Reject<T>(Func<Task> operation, string? safeMessage = null) where T : Exception
{
    try
    {
        await operation();
    }
    catch (T error) when (safeMessage is null || error.Message.Contains(safeMessage, StringComparison.Ordinal))
    {
        return;
    }
    throw new InvalidOperationException("Expected rejection.");
}

static DeploymentConfiguration Read(string json = "{}", Func<string, string?>? environment = null, HostPlatform? host = null)
{
    var directory = Directory.CreateTempSubdirectory("orchestrix-fixture-");
    var path = Path.Combine(directory.FullName, "config.json");
    try
    {
        File.WriteAllText(path, json);
        return DeploymentConfiguration.Load(path, environment ?? (_ => null), host);
    }
    finally
    {
        directory.Delete(recursive: true);
    }
}

static async Task PortableDefaults()
{
    var config = Read();
    await using var host = HostComposition.Create(config);
    Check(config.Profile == DeploymentProfile.Portable && host.RegisteredCount == 0 && host.EnabledCount == 0);
    Check(config.Database is null && config.Security.RequireHumanApproval && config.Routing.Strategy == RoutingStrategy.OfflineOnly);
    Check(Path.IsPathFullyQualified(config.DataDirectory) && config.RecoveryDirectory == Path.Combine(config.DataDirectory, "recovery"));
}

static async Task ReferenceProfile()
{
    var config = Read("""{"profile":"macosReference"}""", host: HostPlatform.Macos);
    await using var host = HostComposition.Create(config);
    Check(host.RegisteredCount == 1 && host.EnabledCount == 0);
    Check(config.Routing.Strategy == RoutingStrategy.SubscriptionFirst &&
        config.Routing.PreferredProviders.SequenceEqual(["codex"]) && config.Resources.AllowSubscription);
    Check(config.Database is { Credentials: CredentialBackend.LegacyKeychain } database && database.Map.SupportsCurrentLineage &&
        database.Connections.Select(item => item.Purpose).ToHashSet().SetEquals(Enum.GetValues<PostgreSqlConnectionPurpose>()));
    Check(Path.GetFileName(config.RecoveryDirectory) == ".engineering-orchestrator");
    await Reject<ConfigurationException>(() => Task.FromResult(Read("""{"profile":"macosReference"}""", host: HostPlatform.Windows)));
}

static Task Precedence()
{
    var basePath = Path.Combine(Path.GetTempPath(), "file-override");
    var data = Path.Combine(Path.GetTempPath(), "env-override");
    var recovery = Path.Combine(Path.GetTempPath(), "explicit-recovery");
    var config = Read(JsonSerializer.Serialize(new { profile = "macosReference", dataDirectory = basePath, recoveryDirectory = recovery }),
        key => key switch { "ORCHESTRIX_PROFILE" => "portable", "ORCHESTRIX_DATA_DIRECTORY" => data, _ => null },
        HostPlatform.Linux);
    Check(config.Profile == DeploymentProfile.Portable && config.Database is null && config.DataDirectory == data &&
        config.RecoveryDirectory == recovery);
    return Reject<ConfigurationException>(() => Task.FromResult(Read("{}", _ => "")));
}

static async Task StrictJson()
{
    foreach (var json in new[] {
        """{"deployment":"native","deployment":"container"}""", """{"dbPassword":"fixture"}""",
        """{"database":null}""", """{"profile":0}""", """{"database":{"identity":"legacy","credentials":"none","password":"fixture"}}""",
        """{"providers":[{"id":"codex","adapter":"codex","endpoint":{"kind":"localProcess","executable":"codex"}}]}""",
        """{"dataDirectory":"relative/location"}""", """{"resources":{"maximumDurationSeconds":0}}""" })
    {
        await Reject<ConfigurationException>(() => Task.FromResult(Read(json)));
    }
}

static async Task Routing()
{
    var config = Read("""{"routing":{"strategy":"weighted","weights":[{"objective":"cost","weight":0.2},{"objective":"privacy","weight":0.8}]}}""");
    Check(config.Routing.Weights.Length == 2 && config.Routing.Weights[1].Objective == RoutingObjective.Privacy);
    foreach (var json in new[] {
        """{"routing":{"strategy":"weighted"}}""",
        """{"routing":{"strategy":"localFirst","weights":[{"objective":"quality","weight":1}]}}""",
        """{"routing":{"strategy":"weighted","weights":[{"objective":"latency","weight":1},{"objective":"latency","weight":0.5}]}}""",
        """{"routing":{"strategy":"explicitProvider","preferredProviders":["unregistered"]}}""" })
    {
        await Reject<ConfigurationException>(() => Task.FromResult(Read(json)));
    }

    foreach (var strategy in new[] { "subscriptionFirst", "localFirst", "costFirst", "qualityFirst", "latencyFirst", "privacyFirst", "cloudOnly", "offlineOnly" })
        Read($$$"""{"routing":{"strategy":"{{{strategy}}}"}}""");
}

static string ProviderFile(string id = "codex", string adapter = "codex", string kind = "localProcess",
    string properties = """ "executable":"fixture-nonexistent-codex" """, string route = "explicitProvider") =>
    $$$"""
    {"providers":[{"id":"{{{id}}}","adapter":"{{{adapter}}}","enabled":true,"endpoint":{"kind":"{{{kind}}}",{{{properties}}}}}],
     "routing":{"strategy":"{{{route}}}","preferredProviders":["{{{id}}}"]},
     "resources":{"allowSubscription":true},"security":{"allowAgentExecution":true}}
    """;

static async Task StaticRegistration()
{
    await using var host = HostComposition.Create(Read(ProviderFile()));
    Check(host.EnabledCount == 1 && host.RegisteredCount == 1);
    // The registry must not try to locate or start the deliberately absent executable.
}

static async Task UnavailableProviders()
{
    await Reject<ConfigurationException>(() => Task.FromResult(HostComposition.Create(Read(ProviderFile("other", "other")))),
        "no installed adapter");
    await Reject<ConfigurationException>(() => Task.FromResult(HostComposition.Create(Read(ProviderFile(route: "offlineOnly")))),
        "offline-only");
    await Reject<ConfigurationException>(() => Task.FromResult(HostComposition.Create(Read(ProviderFile().Replace(
        "\"allowSubscription\":true", "\"allowSubscription\":false")))), "policies prohibit");
    var endpoint = """{"id":"duplicate","adapter":"other","enabled":false,"endpoint":{"kind":"localProcess","executable":"fixture"}}""";
    await Reject<ConfigurationException>(() => Task.FromResult(Read($$$"""{"providers":[{{{endpoint}}},{{{endpoint}}}]}""")), "unique");
}

static async Task BadEndpoints()
{
    foreach (var (kind, property) in new[] {
        ("localProcess", """ "executable":"directory/injection" """),
        ("remoteHttps", """ "address":"http://remote.invalid" """),
        ("remoteHttps", """ "address":"https://fixture:fixture@remote.invalid" """),
        ("remoteHttps", """ "address":"https://remote.invalid/api?fixture=payload" """),
        ("localHttp", """ "address":"http://service.invalid" """) })
        await Reject<ConfigurationException>(() => Task.FromResult(Read(ProviderFile(kind: kind, properties: property))), "endpoint");

    Read(ProviderFile(kind: "localHttp", properties: """ "address":"http://127.0.0.1:1234/inference" """));
    Read(ProviderFile(kind: "remoteHttps", properties: """ "address":"https://remote.invalid/inference" """));
}

static async Task IdentityMaps()
{
    Check(PostgreSqlDeploymentIdentity.Legacy.GetConnectionIdentity(ProductionRuntime) ==
        ("engineering_orchestrator", "orchestrator_app"));
    var renamed = Read("""{"database":{"identity":"orchestrix"}}""").Database!.Map;
    Check(renamed.GetConnectionIdentity(TestMigration) == ("orchestrix_test", "orchestrix_test_migrator"));
    Check(!renamed.SupportsCurrentLineage);
    await Reject<ArgumentException>(() => Task.FromResult(new PostgreSqlConnectionOptions(
        TestRuntime, PostgreSqlTlsMode.VerifyFull, renamed) { Database = "orchestrix_test", Username = "orchestrix_test" }),
        "lineage");
    var custom = Read("""
        {"database":{"identity":"custom","customIdentity":{
          "production":{"database":"engine","owner":"engine_owner","migrator":"engine_migrate","runtime":"engine_runtime"},
          "test":{"database":"check","owner":"check_owner","migrator":"check_migrate","runtime":"check_runtime"}}}}
        """).Database!.Map;
    Check(custom.GetConnectionIdentity(TestRuntime) == ("check", "check_runtime") && !custom.SupportsCurrentLineage);
    var collision = custom with { Test = custom.Test with { Owner = custom.Production.Migrator } };
    await Reject<ArgumentException>(() => { collision.Validate(); return Task.CompletedTask; });
    await Reject<ConfigurationException>(() => Task.FromResult(Read(DatabaseFile(identity: "orchestrix"))), "lineage");
}

static string DatabaseFile(string host = "remote.invalid", string tls = "verifyFull", string identity = "legacy",
    string backend = "environment", string? reference = "ORCHESTRIX_SECRET_FIXTURE_TEST", string extra = "") =>
    $$$"""
      {"database":{"identity":"{{{identity}}}","credentials":"{{{backend}}}","connections":[
      {"purpose":"testRuntime","host":"{{{host}}}","port":5432,"tlsMode":"{{{tls}}}","credentialReference":{{{JsonSerializer.Serialize(reference)}}}}{{{extra}}}]}}
      """;

static async Task DatabaseCrossover()
{
    var otherPurpose = """
        ,{"purpose":"productionRuntime","host":"remote.invalid","port":5432,"tlsMode":"verifyFull","credentialReference":"ORCHESTRIX_SECRET_FIXTURE_TEST"}
        """;
    await Reject<ConfigurationException>(() => Task.FromResult(Read(DatabaseFile(extra: otherPurpose))), "unique");
    await Reject<ConfigurationException>(() => Task.FromResult(Read(DatabaseFile(extra: otherPurpose.Replace("productionRuntime", "testRuntime")))), "distinct purposes");
    await Reject<ConfigurationException>(() => Task.FromResult(Read(DatabaseFile(reference: "PGPASSWORD"))), "references");
}

static async Task TransportSecurity()
{
    var db = Read(DatabaseFile()).Database!;
    var options = db.OptionsFor(db.Connections.Single());
    Check(options.Purpose == TestRuntime && options.Host == "remote.invalid" &&
        options.TlsMode == PostgreSqlTlsMode.VerifyFull && options.Username == "orchestrator_test");
    await Reject<ConfigurationException>(() => Task.FromResult(Read(DatabaseFile(tls: "disableOnLoopback"))), "transport");
    Read(DatabaseFile("::1", "disableOnLoopback"));
}

static async Task KeychainBoundary()
{
    var json = DatabaseFile("127.0.0.1", "disableOnLoopback", backend: "legacyKeychain", reference: null);
    Read(json, host: HostPlatform.Macos);
    await Reject<ConfigurationException>(() => Task.FromResult(Read(json, host: HostPlatform.Linux)), "native macOS");
    await Reject<ConfigurationException>(() => Task.FromResult(Read(json, host: HostPlatform.Windows)), "native macOS");
    await Reject<ConfigurationException>(() => Task.FromResult(Read(json.Replace("127.0.0.1", "localhost"),
        host: HostPlatform.Macos)), "literal loopback");
}

static async Task CredentialBoundaries()
{
    var config = Read(DatabaseFile()).Database!;
    var reads = new List<string>();
    var reader = new EnvironmentCredentials(config.Connections, key => { reads.Add(key); return "synthetic-value"; });
    await Reject<ConfigurationException>(() => reader.ReadAsync(ProductionRuntime, default).AsTask(), "unavailable");
    using var cancellation = new CancellationTokenSource();
    cancellation.Cancel();
    await Reject<OperationCanceledException>(() => reader.ReadAsync(TestRuntime, cancellation.Token).AsTask());
    Check(reads.Count == 0);
    Check(await reader.ReadAsync(TestRuntime, default) == "synthetic-value");
    Check(reads.SequenceEqual(["ORCHESTRIX_SECRET_FIXTURE_TEST"]));
    await Reject<ConfigurationException>(() => new EnvironmentCredentials(config.Connections, _ => null)
        .ReadAsync(TestRuntime, default).AsTask(), "unavailable");
}

static async Task LazyPool()
{
    // Use an isolated synthetic environment variable. Resolve no credentials from the host.
    var key = "ORCHESTRIX_SECRET_FIXTURE_" + Guid.NewGuid().ToString("N").ToUpperInvariant();
    Environment.SetEnvironmentVariable(key, "synthetic-password");
    try
    {
        await using var host = HostComposition.Create(Read(DatabaseFile(reference: key)));
        await Reject<ConfigurationException>(() => host.CreateDatabaseSourceAsync(ProductionRuntime, default).AsTask(), "unconfigured");
        await using var pool = await host.CreateDatabaseSourceAsync(TestRuntime, default);
    }
    finally
    {
        Environment.SetEnvironmentVariable(key, null);
    }
}

static async Task NativeInference()
{
    await using var fixture = new NativeInferenceFixture();
    Check(fixture.StaticRegistration is { Enabled: true, Capabilities.Funding: ExecutionFunding.Local } &&
        fixture.ModeSupport(ExecutionMode.AgentExecution) == CapabilitySupport.Unsupported && fixture.Acquisitions == 0);
    var request = NativeInferenceFixture.Request();
    var result = await fixture.Run(request);
    Check(result.Outcome == Succeeded && result.FinalResponse == "fixture-output" && result.Consumption.Attempts == 1);
    Check(result.Consumption.Tokens?.TotalTokens == 7 && fixture.TransportCalls == 1);
}

static async Task ExplicitSandbox()
{
    await using var fixture = new NativeInferenceFixture();
    var request = NativeInferenceFixture.Request();
    var result = await fixture.Run(request with { Requirements = request.Requirements with {
        Enforcement = new() { Sandbox = ExecutionSandbox.ReadOnly } } });
    Check(result.Outcome == CapabilityIncompatible &&
        result.PolicyReason?.Capability == ExecutionPolicyCapability.Sandbox && fixture.Acquisitions == 0);
}

static async Task UnknownUsage()
{
    await using var missing = new NativeInferenceFixture(_ => Task.FromResult(NativeInferenceFixture.Success() with { Usage = null }));
    await using var zero = new NativeInferenceFixture(_ => Task.FromResult(NativeInferenceFixture.Success() with { Usage = new(0, 0, null, 0, null) }));
    var request = NativeInferenceFixture.Request();
    var unreported = await missing.Run(request);
    var reported = await zero.Run(request);
    Check(unreported.Outcome == Succeeded && unreported.Consumption.Tokens is null && unreported.Consumption.MeteredSpend is null);
    Check(reported.Outcome == Succeeded && reported.Consumption.Tokens?.TotalTokens == 0 && reported.Consumption.MeteredSpend is null);
}

static async Task IncompatibleModes()
{
    await using var fixture = new NativeInferenceFixture();
    var request = NativeInferenceFixture.Request();
    var agent = request with
    {
        Execution = new("fixture-input", "fixture-model", new("fixture-effort"), Path.GetTempPath()),
        Requirements = new(ExecutionMode.AgentExecution)
    };
    var denied = await fixture.Run(agent);
    Check(denied.Reason == CoordinationReason.ExecutionModeUnsupported &&
        denied.PolicyReason?.Code == ExecutionPolicyReasonCode.CapabilityUnsupported && fixture.Acquisitions == 0);

    foreach (var (support, expected) in new[] {
        (CapabilitySupport.Unknown, ExecutionPolicyReasonCode.CapabilityUnknown),
        (CapabilitySupport.Unverified, ExecutionPolicyReasonCode.CapabilityUnverified) })
    {
        await using var unconfirmed = new NativeInferenceFixture(pureSupport: support);
        var result = await unconfirmed.Run(request);
        Check(result.Outcome == CapabilityIncompatible && result.PolicyReason?.Code == expected && unconfirmed.Acquisitions == 0);
    }
}

static async Task Cancellation()
{
    await using var fixture = new NativeInferenceFixture(NativeInferenceFixture.Hold);
    using var cancellation = new CancellationTokenSource();
    using var preCancelled = new CancellationTokenSource();
    preCancelled.Cancel();
    var request = NativeInferenceFixture.Request();
    Check((await fixture.Run(request, preCancelled.Token)).Outcome == Cancelled && fixture.Acquisitions == 0);
    var run = fixture.Run(request, cancellation.Token);
    await fixture.Dispatched.Task.WaitAsync(TimeSpan.FromSeconds(5));
    cancellation.Cancel();
    Check((await run.WaitAsync(TimeSpan.FromSeconds(5))).Reason == CoordinationReason.CallerCancelled);
    await fixture.TransportCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
}

static async Task ExecutionTimeout()
{
    var clock = new FixtureClock();
    await using var fixture = new NativeInferenceFixture(NativeInferenceFixture.Hold, clock: clock);
    var request = NativeInferenceFixture.Request(TimeSpan.FromSeconds(1));
    var run = fixture.Run(request);
    await fixture.Dispatched.Task.WaitAsync(TimeSpan.FromSeconds(5));
    clock.Advance(TimeSpan.FromSeconds(2));
    var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
    Check(result.Outcome == TimedOut && result.Reason == CoordinationReason.ExecutionDeadlineExceeded &&
        result.Consumption.Attempts == 1);
    await fixture.TransportCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
}

static async Task InvalidReply()
{
    await using var fixture = new NativeInferenceFixture(_ => Task.FromResult(NativeInferenceFixture.Success() with
    {
        Usage = new(-1, 0, null, 0, null)
    }));
    var result = await fixture.Run(NativeInferenceFixture.Request());
    Check(result.Outcome == ResultValidationFailed && result.Reason == CoordinationReason.InvalidProviderResult &&
        result.FinalResponse is null && result.Consumption.Tokens is null);
}

static async Task ProviderError()
{
    await using var fixture = new NativeInferenceFixture(_ => throw new InvalidOperationException("synthetic-private-payload"));
    var result = await fixture.Run(NativeInferenceFixture.Request());
    Check(result.Outcome == ExecutionFailed && result.Reason == CoordinationReason.ProviderExecutionException &&
        result.FinalResponse is null && !JsonSerializer.Serialize(result).Contains("synthetic-private-payload") &&
        fixture.AlternativeAcquisitions == 0 && fixture.TransportCalls == 1);
    var absent = await fixture.Run(NativeInferenceFixture.Request() with { ProviderId = "unknown-fixture" });
    Check(absent.Reason == CoordinationReason.ProviderUnknown && fixture.AlternativeAcquisitions == 0);
}

static async Task PolicyDenials()
{
    await using var fixture = new NativeInferenceFixture();
    var request = NativeInferenceFixture.Request();
    var grant = request.ExecutionAuthorisation;
    var approval = await fixture.Run(request with { ExecutionAuthorisation = grant with { HumanApprovalGranted = false } });
    Check(approval.Outcome == ApprovalRequired && fixture.Acquisitions == 0);
    var scope = new ExecutionAccessScope() { Access = ExecutionAccess.ExternalDataDisclosure };
    var disclosure = await fixture.Run(request with {
        Requirements = request.Requirements with { RequiredAccess = scope },
        ExecutionAuthorisation = grant with { GrantedAccess = scope }
    });
    Check(disclosure.Outcome == ExecutionPolicyDenied && fixture.Acquisitions == 0);

    var registry = new ProviderRegistry();
    registry.Register(Orchestrix.Providers.Codex.CodexProvider.Descriptor, true,
        _ => throw new InvalidOperationException("Policy must deny acquisition."));
    await using var host = new HostComposition(registry, Read(), TimeProvider.System);
    var agent = await host.ExecuteAsync(request with
    {
        ProviderId = "codex",
        Execution = new("fixture-input", "fixture-model", new("fixture-effort"), Path.GetTempPath()),
        Requirements = new(ExecutionMode.AgentExecution),
        ExecutionAuthorisation = grant with { AllowedModes = [ExecutionMode.AgentExecution, ExecutionMode.AgentExecution] }
    }, default);
    Check(agent.Outcome == ExecutionPolicyDenied && agent.PolicyReason?.Code == ExecutionPolicyReasonCode.ModeNotAuthorised);
}

static async Task BudgetDenials()
{
    await using var fixture = new NativeInferenceFixture();
    var request = NativeInferenceFixture.Request();
    var limit = await fixture.Run(request with { Estimate = request.Estimate with { Duration = TimeSpan.FromMinutes(6) } });
    Check(limit.Outcome == BudgetDenied && limit.InitialBudget?.Reason == BudgetReasonCode.DurationLimitExceeded);
    var capacity = await fixture.Run(request with { LocalComputeSlotsAvailable = 0 });
    Check(capacity.Outcome == BudgetDeferred && capacity.InitialBudget?.Reason == BudgetReasonCode.LocalCapacityInsufficient);
    var tier = await fixture.Run(request with {
        Tier = new("fixture-tier", "", "") { Kind = ServiceTierKind.Priority },
        SpendingAuthorisation = new() { PriorityTier = true, PaidFallback = true }
    });
    Check(tier.Outcome == CapabilityIncompatible && tier.Reason == CoordinationReason.PolicyBindingUnsupported);
    Check(fixture.Acquisitions == 0 && fixture.AlternativeAcquisitions == 0);
}

static Task CodexEnvironment()
{
    // Inspect the start information only. The Codex executable is never started.
    var type = typeof(Orchestrix.Providers.Codex.CodexProvider).Assembly.GetType("Orchestrix.Providers.Codex.CodexProcess")!;
    var method = type.GetMethod("CreateStartInfo", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
    const string fixture = "orchestrix_secret_FIXTURE_PROCESS";
    Environment.SetEnvironmentVariable(fixture, "synthetic-secret");
    try
    {
        var info = (System.Diagnostics.ProcessStartInfo)method.Invoke(null, ["nonexistent-fixture", null])!;
        Check(!info.Environment.ContainsKey(fixture) && !info.UseShellExecute);
        return Task.CompletedTask;
    }
    finally
    {
        Environment.SetEnvironmentVariable(fixture, null);
    }
}

sealed class VerificationFailure(int line) : Exception
{
    internal int Line { get; } = line;
}
