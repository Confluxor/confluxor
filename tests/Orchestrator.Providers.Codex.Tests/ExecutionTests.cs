using System.Diagnostics;
using Orchestrator.Core;
using Orchestrator.Providers.Codex;

internal static class ExecutionTests
{
    internal static async Task ParsesJsonlAndCountsTokensOnce()
    {
        using var directory = new TestDirectory();
        var adapter = new CodexExecutionAdapter(TestData.Options());
        const string prompt = "--not-an-option\nquoted \"text\" and café";
        var request = Request(directory, "fixture-success") with { Prompt = prompt };
        var result = await adapter.ExecuteAsync(request);

        Check.Equal(ExecutionStatus.Succeeded, result.Status);
        Check.Equal("fixture-thread", result.SessionId);
        Check.Equal("Final fixture response.", result.FinalResponse);
        Check.Equal(0, result.ExitCode);
        Check.Equal(true, result.Duration > TimeSpan.Zero);
        var usage = result.Usage!;
        Check.Equal(250L, usage.InputTokens);
        Check.Equal(100L, usage.CachedInputTokens);
        Check.Equal(50L, usage.CacheWriteInputTokens);
        Check.Equal(90L, usage.OutputTokens);
        Check.Equal(30L, usage.ReasoningOutputTokens);
        Check.Equal(340L, usage.TotalTokens);
        Check.Equal(prompt, await File.ReadAllTextAsync(Path.Combine(directory.Path, "exec-prompt.txt")));

        var args = await ReadArgsAsync(directory);
        Check.Equal("read-only", args[Array.IndexOf(args, "--sandbox") + 1]);
        Check.Equal(true, args.Contains("--model=fixture-success"));
        Check.Equal(true, args.Contains("model_reasoning_effort=\"high\""));
        Check.Equal(true, args.Contains("model_provider=\"openai\""));
        Check.Equal(true, args.Contains("openai_base_url=\"https://chatgpt.com/backend-api/codex\""));
        Check.Equal(true, args.Contains("service_tier=\"default\""));
        Check.Equal(true, args.Contains("features.fast_mode=false"));
        Check.Equal(true, args.Contains("features.ultrafast_mode=false"));
        Check.Equal(true, args.Contains("features.hooks=false"));
        Check.Equal(true, args.Contains("features.plugins=false"));
        Check.Equal(true, args.Contains("features.apps=false"));
        Check.Equal(true, args.Contains("approval_policy=\"never\""));
        Check.Equal(true, args.Contains("approvals_reviewer=\"user\""));
        Check.Equal(false, args.Contains("--trust"));
        Check.Sequence(new[] { "--", "-" }, args[^2..]);
        Check.Equal(false, args.Contains(prompt));
    }

    internal static async Task SupportsWorkspaceWriteWhenRequested()
    {
        using var directory = new TestDirectory();
        var adapter = new CodexExecutionAdapter(TestData.Options());
        var request = Request(directory, "fixture-success") with { Sandbox = ExecutionSandbox.WorkspaceWrite };
        var result = await adapter.ExecuteAsync(request);
        Check.Equal(ExecutionStatus.Succeeded, result.Status);
        var args = await ReadArgsAsync(directory);
        Check.Equal("workspace-write", args[Array.IndexOf(args, "--sandbox") + 1]);
        Check.Equal(true, args.Contains("sandbox_workspace_write.network_access=false"));
        Check.Equal(false, args.Contains("--dangerously-bypass-approvals-and-sandbox"));
    }

    internal static async Task HandlesOptionalUsageCounters()
    {
        using var directory = new TestDirectory();
        var result = await new CodexExecutionAdapter(TestData.Options()).ExecuteAsync(Request(directory, "fixture-old"));
        Check.Equal(ExecutionStatus.Succeeded, result.Status);
        Check.Equal(null, result.Usage!.CacheWriteInputTokens);
        Check.Equal(null, result.Usage.ReasoningOutputTokens);
        Check.Equal(100L, result.Usage.TotalTokens);
    }

