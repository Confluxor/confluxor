using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Orchestrix.Providers.Codex;

if (args is ["--synthetic-child-environment-test"])
{
    await ExecutionTests.ExerciseSyntheticChildEnvironment();
    return 0;
}

var policyCompatibilityOnly = args is ["--policy-compatibility"];
var persistenceOnly = args is ["--persistence-contracts"];
if (args.Length != 0 && !policyCompatibilityOnly && !persistenceOnly)
    return await FakeCodex.RunAsync(args);

(string Name, Func<Task> Run)[] tests =
[
    (nameof(TransportTests.CorrelatesConcurrentResponses), TransportTests.CorrelatesConcurrentResponses),
    (nameof(TransportTests.RejectsMalformedJson), TransportTests.RejectsMalformedJson),
    (nameof(TransportTests.RejectsMalformedEnvelope), TransportTests.RejectsMalformedEnvelope),
    (nameof(TransportTests.ReportsRemoteErrorAndRejectsServerRequests), TransportTests.ReportsRemoteErrorAndRejectsServerRequests),
    (nameof(TransportTests.ReportsUnexpectedProcessExit), TransportTests.ReportsUnexpectedProcessExit),
    (nameof(TransportTests.CancelsRequestAndIgnoresLateResponse), TransportTests.CancelsRequestAndIgnoresLateResponse),
    (nameof(TransportTests.TimesOutRequestWithoutClosingConnection), TransportTests.TimesOutRequestWithoutClosingConnection),
    (nameof(TransportTests.ShutsDownViaEof), TransportTests.ShutsDownViaEof),
    (nameof(TransportTests.ReportsMissingExecutable), TransportTests.ReportsMissingExecutable),
    (nameof(DiscoveryTests.PaginatesAndExcludesHiddenModels), DiscoveryTests.PaginatesAndExcludesHiddenModels),
    (nameof(DiscoveryTests.SupportsExplicitHiddenDiscoveryAndDetectsCursorLoops), DiscoveryTests.SupportsExplicitHiddenDiscoveryAndDetectsCursorLoops),
    (nameof(DiscoveryTests.ParsesSparseQuotaRead), DiscoveryTests.ParsesSparseQuotaRead),
    (nameof(DiscoveryTests.ParsesCreditBalanceAndResetDetails), DiscoveryTests.ParsesCreditBalanceAndResetDetails),
    (nameof(DiscoveryTests.MergesSparseQuotaNotificationsInWireOrder), DiscoveryTests.MergesSparseQuotaNotificationsInWireOrder),
    (nameof(DiscoveryTests.ExplicitQuotaReceiptUsesInjectedClock), DiscoveryTests.ExplicitQuotaReceiptUsesInjectedClock),
    (nameof(DiscoveryTests.CachedQuotaAndSparseUpdatesRetainOldestReceipt), DiscoveryTests.CachedQuotaAndSparseUpdatesRetainOldestReceipt),
    (nameof(DiscoveryTests.ChecksProviderHealthThroughAppServer), DiscoveryTests.ChecksProviderHealthThroughAppServer),
    (nameof(DiscoveryTests.DisposedProviderCannotLaunchExecution), DiscoveryTests.DisposedProviderCannotLaunchExecution),
    (nameof(ExecutionTests.DeclaresProviderCapabilities), ExecutionTests.DeclaresProviderCapabilities),
    (nameof(ExecutionTests.PreservesDefaultAgentExecution), ExecutionTests.PreservesDefaultAgentExecution),
    (nameof(ExecutionTests.RejectsUnsupportedModesBeforeStartingExecutionProcesses), ExecutionTests.RejectsUnsupportedModesBeforeStartingExecutionProcesses),
    (nameof(ExecutionTests.ParsesJsonlAndCountsTokensOnce), ExecutionTests.ParsesJsonlAndCountsTokensOnce),
    (nameof(ExecutionTests.SupportsWorkspaceWriteWhenRequested), ExecutionTests.SupportsWorkspaceWriteWhenRequested),
    (nameof(ExecutionTests.ClassifiesAndDeduplicatesToolItems), ExecutionTests.ClassifiesAndDeduplicatesToolItems),
    (nameof(ExecutionTests.ReportsCompletedStreamWithZeroObservedTools), ExecutionTests.ReportsCompletedStreamWithZeroObservedTools),
    (nameof(ExecutionTests.PreservesPartialToolEvidence), ExecutionTests.PreservesPartialToolEvidence),
    (nameof(ExecutionTests.PreservesCodexHomeAndStripsAuthenticationOverrides), ExecutionTests.PreservesCodexHomeAndStripsAuthenticationOverrides),
    (nameof(ExecutionTests.RejectsWorkspaceWhenProjectRulesCouldBeLost), ExecutionTests.RejectsWorkspaceWhenProjectRulesCouldBeLost),
    (nameof(ExecutionTests.HandlesOptionalUsageCounters), ExecutionTests.HandlesOptionalUsageCounters),
    (nameof(ExecutionTests.ClassifiesFailedAndIncompleteExecutions), ExecutionTests.ClassifiesFailedAndIncompleteExecutions),
    (nameof(ExecutionTests.RefusesExecutionWhenSubscriptionLoginIsUnavailable), ExecutionTests.RefusesExecutionWhenSubscriptionLoginIsUnavailable),
    (nameof(ExecutionTests.RejectsSuccessWhenPromptDeliveryFails), ExecutionTests.RejectsSuccessWhenPromptDeliveryFails),
    (nameof(ExecutionTests.CancelsRunningExecution), ExecutionTests.CancelsRunningExecution),
    (nameof(ExecutionTests.TimesOutExecution), ExecutionTests.TimesOutExecution),
    (nameof(RegistryTests.EnumeratesStaticRegistrationsWithoutStartingFactories), RegistryTests.EnumeratesStaticRegistrationsWithoutStartingFactories),
    (nameof(RegistryTests.RejectsDuplicateIdentifiersAndPreservesOriginal), RegistryTests.RejectsDuplicateIdentifiersAndPreservesOriginal),
    (nameof(RegistryTests.RejectsUnknownIdentifiers), RegistryTests.RejectsUnknownIdentifiers),
    (nameof(RegistryTests.RejectsDisabledAcquisition), RegistryTests.RejectsDisabledAcquisition),
    (nameof(RegistryTests.FiltersOnlyConfirmedExecutionModes), RegistryTests.FiltersOnlyConfirmedExecutionModes),
    (nameof(RegistryTests.InitializesLazilyAndReusesInstance), RegistryTests.InitializesLazilyAndReusesInstance),
    (nameof(RegistryTests.SharesConcurrentAcquisitions), RegistryTests.SharesConcurrentAcquisitions),
    (nameof(RegistryTests.SharesFailureAndAllowsExplicitRetry), RegistryTests.SharesFailureAndAllowsExplicitRetry),
    (nameof(RegistryTests.PrecancelledAcquisitionDoesNotInitialize), RegistryTests.PrecancelledAcquisitionDoesNotInitialize),
    (nameof(RegistryTests.CancellingOneWaiterPreservesSharedInitialization), RegistryTests.CancellingOneWaiterPreservesSharedInitialization),
    (nameof(RegistryTests.ShutdownCancelsCooperativeFactory), RegistryTests.ShutdownCancelsCooperativeFactory),
    (nameof(RegistryTests.ShutdownDisposesLateFactoryResult), RegistryTests.ShutdownDisposesLateFactoryResult),
    (nameof(RegistryTests.DisposesEachOwnedInstanceOnceEvenWhenDisposalFails), RegistryTests.DisposesEachOwnedInstanceOnceEvenWhenDisposalFails),
    (nameof(RegistryTests.DiscoversCodexWithoutConnecting), RegistryTests.DiscoversCodexWithoutConnecting),
    (nameof(RegistryTests.AcquiresCodexThroughFixtureProcess), RegistryTests.AcquiresCodexThroughFixtureProcess),
    (nameof(PolicyTests.DefaultDeniesModeAndAccess), PolicyTests.DefaultDeniesModeAndAccess),
    (nameof(PolicyTests.AllowsOnlyExplicitlyRequiredAccess), PolicyTests.AllowsOnlyExplicitlyRequiredAccess),
    (nameof(PolicyTests.RejectsUnsupportedExecutionMode), PolicyTests.RejectsUnsupportedExecutionMode),
    (nameof(PolicyTests.RejectsDisabledAndUnregisteredProviders), PolicyTests.RejectsDisabledAndUnregisteredProviders),
    (nameof(PolicyTests.RejectsUnknownRequiredCapabilities), PolicyTests.RejectsUnknownRequiredCapabilities),
    (nameof(PolicyTests.RejectsUnverifiedRequiredCapabilities), PolicyTests.RejectsUnverifiedRequiredCapabilities),
    (nameof(PolicyTests.RequiresPreventiveIsolationDespiteTelemetry), PolicyTests.RequiresPreventiveIsolationDespiteTelemetry),
    (nameof(PolicyTests.RequiresIsolationForOmittedAccess), PolicyTests.RequiresIsolationForOmittedAccess),
    (nameof(PolicyTests.DistinguishesReadAndWriteAllowlists), PolicyTests.DistinguishesReadAndWriteAllowlists),
    (nameof(PolicyTests.RequiresPathEnforcementDespiteSandboxSupport), PolicyTests.RequiresPathEnforcementDespiteSandboxSupport),
    (nameof(PolicyTests.HonoursCallerWorkspaceBoundary), PolicyTests.HonoursCallerWorkspaceBoundary),
    (nameof(PolicyTests.RequiresRootForExplicitWorkspaceEnforcement), PolicyTests.RequiresRootForExplicitWorkspaceEnforcement),
    (nameof(PolicyTests.RejectsAmbiguousPathIdentifiers), PolicyTests.RejectsAmbiguousPathIdentifiers),
    (nameof(PolicyTests.DeniesUnauthorisedNetworkWebBrowserAndDisclosure), PolicyTests.DeniesUnauthorisedNetworkWebBrowserAndDisclosure),
    (nameof(PolicyTests.EnforcesBothMcpAllowlists), PolicyTests.EnforcesBothMcpAllowlists),
    (nameof(PolicyTests.EmptyAllowlistsGrantNoTargets), PolicyTests.EmptyAllowlistsGrantNoTargets),
    (nameof(PolicyTests.RequiresExplicitHumanApprovalForExternalSideEffects), PolicyTests.RequiresExplicitHumanApprovalForExternalSideEffects),
    (nameof(PolicyTests.SupportsCallerAndTaskApprovalRequirements), PolicyTests.SupportsCallerAndTaskApprovalRequirements),
    (nameof(PolicyTests.HardDenialTakesPrecedenceAndApprovalCannotOverrideIt), PolicyTests.HardDenialTakesPrecedenceAndApprovalCannotOverrideIt),
    (nameof(PolicyTests.ReusesModesAndSeparatesProfileRequirementsFromGrants), PolicyTests.ReusesModesAndSeparatesProfileRequirementsFromGrants),
    (nameof(PolicyTests.KeepsExternalDisclosureSeparateFromPureInference), PolicyTests.KeepsExternalDisclosureSeparateFromPureInference),
    (nameof(PolicyTests.KeepsCodexIsolationClaimsConservative), PolicyTests.KeepsCodexIsolationClaimsConservative),
    (nameof(PolicyTests.ReturnsDeterministicSanitisedReasons), PolicyTests.ReturnsDeterministicSanitisedReasons),
    (nameof(PolicyTests.EvaluatesRegistryMetadataWithoutInitialisingProviders), PolicyTests.EvaluatesRegistryMetadataWithoutInitialisingProviders),
    .. BudgetTests.Cases,
    .. CoordinatorTests.Cases,
    .. CoordinatorTests.DurableCases,
    .. CodexCoordinationTests.Cases,
    .. PolicyCompatibilityTests.Cases,
    .. PersistenceTests.Cases
];

