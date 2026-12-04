using System.Diagnostics;
using Orchestrix.Core;
using Orchestrix.Providers.Codex;

internal static class ExecutionTests
{
    internal static async Task DeclaresProviderCapabilities()
    {
        var capabilities = CodexProvider.Descriptor;
        Check.Equal("codex", capabilities.ProviderId);
        Check.Equal(CapabilitySupport.Supported, capabilities.ExecutionModes[ExecutionMode.AgentExecution]);
        Check.Equal(CapabilitySupport.Unsupported, capabilities.ExecutionModes[ExecutionMode.PureInference]);
        Check.Equal(false, capabilities.SupportsExecutionMode(ExecutionMode.PureInference));
        Check.Equal(false, capabilities.SupportsExecutionMode((ExecutionMode)42));
        Check.Equal(CapabilitySupport.Supported, capabilities.ModelDiscovery);
        Check.Equal(CapabilitySupport.Supported, capabilities.QuotaDiscovery);
        Check.Equal(CapabilitySupport.Supported, capabilities.TokenUsageReporting);
        Check.Equal(CapabilitySupport.Unsupported, capabilities.MonetaryCostReporting);
        Check.Equal(CapabilitySupport.Supported, capabilities.ToolActivityReporting);
        Check.Equal(CapabilitySupport.Unsupported, capabilities.PolicyBoundExecution);
        Check.Equal(CapabilitySupport.Unsupported, capabilities.StructuredOutput);
        Check.Equal(CapabilitySupport.Unverified, capabilities.PreventsAdditionalUsageCredits);
        Check.Equal(CapabilitySupport.Supported, capabilities.Sandboxes[ExecutionSandbox.ReadOnly]);
        Check.Equal(CapabilitySupport.Supported, capabilities.Sandboxes[ExecutionSandbox.WorkspaceWrite]);
        Check.Equal(CapabilitySupport.Unsupported, capabilities.ToolIsolation[ToolIsolationGuarantee.BlocksShellExecution]);
        Check.Equal(CapabilitySupport.Unverified, capabilities.ToolIsolation[ToolIsolationGuarantee.BlocksExternalToolAccess]);
        Check.Equal(CapabilitySupport.Unsupported, capabilities.ToolIsolation[ToolIsolationGuarantee.BlocksAllToolExecution]);

        await using var provider = await CodexProvider.ConnectAsync(TestData.Options());
        IProviderCapabilitySource source = provider;
        Check.Equal(capabilities, source.Capabilities);
    }

    internal static async Task PreservesDefaultAgentExecution()
    {
        using var directory = new TestDirectory();
        IAgentExecution adapter = new CodexExecutionAdapter(TestData.Options());
        var timeout = TimeSpan.FromSeconds(5);
        var request = new ExecutionRequest("Fixture prompt", "fixture-success", new ReasoningEffort("high"),
            directory.Path, ExecutionSandbox.ReadOnly, timeout);
        var (_, _, _, _, sandbox, legacyTimeout) = request;
        Check.Equal(ExecutionSandbox.ReadOnly, sandbox);
        Check.Equal(timeout, legacyTimeout);
        Check.Equal(ExecutionMode.AgentExecution, request.Mode);
        Check.Equal(ExecutionStatus.Succeeded, (await adapter.ExecuteAsync(request)).Status);

        IExecutionProvider execution = adapter;
        var explicitRequest = request with { Mode = ExecutionMode.AgentExecution };
        Check.Equal(ExecutionStatus.Succeeded, (await execution.ExecuteAsync(explicitRequest)).Status);
    }

