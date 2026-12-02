using System.Globalization;
using Orchestrator.Core;
using Orchestrator.Providers.Codex;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, signal) =>
{
    signal.Cancel = true;
    cancellation.Cancel();
};
return await SmokeCli.RunAsync(args, cancellation.Token);

internal static class SmokeCli
{
    private const string ExpectedResponse = "ORCHESTRATOR_READY";
    private const string Prompt = "Do not use tools or execute commands.\nReply with exactly " + ExpectedResponse + ".";
    private const int success = 0;
    private const int failure = 1;
    private const int invalidArguments = 2;
    private static readonly TimeSpan ExecutionTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan CoordinationTimeout = TimeSpan.FromSeconds(210);

    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken,
        CodexOptions? options = null)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return success;
        }

        var command = args[0];
        string? model = null;
        string? effort = null;
        switch (command)
        {
            case "health" or "discover" when args.Length == 1:
                break;
            case "execute":
                if (!TryParseExecutionArguments(args, out model, out effort))
                {
                    Console.WriteLine($"Smoke test exit code: {invalidArguments}");
                    return invalidArguments;
                }
                break;
            default:
                PrintUsage();
                return invalidArguments;
        }

        int exitCode;
        try
        {
            options = (options ?? new()) with { ExecutionTimeout = ExecutionTimeout };
            if (command == "execute")
            {
                var workspace = Directory.CreateTempSubdirectory("codex-smoke-");
                try
                {
                    await using var registry = new ProviderRegistry();
                    CodexProvider.Register(registry, enabled: true, options: options);
                    var coordinator = new ExecutionCoordinator(registry, options.TimeProvider);
                    var result = await coordinator.ExecuteAsync(
                        CreateRequest(model!, effort!, workspace.FullName), cancellationToken);
                    ReportCoordination(result);
                    exitCode = result.Outcome == CoordinatedExecutionOutcome.Succeeded ? success : failure;
                }
                finally
                {
                    // Registry draining finishes before removing the working directory.
                    workspace.Delete();
                }
            }
            else
            {
                await using var registry = new ProviderRegistry();
                CodexProvider.Register(registry, enabled: true, options: options);
                var provider = (CodexProvider)await registry.AcquireAsync(
                    CodexProvider.Descriptor.ProviderId, cancellationToken);
                exitCode = command == "health"
                    ? await CheckHealthAsync(provider, cancellationToken)
                    : await DiscoverAsync(provider, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Console.Error.WriteLine("Smoke test cancelled.");
            exitCode = failure;
        }
        catch (Exception)
        {
            // Provider and OS exceptions can contain protocol data or sensitive paths.
            Console.Error.WriteLine("Smoke test failed while connecting to or using the Codex provider.");
            exitCode = failure;
        }

        if (command == "health")
            Console.WriteLine($"Health status: {(exitCode == success ? ProviderHealthStatus.Healthy : ProviderHealthStatus.Unavailable)}");
        Console.WriteLine($"Smoke test exit code: {exitCode}");
        return exitCode;
    }

    internal static CoordinatedExecutionRequest CreateRequest(string model, string effort, string workspace) =>
        new(CodexProvider.Descriptor.ProviderId, "codex-smoke",
            new(Prompt, model, new ReasoningEffort(effort), workspace, ExecutionSandbox.ReadOnly, ExecutionTimeout),
            new(ExecutionMode.AgentExecution)
            {
                Enforcement = new() { Sandbox = ExecutionSandbox.ReadOnly, RequireToolActivityTelemetry = true }
            },
            new() { AllowedModes = [ExecutionMode.AgentExecution] },
            new() { MaximumDuration = ExecutionTimeout },
            new() { SubscriptionInference = true },
            new() { Duration = ExecutionTimeout }, CoordinationTimeout)
        {
            ValidateModelAndReasoningEffort = true,
            Acceptance = new()
            {
                ExpectedTrimmedResponse = ExpectedResponse,
                RequireZeroObservedToolActivity = true,
                RequireTokenUsage = true,
                RequirePostExecutionQuota = true
            }
        };

    internal static void ReportCoordination(CoordinatedExecutionResult result)
    {
        Console.WriteLine($"Coordinated outcome: {result.Outcome}");
        Console.WriteLine($"Coordination reason: {result.Reason}");
        Console.WriteLine($"Policy reason: {result.PolicyReason?.Code.ToString() ?? "unavailable"}");
        if (result.PolicyReason?.Isolation is { } isolation)
            Console.WriteLine($"Policy isolation requirement: {isolation}");
        Console.WriteLine($"Initial budget reason: {result.InitialBudget?.Reason.ToString() ?? "unavailable"}");
        Console.WriteLine($"Final budget reason: {result.FinalBudget?.Reason.ToString() ?? "unavailable"}");
        Console.WriteLine($"Subscription credit protection: {result.FinalBudget?.CreditProtection.ToString() ?? "unavailable"}");
        foreach (var stage in result.Lifecycle)
            Console.WriteLine($"Stage {stage.Stage}: {stage.Outcome}{(stage.Reason is { } reason ? $" ({reason})" : "")}");

        Console.WriteLine($"Execution dispatch attempts: {ShowNumber(result.Consumption.Attempts)}");
        Console.WriteLine($"Execution status: {result.ProviderStatus?.ToString() ?? "unavailable"}");
        Console.WriteLine($"Process exit code: {ShowNumber(result.ProviderExitCode)}");
        Console.WriteLine($"Execution duration: {ShowNumber(result.Consumption.Duration?.TotalSeconds)} seconds");
        Console.WriteLine(FormattableString.Invariant($"Coordination duration: {result.CoordinationDuration.TotalSeconds:F3} seconds"));
        Console.WriteLine($"Expected response matched: {ShowFlag(result.ExpectedResponseMatched)}");

        var usage = result.Consumption.Tokens;
        Console.WriteLine($"Input tokens: {ShowNumber(usage?.InputTokens)}");
        Console.WriteLine($"Cached input tokens: {ShowNumber(usage?.CachedInputTokens)}");
        Console.WriteLine($"Cache-write input tokens: {ShowNumber(usage?.CacheWriteInputTokens)}");
        Console.WriteLine($"Output tokens: {ShowNumber(usage?.OutputTokens)}");
        Console.WriteLine($"Reasoning output tokens: {ShowNumber(usage?.ReasoningOutputTokens)}");
        Console.WriteLine($"Total tokens: {ShowNumber(usage?.TotalTokens)}");

        var tools = result.ToolActivity;
        Console.WriteLine($"Tool event stream coverage: {tools?.Coverage ?? ToolEventCoverage.Unavailable}");
        if (tools is { Coverage: not ToolEventCoverage.Unavailable })
            Console.WriteLine($"Observed tool items: shell={tools.ShellCommands}, MCP={tools.McpCalls}, "
                + $"file changes={tools.FileChanges}, web search={tools.WebSearches}, other={tools.Other}");
        else
            Console.WriteLine("Observed tool items: unavailable");

        ReportCoordinatedQuota("Quota before execution", result.QuotaBefore);
        ReportCoordinatedQuota("Quota after execution", result.QuotaAfter);
        Console.WriteLine($"Codex usage credit balance delta (after minus before): {ShowNumber(result.UsageCreditBalanceDelta)}");
        Console.WriteLine("Monetary cost: unavailable");
    }

    private static void ReportCoordinatedQuota(string label, CoordinatedQuotaEvidence? evidence)
    {
        if (evidence is null)
        {
            Console.WriteLine($"{label}: unavailable");
            return;
        }

        Console.WriteLine(label);
        Console.WriteLine($"  Ordinary usage allowed: {ShowFlag(evidence.OrdinaryUsageAllowed)}");
        Console.WriteLine($"  Oldest observation: {ShowTimestamp(evidence.ObservedAt)}");
        if (evidence.Observation is { } observation)
        {
            Console.WriteLine($"  Observation origin: {observation.Source}, cached: {ShowFlag(observation.FromCache)}");
            Console.WriteLine($"  Locally received at: {ShowTimestamp(observation.ReceivedAt)}");
            Console.WriteLine($"  Provider-observed at: {ShowTimestamp(observation.ProviderObservedAt)}");
        }
        for (var index = 0; index < evidence.Buckets.Length; index++)
        {
            var bucket = evidence.Buckets[index];
            Console.WriteLine(index == 0 ? "  Main rate limits" : $"  Additional rate limits {index}");
            ReportWindow("Primary", bucket.Primary);
            ReportWindow("Secondary", bucket.Secondary);
            Console.WriteLine($"    Spend control reached: {ShowFlag(bucket.SpendControlReached)}");
            if (bucket.IndividualRemainingPercent is { } remaining)
                Console.WriteLine($"    Individual spend limit remaining: {remaining}%, resets at {ShowTimestamp(bucket.IndividualResetsAt)}");
        }
    }

    static void PrintUsage() => Console.WriteLine("""
        Usage:
          CodexSmokeTest health
          CodexSmokeTest discover
          CodexSmokeTest execute --model <model> --effort <effort> --allow-subscription-inference
        """);

    static bool TryParseExecutionArguments(string[] arguments, out string? model, out string? effort)
    {
        model = null;
        effort = null;
        var authorised = false;

        for (var index = 1; index < arguments.Length; index++)
        {
            switch (arguments[index])
            {
                case "--allow-subscription-inference" when !authorised:
                    authorised = true;
                    break;
                case "--model" when model is null && index + 1 < arguments.Length && IsIdentifier(arguments[index + 1]):
                    model = arguments[++index];
                    break;
                case "--effort" when effort is null && index + 1 < arguments.Length && IsIdentifier(arguments[index + 1]):
                    effort = arguments[++index];
                    break;
                default:
                    Console.Error.WriteLine("Invalid or duplicate execute argument.");
                    PrintUsage();
                    return false;
            }
        }

        if (!authorised)
        {
            Console.Error.WriteLine("Execution requires --allow-subscription-inference.");
            PrintUsage();
            return false;
        }

        if (model is null || effort is null)
        {
            Console.Error.WriteLine("Execution requires both --model and --effort.");
            PrintUsage();
            return false;
        }

        return true;
    }

    static async Task<int> CheckHealthAsync(IProviderHealthCheck provider, CancellationToken cancellationToken)
    {
        var health = await provider.CheckHealthAsync(cancellationToken);
        return health.Status == ProviderHealthStatus.Healthy ? success : failure;
    }

    static async Task<int> DiscoverAsync(CodexProvider provider, CancellationToken cancellationToken)
    {
        var catalogue = await provider.ListModelsAsync(cancellationToken: cancellationToken);
        Console.WriteLine($"Available models: {catalogue.Count}");
        foreach (var item in catalogue)
        {
            Console.WriteLine($"Model: {SafeIdentifier(item.Model)}");
            Console.WriteLine($"  Reasoning efforts: {JoinIdentifiers(item.SupportedReasoningEfforts.Select(option => option.Effort.Id))}");
            Console.WriteLine($"  Service tiers: {JoinIdentifiers(item.SupportedServiceTiers.Select(tier => tier.Id))}");
        }
        ReportQuota("Subscription quota", await provider.ReadQuotaAsync(cancellationToken));
        return success;
    }

    static IEnumerable<RateLimitBucket> QuotaBuckets(QuotaSnapshot snapshot) =>
        snapshot.RateLimitsByLimitId.Values.Prepend(snapshot.RateLimits);

    static void ReportQuota(string heading, QuotaSnapshot snapshot)
    {
        Console.WriteLine(heading);
        Console.WriteLine($"  Ordinary usage allowed: {ShowFlag(snapshot.OrdinaryUsageAllowed)}");
        var bucketNumber = 0;
        foreach (var bucket in QuotaBuckets(snapshot))
        {
            Console.WriteLine(bucketNumber == 0 ? "  Main rate limits" : $"  Additional rate limits {bucketNumber}");
            bucketNumber++;
            ReportWindow("Primary", bucket.Primary);
            ReportWindow("Secondary", bucket.Secondary);
            Console.WriteLine($"    Spend control reached: {ShowFlag(bucket.SpendControlReached)}");
            if (bucket.IndividualLimit is { } spend)
                Console.WriteLine($"    Individual spend limit remaining: {spend.RemainingPercent}%, resets at {ShowTimestamp(spend.ResetsAt)}");
        }
    }

    static void ReportWindow(string label, RateLimitWindow? window)
    {
        if (window is null)
        {
            Console.WriteLine($"    {label}: unavailable");
            return;
        }

        var remaining = Math.Max(0L, 100L - window.UsedPercent);
        var percentage = window.UsedPercent < 0 ? "unavailable" : $"{remaining}%";
        Console.WriteLine($"    {label} remaining: {percentage}, resets at {ShowTimestamp(window.ResetsAt)}");
    }

    static string ShowNumber<T>(T? value) where T : struct, IFormattable =>
        value?.ToString(null, CultureInfo.InvariantCulture) ?? "unavailable";

    static string ShowTimestamp(DateTimeOffset? value) =>
        value?.ToString("O", CultureInfo.InvariantCulture) ?? "unavailable";

    static string ShowFlag(bool? value) => value switch { true => "yes", false => "no", null => "unknown" };

    static bool IsIdentifier(string value) => value.Length is > 0 and <= 128
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or ':');

    static string SafeIdentifier(string value) => IsIdentifier(value) ? value : "[redacted]";

    static string JoinIdentifiers(IEnumerable<string> values) =>
        string.Join(", ", values.Select(SafeIdentifier).DefaultIfEmpty("none reported"));
}