    internal static async Task ClassifiesFailedAndIncompleteExecutions()
    {
        using var directory = new TestDirectory();
        var adapter = new CodexExecutionAdapter(TestData.Options());
        var failed = await adapter.ExecuteAsync(Request(directory, "fixture-agent-failed"));
        Check.Equal(ExecutionStatus.AgentFailed, failed.Status);
        Check.Equal(1, failed.ExitCode);
        Check.Equal("fixture-failed-thread", failed.SessionId);
        Check.Equal(null, failed.FinalResponse);

        var nonzero = await adapter.ExecuteAsync(Request(directory, "fixture-processing-error"));
        Check.Equal(ExecutionStatus.ProcessFailed, nonzero.Status);
        Check.Equal(17, nonzero.ExitCode);

        var invalid = await adapter.ExecuteAsync(Request(directory, "fixture-malformed"));
        Check.Equal(ExecutionStatus.InvalidOutput, invalid.Status);
        Check.Equal(0, invalid.ExitCode);
    }

    internal static async Task RefusesExecutionWhenSubscriptionLoginIsUnavailable()
    {
        using var directory = new TestDirectory();
        await File.WriteAllTextAsync(Path.Combine(directory.Path, "login-unavailable"), "");
        var result = await new CodexExecutionAdapter(TestData.Options()).ExecuteAsync(Request(directory, "fixture-success"));
        Check.Equal(ExecutionStatus.AuthenticationUnavailable, result.Status);
        Check.Equal(false, File.Exists(Path.Combine(directory.Path, "exec-args.json")));
        Check.Equal(null, result.ExitCode);
    }

    internal static async Task RejectsSuccessWhenPromptDeliveryFails()
    {
        using var directory = new TestDirectory();
        var adapter = new CodexExecutionAdapter(TestData.Options());
        var request = Request(directory, "fixture-success-without-reading") with { Prompt = new string('x', 1024 * 1024) };
        var result = await adapter.ExecuteAsync(request);
        Check.Equal(ExecutionStatus.ProcessFailed, result.Status);
        Check.Equal(0, result.ExitCode);
        Check.Equal(null, result.FinalResponse);
    }

    internal static async Task CancelsRunningExecution()
    {
        using var directory = new TestDirectory();
        using var cancellation = new CancellationTokenSource();
        var adapter = new CodexExecutionAdapter(TestData.Options());
        var request = Request(directory, "fixture-hang") with { Prompt = new string('x', 1024 * 1024) };
        var pending = adapter.ExecuteAsync(request, cancellation.Token);
        var pid = await WaitForMarkerAsync(Path.Combine(directory.Path, "exec-started"));
        await cancellation.CancelAsync();
        var result = await pending;
        Check.Equal(ExecutionStatus.Cancelled, result.Status);
        Check.Equal(true, result.ExitCode is not null);
        CheckExited(pid);
    }

    internal static async Task TimesOutExecution()
    {
        using var directory = new TestDirectory();
        var adapter = new CodexExecutionAdapter(TestData.Options());
        var request = Request(directory, "fixture-hang") with { Timeout = TimeSpan.FromMilliseconds(1000) };
        var result = await adapter.ExecuteAsync(request);
        Check.Equal(ExecutionStatus.TimedOut, result.Status);
        Check.Equal(true, result.ExitCode is not null);
        var pid = int.Parse(await File.ReadAllTextAsync(Path.Combine(directory.Path, "exec-started")));
        CheckExited(pid);
    }

    private static ExecutionRequest Request(TestDirectory directory, string model) =>
        new("Fixture prompt", model, new ReasoningEffort("high"), directory.Path);

    private static async Task<string[]> ReadArgsAsync(TestDirectory directory)
    {
        var json = TestData.Json(await File.ReadAllTextAsync(Path.Combine(directory.Path, "exec-args.json")));
        Check.Equal(Path.GetFileName(directory.Path), Path.GetFileName(json.GetProperty("cwd").GetString()));
        Check.Equal(false, json.GetProperty("apiKeyPresent").GetBoolean());
        Check.Equal(false, json.GetProperty("codexApiKeyPresent").GetBoolean());
        return json.GetProperty("args").EnumerateArray().Select(argument => argument.GetString()!).ToArray();
    }

    private static async Task<int> WaitForMarkerAsync(string marker)
    {
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            if (File.Exists(marker) && int.TryParse(await File.ReadAllTextAsync(marker, watchdog.Token), out var pid))
                return pid;
            await Task.Delay(20, watchdog.Token);
        }
    }

    private static void CheckExited(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            Check.Equal(true, process.HasExited);
        }
        catch (ArgumentException)
        {
            // The exited process has already been reaped.
        }
    }
}