    internal static async Task RejectsUnsupportedModesBeforeStartingExecutionProcesses()
    {
        await using var provider = await CodexProvider.ConnectAsync(TestData.Options());
        IExecutionProvider[] entryPoints = [new CodexExecutionAdapter(TestData.Options()), provider];
        foreach (var entryPoint in entryPoints)
        {
            foreach (var mode in new[] { ExecutionMode.PureInference, (ExecutionMode)42 })
            {
                using var directory = new TestDirectory();
                var request = Request(directory, "fixture-success") with { Mode = mode };
                var result = await entryPoint.ExecuteAsync(request);

                Check.Equal(false, File.Exists(Path.Combine(directory.Path, "login-args.json")));
                Check.Equal(false, File.Exists(Path.Combine(directory.Path, "exec-args.json")));
                Check.Equal(ExecutionStatus.UnsupportedExecutionMode, result.Status);
                Check.Equal(null, result.ExitCode);
                Check.Equal(null, result.Usage);
                Check.Equal(new ToolActivity(ToolEventCoverage.Unavailable), result.ToolActivity);
            }
        }
    }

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
        Check.Equal(new ToolActivity(ToolEventCoverage.Incomplete), result.ToolActivity);
        Check.Equal(prompt, await File.ReadAllTextAsync(Path.Combine(directory.Path, "exec-prompt.txt")));