if (policyCompatibilityOnly)
    tests = PolicyCompatibilityTests.Cases;
else if (persistenceOnly)
    tests = PersistenceTests.Cases;

var failures = 0;
foreach (var (name, run) in tests)
{
    try
    {
        await run().WaitAsync(TimeSpan.FromSeconds(15));
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception error)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {name}: {error}");
    }
}

Console.WriteLine($"{tests.Length - failures}/{tests.Length} tests passed.");
return failures == 0 ? 0 : 1;

internal static class Check
{
    internal static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, got {actual}.");
    }

    internal static void Sequence<T>(IEnumerable<T> expected, IEnumerable<T> actual)
    {
        if (!expected.SequenceEqual(actual))
            throw new InvalidOperationException(
                $"Expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}].");
    }

    internal static async Task<T> ThrowsAsync<T>(Func<Task> run) where T : Exception
    {
        try
        {
            await run();
        }
        catch (T expected)
        {
            return expected;
        }

        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}

internal static class TestData
{
    internal static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    internal static JsonElement Json(string value)
    {
        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }

    internal static JsonElement JsonFixture(string name) => Json(File.ReadAllText(Fixture(name)));

    internal static CodexOptions Options() => new()
    {
        ExecutablePath = Path.Combine(AppContext.BaseDirectory, "Orchestrix.Providers.Codex.Tests"
            + (OperatingSystem.IsWindows() ? ".exe" : "")),
        RequestTimeout = TimeSpan.FromSeconds(5),
        ExecutionTimeout = TimeSpan.FromSeconds(5),
        ShutdownTimeout = TimeSpan.FromSeconds(2)
    };

    internal static Task<CodexJsonRpcClient> ConnectAsync(CodexOptions? options = null, ILogger? logger = null) =>
        CodexJsonRpcClient.ConnectAsync(options ?? Options(), logger ?? NullLogger.Instance, CancellationToken.None);
}

internal sealed class TestDirectory : IDisposable
{
    internal string Path { get; } = Directory.CreateTempSubdirectory("orchestrator-codex-tests-").FullName;

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
