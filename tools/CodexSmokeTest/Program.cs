using System.Globalization;
using Orchestrator.Core;
using Orchestrator.Providers.Codex;

const string expectedResponse = "ORCHESTRATOR_READY";
const string prompt = "Do not use tools or execute commands.\nReply with exactly " + expectedResponse + ".";
const int success = 0;
const int failure = 1;
const int invalidArguments = 2;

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
            return invalidArguments;
        break;
    default:
        PrintUsage();
        return invalidArguments;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, signal) =>
{
    signal.Cancel = true;
    cancellation.Cancel();
};

var executionTimeout = TimeSpan.FromSeconds(120);
int exitCode;
try
{
    var options = new CodexOptions { ExecutionTimeout = executionTimeout };
    await using var provider = await CodexProvider.ConnectAsync(options, cancellationToken: cancellation.Token);
    exitCode = command switch
    {
        "health" => await CheckHealthAsync(provider, cancellation.Token),
        "discover" => await DiscoverAsync(provider, cancellation.Token),
        "execute" => await ExecuteAsync(provider, model!, effort!, executionTimeout, cancellation.Token),
        _ => invalidArguments
    };
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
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

static async Task<int> ExecuteAsync(CodexProvider provider, string model, string effort, TimeSpan timeout,
    CancellationToken cancellationToken)
{
    var catalogue = await provider.ListModelsAsync(cancellationToken: cancellationToken);
    var selectedEffort = catalogue.Where(item => item.Model == model)
        .SelectMany(item => item.SupportedReasoningEfforts)
        .FirstOrDefault(option => option.Effort.Id == effort)?.Effort;
    if (selectedEffort is null)
    {
        Console.Error.WriteLine("The live catalogue does not support the requested model and reasoning effort combination.");
        return failure;
    }

    var before = await provider.ReadQuotaAsync(cancellationToken);
    ReportQuota("Quota before execution", before);
    var rejection = GetQuotaRejection(before);
    if (rejection is not null)
    {
        Console.Error.WriteLine(rejection);
        return failure;
    }

    var workspace = Directory.CreateTempSubdirectory("codex-smoke-");
    try
    {
        var request = new ExecutionRequest(prompt, model, selectedEffort, workspace.FullName,
            ExecutionSandbox.ReadOnly, timeout);
        QuotaSnapshot? after = null;
        var validResponse = false;
        var toolEvidenceAccepted = false;
        try
        {
            var result = await provider.ExecuteAsync(request, cancellationToken);
            validResponse = result.Status == ExecutionStatus.Succeeded && result.FinalResponse?.Trim() == expectedResponse;
            ReportExecution(result, validResponse);
            toolEvidenceAccepted = ReportToolActivity(result.ToolActivity);
        }
        finally
        {
            after = await ReadQuotaAfterAsync(provider, cancellationToken);
            ReportCreditDelta(before.RateLimits.Credits, after?.RateLimits.Credits);
            Console.WriteLine("Monetary cost: unavailable");
        }
        return validResponse && toolEvidenceAccepted && after is not null ? success : failure;
    }
    finally
    {
        // The empty workspace is read-only to the agent. Avoid recursive cleanup of unexpected contents.
        workspace.Delete();
    }
}

static string? GetQuotaRejection(QuotaSnapshot snapshot)
{
    if (snapshot.OrdinaryUsageAllowed is not true)
        return snapshot.OrdinaryUsageAllowed is false
            ? "Execution blocked: ordinary usage is disallowed."
            : "Execution blocked: ordinary usage eligibility is unknown.";

    if (snapshot.RateLimits.Primary is null)
        return "Execution blocked: primary quota is unavailable.";

    foreach (var bucket in QuotaBuckets(snapshot))
    {
        if (bucket.SpendControlReached is true)
            return "Execution blocked: spend control was reached.";
        if (bucket.Primary is { UsedPercent: < 0 } || bucket.Secondary is { UsedPercent: < 0 })
            return "Execution blocked: a reported quota percentage is invalid.";
        if (bucket.Primary is { UsedPercent: >= 95 } || bucket.Secondary is { UsedPercent: >= 95 })
            return "Execution blocked: a reported quota window is at least 95 percent used.";
    }

    return null;
}

static async Task<QuotaSnapshot?> ReadQuotaAfterAsync(IQuotaDiscovery provider, CancellationToken cancellationToken)
{
    try
    {
        var snapshot = await provider.ReadQuotaAsync(cancellationToken);
        ReportQuota("Quota after execution", snapshot);
        return snapshot;
    }
    catch (Exception)
    {
        Console.Error.WriteLine("Quota after execution: unavailable");
        return null;
    }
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

static void ReportExecution(ExecutionResult result, bool validResponse)
{
    Console.WriteLine($"Execution status: {result.Status}");
    Console.WriteLine($"Process exit code: {ShowNumber(result.ExitCode)}");
    Console.WriteLine(FormattableString.Invariant($"Duration: {result.Duration.TotalSeconds:F3} seconds"));
    Console.WriteLine($"Expected response matched: {ShowFlag(validResponse)}");

    var usage = result.Usage;
    Console.WriteLine($"Input tokens: {ShowNumber(usage?.InputTokens)}");
    Console.WriteLine($"Cached input tokens: {ShowNumber(usage?.CachedInputTokens)}");
    if (usage?.CacheWriteInputTokens is { } cacheWrite)
        Console.WriteLine($"Cache-write input tokens: {ShowNumber<long>(cacheWrite)}");
    Console.WriteLine($"Output tokens: {ShowNumber(usage?.OutputTokens)}");
    if (usage?.ReasoningOutputTokens is { } reasoning)
        Console.WriteLine($"Reasoning output tokens: {ShowNumber<long>(reasoning)}");
    Console.WriteLine($"Total tokens: {ShowNumber(usage?.TotalTokens)}");
}

static bool ReportToolActivity(ToolActivity activity)
{
    Console.WriteLine($"Tool event stream coverage: {activity.Coverage}");
    if (activity.Coverage != ToolEventCoverage.Unavailable)
    {
        Console.WriteLine($"Observed tool items: shell={activity.ShellCommands}, MCP={activity.McpCalls}, "
            + $"file changes={activity.FileChanges}, web search={activity.WebSearches}, other={activity.Other}");
    }

    Console.WriteLine("Tool telemetry is retrospective. The JSONL stream cannot certify tool-free execution.");
    if (activity.AnyObserved)
    {
        Console.Error.WriteLine("Smoke test rejected: prohibited tool activity was observed.");
        return false;
    }
    if (activity.Coverage != ToolEventCoverage.CompletedStream)
    {
        Console.Error.WriteLine("Smoke test rejected: tool event stream coverage is incomplete or unavailable.");
        return false;
    }

    return true;
}

static void ReportCreditDelta(CreditBalance? before, CreditBalance? after)
{
    decimal? change = null;
    if (before is { Unlimited: false, Amount: { } start } && after is { Unlimited: false, Amount: { } end })
    {
        try
        {
            change = end - start;
        }
        catch (OverflowException)
        {
            // The provider's two amounts can be representable even when their difference is not.
        }
    }
    Console.WriteLine($"Codex usage credit balance delta (after minus before): {ShowNumber(change)}");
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
