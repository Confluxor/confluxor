using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Orchestrator.Providers.Codex;

if (args.Length != 0)
    return await FakeCodex.RunAsync(args);

var tests = new (string Name, Func<Task> Run)[]
{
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
    (nameof(DiscoveryTests.ChecksProviderHealthThroughAppServer), DiscoveryTests.ChecksProviderHealthThroughAppServer),
    (nameof(DiscoveryTests.DisposedProviderCannotLaunchExecution), DiscoveryTests.DisposedProviderCannotLaunchExecution),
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
    (nameof(ExecutionTests.TimesOutExecution), ExecutionTests.TimesOutExecution)
};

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
        ExecutablePath = Path.Combine(AppContext.BaseDirectory, "Orchestrator.Providers.Codex.Tests"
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