        var args = await ReadArgsAsync(directory);
        Check.Equal(true, args.Contains("--ignore-user-config"));
        Check.Equal(true, args.Contains("--ephemeral"));
        Check.Equal(true, args.Contains("--json"));
        Check.Equal(false, args.Contains("--ignore-rules"));
        Check.Equal("read-only", args[Array.IndexOf(args, "--sandbox") + 1]);
        Check.Equal(true, args.Contains("--model=fixture-success"));
        Check.Equal(true, args.Contains("model_reasoning_effort=\"high\""));
        Check.Equal(true, args.Contains("model_provider=\"openai\""));
        Check.Equal(true, args.Contains("openai_base_url=\"https://chatgpt.com/backend-api/codex\""));
        Check.Equal(true, args.Contains("service_tier=\"default\""));
        Check.Equal(true, args.Contains("features.fast_mode=false"));
        Check.Equal(true, args.Contains("features.ultrafast_mode=false"));
        var configuration = args.Zip(args.Skip(1))
            .Where(pair => pair.First == "--config").Select(pair => pair.Second).ToArray();
        foreach (var feature in new[] { "hooks", "plugins", "apps", "browser_use", "browser_use_external",
            "browser_use_full_cdp_access", "computer_use", "in_app_browser", "image_generation" })
        {
            Check.Equal(true, configuration.Contains($"features.{feature}=false"));
        }
        Check.Equal(true, configuration.Contains("web_search=\"disabled\""));
        Check.Equal(false, configuration.Contains("features.shell_tool=false"));
        Check.Equal(false, configuration.Contains("features.unified_exec=false"));
        Check.Equal(true, configuration.Contains("chatgpt_base_url=\"https://chatgpt.com/backend-api/\""));
        Check.Equal(true, args.Contains("approval_policy=\"never\""));
        Check.Equal(true, args.Contains("approvals_reviewer=\"user\""));
        Check.Equal(false, args.Contains("--trust"));
        Check.Equal(false, args.Contains("--approve-for-me"));
        Check.Equal(false, args.Contains("--dangerously-bypass-hook-trust"));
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
        Check.Equal(true, args.Contains("sandbox_workspace_write.writable_roots=[]"));
        Check.Equal(false, args.Contains("--dangerously-bypass-approvals-and-sandbox"));
    }

    internal static async Task ClassifiesAndDeduplicatesToolItems()
    {
        using var directory = new TestDirectory();
        var adapter = new CodexExecutionAdapter(TestData.Options());
        var result = await adapter.ExecuteAsync(Request(directory, "fixture-tools"));

        Check.Equal(ExecutionStatus.Succeeded, result.Status);
        Check.Equal(new ToolActivity(ToolEventCoverage.CompletedStream, ShellCommands: 2,
            McpCalls: 1, FileChanges: 1, WebSearches: 1, Other: 2), result.ToolActivity);
        Check.Equal(true, result.ToolActivity.AnyObserved);
        Check.Equal(100L, result.Usage!.TotalTokens);
    }

    internal static async Task ReportsCompletedStreamWithZeroObservedTools()
    {
        using var directory = new TestDirectory();
        var result = await new CodexExecutionAdapter(TestData.Options())
            .ExecuteAsync(Request(directory, "fixture-no-tools"));
        Check.Equal(ExecutionStatus.Succeeded, result.Status);
        Check.Equal(new ToolActivity(ToolEventCoverage.CompletedStream), result.ToolActivity);
        Check.Equal(false, result.ToolActivity.AnyObserved);
    }

    internal static async Task PreservesPartialToolEvidence()
    {
        using var directory = new TestDirectory();
        var result = await new CodexExecutionAdapter(TestData.Options())
            .ExecuteAsync(Request(directory, "fixture-incomplete-tools"));
        Check.Equal(ExecutionStatus.Succeeded, result.Status);
        Check.Equal(new ToolActivity(ToolEventCoverage.Incomplete, ShellCommands: 1, McpCalls: 1),
            result.ToolActivity);
    }

    internal static readonly string[] SentinelVariables =
    [
        "OPENAI_API_KEY", "CODEX_API_KEY", "CODEX_ACCESS_TOKEN", "OPENAI_BASE_URL",
        "AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY", "ANTHROPIC_API_KEY", "GH_TOKEN",
        "GIT_ASKPASS", "PGPASSWORD", "SSH_AUTH_SOCK", "UNRELATED_APP_SECRET",
        "ORCHESTRIX_SECRET_TEST", "NODE_OPTIONS", "HTTPS_PROXY"
    ];

    internal static async Task PreservesCodexHomeAndStripsAuthenticationOverrides()
    {
        using var directory = new TestDirectory();
        var start = new System.Diagnostics.ProcessStartInfo(TestData.Options().ExecutablePath)
        {
            UseShellExecute = false
        };
        CodexChildEnvironment.Apply(start);
        start.Environment["CODEX_HOME"] = Path.Combine(directory.Path, "fixture-codex-home");
        start.Environment[OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME"] = directory.Path;
        foreach (var name in SentinelVariables)
            start.Environment[name] = "synthetic-override";
        start.ArgumentList.Add("--synthetic-child-environment-test");
        using var process = System.Diagnostics.Process.Start(start)!;
        await process.WaitForExitAsync();
        Check.Equal(0, process.ExitCode);
    }

    internal static async Task ExerciseSyntheticChildEnvironment()
    {
        using var directory = new TestDirectory();
        Check.Equal(true, SentinelVariables.All(name => Environment.GetEnvironmentVariable(name) == "synthetic-override"));
        await using var discovery = await TestData.ConnectAsync();
        var result = await new CodexExecutionAdapter(TestData.Options()).ExecuteAsync(Request(directory, "fixture-success"));
        Check.Equal(ExecutionStatus.Succeeded, result.Status);
        foreach (var name in new[] { "login-args.json", "exec-args.json" })
        {
            var invocation = TestData.Json(await File.ReadAllTextAsync(Path.Combine(directory.Path, name)));
            Check.Equal(false, invocation.GetProperty("apiKeyPresent").GetBoolean());
            Check.Equal(false, invocation.GetProperty("codexApiKeyPresent").GetBoolean());
            Check.Equal(false, invocation.GetProperty("accessTokenPresent").GetBoolean());
            Check.Equal(false, invocation.GetProperty("baseUrlPresent").GetBoolean());
            Check.Equal(true, invocation.GetProperty("fixtureCodexHomePreserved").GetBoolean());
        }
    }

    internal static async Task RejectsWorkspaceWhenProjectRulesCouldBeLost()
    {
        using var directory = new TestDirectory();
        var rules = Directory.CreateDirectory(Path.Combine(directory.Path, ".codex", "rules"));
        await File.WriteAllTextAsync(Path.Combine(rules.FullName, "synthetic.rules"), "# synthetic rule file");
        var nested = Directory.CreateDirectory(Path.Combine(directory.Path, "nested"));
        var adapter = new CodexExecutionAdapter(TestData.Options());
        var request = Request(directory, "fixture-success") with { WorkingDirectory = nested.FullName };
        var result = await adapter.ExecuteAsync(request);
        Check.Equal(ExecutionStatus.PolicyUnavailable, result.Status);
        Check.Equal(ToolEventCoverage.Unavailable, result.ToolActivity.Coverage);
        Check.Equal(false, File.Exists(Path.Combine(nested.FullName, "login-args.json")));
        Check.Equal(false, File.Exists(Path.Combine(nested.FullName, "exec-args.json")));

        if (!OperatingSystem.IsWindows())
        {
            using var aliasDirectory = new TestDirectory();
            var alias = Directory.CreateSymbolicLink(Path.Combine(aliasDirectory.Path, "linked"), nested.FullName);
            result = await adapter.ExecuteAsync(request with { WorkingDirectory = alias.FullName });
            Check.Equal(ExecutionStatus.PolicyUnavailable, result.Status);
            Check.Equal(false, File.Exists(Path.Combine(nested.FullName, "login-args.json")));
        }

        var previous = Environment.GetEnvironmentVariable("CODEX_HOME");
        try
        {
            // With this directory as CODEX_HOME, the same files are user rules.
            Environment.SetEnvironmentVariable("CODEX_HOME", rules.Parent!.FullName);
            result = await adapter.ExecuteAsync(request);
            Check.Equal(ExecutionStatus.Succeeded, result.Status);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CODEX_HOME", previous);
        }
    }

    internal static async Task HandlesOptionalUsageCounters()
    {
        using var directory = new TestDirectory();
        var result = await new CodexExecutionAdapter(TestData.Options()).ExecuteAsync(Request(directory, "fixture-old"));
        Check.Equal(ExecutionStatus.Succeeded, result.Status);
        Check.Equal(null, result.Usage!.CacheWriteInputTokens);
        Check.Equal(null, result.Usage.ReasoningOutputTokens);
        Check.Equal(100L, result.Usage.TotalTokens);
        Check.Equal(new ToolActivity(ToolEventCoverage.Incomplete), result.ToolActivity);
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
        Check.Equal(new ToolActivity(ToolEventCoverage.Incomplete), failed.ToolActivity);

        var nonzero = await adapter.ExecuteAsync(Request(directory, "fixture-processing-error"));
        Check.Equal(ExecutionStatus.ProcessFailed, nonzero.Status);
        Check.Equal(17, nonzero.ExitCode);
        Check.Equal(new ToolActivity(ToolEventCoverage.Unavailable), nonzero.ToolActivity);

        var invalid = await adapter.ExecuteAsync(Request(directory, "fixture-malformed"));
        Check.Equal(ExecutionStatus.InvalidOutput, invalid.Status);
        Check.Equal(0, invalid.ExitCode);
        Check.Equal(new ToolActivity(ToolEventCoverage.Unavailable), invalid.ToolActivity);
    }

    internal static async Task RefusesExecutionWhenSubscriptionLoginIsUnavailable()
    {
        using var directory = new TestDirectory();
        await File.WriteAllTextAsync(Path.Combine(directory.Path, "login-unavailable"), "");
        var result = await new CodexExecutionAdapter(TestData.Options()).ExecuteAsync(Request(directory, "fixture-success"));
        Check.Equal(ExecutionStatus.AuthenticationUnavailable, result.Status);
        Check.Equal(false, File.Exists(Path.Combine(directory.Path, "exec-args.json")));
        Check.Equal(null, result.ExitCode);
        Check.Equal(new ToolActivity(ToolEventCoverage.Unavailable), result.ToolActivity);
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
        Check.Equal(new ToolActivity(ToolEventCoverage.Incomplete, ShellCommands: 1), result.ToolActivity);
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

    internal static async Task<int> WaitForMarkerAsync(string marker)
    {
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            if (File.Exists(marker) && int.TryParse(await File.ReadAllTextAsync(marker, watchdog.Token), out var pid))
                return pid;
            await Task.Delay(20, watchdog.Token);
        }
    }

    internal static void CheckExited(int pid)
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
