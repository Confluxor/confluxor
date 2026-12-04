using System.Text.Json;
using Orchestrix.Core;
using Orchestrix.Providers.Codex;
using static Orchestrix.Core.CoordinatedExecutionOutcome;
using static Orchestrix.Core.CoordinationReason;

internal static class CodexCoordinationTests
{
    private static readonly string[] DiscoveryCalls = ["app-server", "health", "catalogue"];
    private static readonly string[] CompletedCalls = [.. DiscoveryCalls, "quota", "login", "exec", "quota"];

    internal static readonly (string Name, Func<Task> Run)[] Cases =
    [
        (nameof(ProductionSmokeDeniesBeforeStartingCodex), ProductionSmokeDeniesBeforeStartingCodex),
        (nameof(MissingSmokeAuthorisationDeniesBeforeAcquisition), MissingSmokeAuthorisationDeniesBeforeAcquisition),
        (nameof(SmokeHealthAndDiscoverPreserveOfflineBehaviour), SmokeHealthAndDiscoverPreserveOfflineBehaviour),
        (nameof(CodexCoordinatorRejectsPureInference), CodexCoordinatorRejectsPureInference),
        (nameof(CodexCoordinatorRejectsExplicitFastTier), CodexCoordinatorRejectsExplicitFastTier),
        (nameof(CodexCoordinatorRejectsWorkspaceAndStructuredControls), CodexCoordinatorRejectsWorkspaceAndStructuredControls),
        (nameof(CodexCoordinatorRequiresSubscriptionGrant), CodexCoordinatorRequiresSubscriptionGrant),
        (nameof(CodexCoordinatorDeniesHardCreditProtection), CodexCoordinatorDeniesHardCreditProtection),
        (nameof(CodexCoordinatorRejectsOrdinaryQuotaDenial), CodexCoordinatorRejectsOrdinaryQuotaDenial),
        ("CodexCoordinatorRejectsStaleQuota", () => QuotaEvidenceDenial(q => q with
            { ObservedAt = q.ObservedAt - TimeSpan.FromMinutes(2) }, CoordinationReason.BudgetPolicy)),
        ("CodexCoordinatorRejectsMissingQuotaProvenance", () => QuotaEvidenceDenial(q => q with
            { ObservedAt = null, Observation = null }, QuotaDiscoveryUnavailable)),
        (nameof(CodexCoordinatorRejectsUnknownModelAndEffort), CodexCoordinatorRejectsUnknownModelAndEffort),
        (nameof(CoordinatedSmokeAcceptsFixtureAndReportsSafely), CoordinatedSmokeAcceptsFixtureAndReportsSafely),
        ("CoordinatedSmokeRejectsIncorrectSentinel", () => RejectResult("fixture-smoke-wrong", ExpectedResponseMismatch)),
        ("CoordinatedSmokeRejectsObservedTools", () => RejectResult("fixture-smoke-tools", ReportedToolPolicyViolation)),
        ("CoordinatedSmokeRejectsIncompleteTelemetry", () => RejectResult("fixture-smoke-incomplete", RequiredToolTelemetryUnavailable)),
        ("CoordinatedSmokeRejectsMissingTokenAccounting", () => RejectResult("fixture-smoke", RequiredTokenUsageUnavailable,
            adjust: result => result with { Usage = null })),
        ("CoordinatedSmokeRejectsFailedPostQuota", () => RejectResult("fixture-smoke", PostExecutionQuotaUnavailable,
            scenario: "post-failed")),
        (nameof(CoordinatedSmokeRejectsCachedPostQuota), CoordinatedSmokeRejectsCachedPostQuota),
        (nameof(CoordinatedCodexPreservesSubscriptionLoginCheck), CoordinatedCodexPreservesSubscriptionLoginCheck),
        (nameof(CoordinatedCodexPreservesProjectRulePreflight), CoordinatedCodexPreservesProjectRulePreflight),
        (nameof(CoordinatedCodexCancellationReachesSubprocess), CoordinatedCodexCancellationReachesSubprocess),
        (nameof(CoordinationDeadlineBoundsCodexCatalogue), CoordinationDeadlineBoundsCodexCatalogue),
        (nameof(CoordinatedCodexTimeoutAllowsOneAttempt), CoordinatedCodexTimeoutAllowsOneAttempt)
    ];

    private static string[] Args(bool authorised = true) =>
        authorised ? [.. Args(false), "--allow-subscription-inference"] :
        ["execute", "--model", "fixture-smoke", "--effort", "high"];

    private static async Task ProductionSmokeDeniesBeforeStartingCodex()
    {
        using var calls = new InvocationLog();
        var report = await Capture(async () => Check.Equal(1, await SmokeCli.RunAsync(Args(), default, TestData.Options())));
        Check.Equal(true, report.Contains("Coordinated outcome: CapabilityIncompatible"));
        Check.Equal(true, report.Contains("Policy reason: CapabilityUnknown"));
        Check.Equal(true, report.Contains("Policy isolation requirement: BlocksFilesystemRead"));
        Check.Equal(true, report.Contains("Execution dispatch attempts: 0"));
        Check.Equal(true, report.Contains("Smoke test exit code: 1"));
        calls.Expect();
    }

    private static async Task MissingSmokeAuthorisationDeniesBeforeAcquisition()
    {
        using var calls = new InvocationLog();
        var report = await Capture(async () => Check.Equal(2, await SmokeCli.RunAsync(Args(false), default, TestData.Options())));
        Check.Equal(true, report.Contains("Execution requires --allow-subscription-inference."));
        calls.Expect();
    }

    private static async Task SmokeHealthAndDiscoverPreserveOfflineBehaviour()
    {
        using var calls = new InvocationLog();
        var report = await Capture(async () =>
        {
            Check.Equal(0, await SmokeCli.RunAsync(["health"], default, TestData.Options()));
            Check.Equal(0, await SmokeCli.RunAsync(["discover"], default, TestData.Options()));
        });
        Check.Equal(true, report.Contains("Health status: Healthy"));
        Check.Equal(true, report.Contains("Model: fixture-smoke"));
        Check.Equal(true, report.Contains("Reasoning efforts: high"));
        Check.Equal(true, report.Contains("Subscription quota"));
        Check.Equal(false, report.Contains("fixture-private-credit"));
        calls.Expect("app-server", "health", "app-server", "catalogue", "quota");
    }

    private static Task CodexCoordinatorRejectsPureInference() => AssertStaticDenial(r => r with
    {
        Execution = r.Execution with { Mode = ExecutionMode.PureInference },
        Requirements = r.Requirements with { Mode = ExecutionMode.PureInference }
    }, ExecutionModeUnsupported);

    private static Task CodexCoordinatorRejectsExplicitFastTier() => AssertStaticDenial(r => r with
    {
        Tier = new("fast", "Fast", "Fixture") { Kind = ServiceTierKind.Fast }
    }, PolicyBindingUnsupported);

    private static async Task CodexCoordinatorRejectsWorkspaceAndStructuredControls()
    {
        await AssertStaticDenial(r => r with
        {
            Requirements = r.Requirements with
            {
                Enforcement = r.Requirements.Enforcement with { RequireStructuredOutput = true }
            }
        }, PolicyBindingUnsupported);
        await AssertStaticDenial(r => r with
        {
            Requirements = r.Requirements with
            {
                RequiredAccess = new() { WorkspaceRoot = r.Execution.WorkingDirectory }
            }
        }, PolicyBindingUnsupported);
    }

    private static async Task AssertStaticDenial(Func<CoordinatedExecutionRequest, CoordinatedExecutionRequest> change,
        CoordinationReason reason)
    {
        using var calls = new InvocationLog();
        using var workspace = new TestDirectory();
        await using var registry = new ProviderRegistry();
        CodexProvider.Register(registry, true, TestData.Options());
        var result = await new ExecutionCoordinator(registry, TimeProvider.System)
            .ExecuteAsync(change(SmokeCli.CreateRequest("fixture-smoke", "high", workspace.Path)));
        Check.Equal(CapabilityIncompatible, result.Outcome);
        Check.Equal(reason, result.Reason);
        calls.Expect();
    }

    private static async Task CodexCoordinatorRequiresSubscriptionGrant()
    {
        using var fixture = new Fixture();
        var result = await fixture.Run(r => r with { SpendingAuthorisation = new() });
        Check.Equal(BudgetDenied, result.Outcome);
        Check.Equal(BudgetReasonCode.SubscriptionNotAuthorised, result.InitialBudget?.Reason);
        fixture.Calls.Expect();
    }

    private static async Task CodexCoordinatorDeniesHardCreditProtection()
    {
        using var fixture = new Fixture();
        var result = await fixture.Run(r => r with
        {
            SpendingAuthorisation = r.SpendingAuthorisation with { RequireNoUsageCreditConsumption = true }
        });
        Check.Equal(BudgetDenied, result.Outcome);
        Check.Equal(BudgetReasonCode.UsageCreditPreventionUnconfirmed, result.InitialBudget?.Reason);
        fixture.Calls.Expect();
    }

    private static async Task CodexCoordinatorRejectsOrdinaryQuotaDenial()
    {
        using var fixture = new Fixture("quota-denied");
        var result = await fixture.Run();
        Check.Equal(BudgetDenied, result.Outcome);
        Check.Equal(BudgetReasonCode.OrdinaryUsageDisallowed, result.FinalBudget?.Reason);
        Check.Equal(0, result.Consumption.Attempts);
        fixture.Calls.Expect([.. DiscoveryCalls, "quota"]);
    }

    private static async Task QuotaEvidenceDenial(Func<QuotaSnapshot, QuotaSnapshot> change, CoordinationReason reason)
    {
        using var fixture = new Fixture(adjustQuota: change);
        var result = await fixture.Run();
        Check.Equal(RuntimeEvidenceUnavailable, result.Outcome);
        Check.Equal(reason, result.Reason);
        if (reason == CoordinationReason.BudgetPolicy)
            Check.Equal(BudgetReasonCode.QuotaStale, result.FinalBudget?.Reason);
        Check.Equal(0, result.Consumption.Attempts);
        fixture.Calls.Expect([.. DiscoveryCalls, "quota"]);
    }

    private static async Task CodexCoordinatorRejectsUnknownModelAndEffort()
    {
        foreach (var (model, effort) in new[] { ("fixture-unknown", "high"), ("fixture-smoke", "unknown-effort") })
        {
            using var fixture = new Fixture();
            var result = await fixture.Run(model: model, effort: effort);
            Check.Equal(CapabilityIncompatible, result.Outcome);
            Check.Equal(ModelOrReasoningEffortUnsupported, result.Reason);
            fixture.Calls.Expect(DiscoveryCalls);
        }
    }

    private static async Task CoordinatedSmokeAcceptsFixtureAndReportsSafely()
    {
        using var fixture = new Fixture();
        var result = await fixture.Run();
        Check.Equal(Succeeded, result.Outcome);
        Check.Equal(Completed, result.Reason);
        Check.Equal(ExecutionStatus.Succeeded, result.ProviderStatus);
        Check.Equal(true, result.ExpectedResponseMatched);
        Check.Equal(1, result.Consumption.Attempts);
        Check.Equal(23L, result.Consumption.Tokens?.TotalTokens);
        Check.Equal(ToolEventCoverage.CompletedStream, result.ToolActivity?.Coverage);
        Check.Equal(false, result.ToolActivity?.AnyObserved);
        Check.Equal(SubscriptionCreditProtection.BestEffortQuota, result.FinalBudget?.CreditProtection);
        Check.Equal(-1m, result.UsageCreditBalanceDelta);
        Check.Equal(QuotaObservationSource.ExplicitRead, result.QuotaBefore?.Observation?.Source);
        Check.Equal(false, result.QuotaAfter?.Observation?.FromCache);
        Check.Equal<MonetaryAmount?>(null, result.Consumption.MeteredSpend);
        Check.Equal(true, result.Consumption.Duration <= result.CoordinationDuration);
        fixture.Calls.Expect(CompletedCalls);
        var invocation = TestData.Json(File.ReadAllText(Path.Combine(fixture.Workspace, "exec-args.json")));
        var args = invocation.GetProperty("args").EnumerateArray().Select(value => value.GetString()).ToArray();
        foreach (var expected in new[] { "--model=fixture-smoke", "model_reasoning_effort=\"high\"", "read-only",
            "--ignore-user-config", "--ephemeral", "service_tier=\"default\"", "features.fast_mode=false",
            "features.ultrafast_mode=false", "approval_policy=\"never\"", "web_search=\"disabled\"" })
            Check.Equal(true, args.Contains(expected));
        Check.Equal("Do not use tools or execute commands.\nReply with exactly ORCHESTRATOR_READY.",
            File.ReadAllText(Path.Combine(fixture.Workspace, "exec-prompt.txt")));

        var output = await Capture(() => { SmokeCli.ReportCoordination(result); return Task.CompletedTask; });
        Check.Equal(true, output.Contains("PostExecutionQuotaDiscovery: Passed"));
        Check.Equal(true, output.Contains("Total tokens: 23"));
        Check.Equal(true, output.Contains("Monetary cost: unavailable"));
        Check.Equal(false, output.Contains("ORCHESTRATOR_READY"));
        Check.Equal(false, output.Contains("fixture-private"));
        Check.Equal(false, output.Contains(fixture.Workspace));
        var jsonWithNoApplicationOutput = JsonSerializer.Serialize(result with { FinalResponse = null });
        Check.Equal(false, jsonWithNoApplicationOutput.Contains("fixture-private"));
    }

    private static async Task RejectResult(string model, CoordinationReason reason, string scenario = "",
        Func<ExecutionResult, ExecutionResult>? adjust = null)
    {
        using var fixture = new Fixture(scenario, adjustResult: adjust);
        var result = await fixture.Run(model: model);
        Check.Equal(ResultValidationFailed, result.Outcome);
        Check.Equal(reason, result.Reason);
        Check.Equal(ExecutionStatus.Succeeded, result.ProviderStatus);
        Check.Equal(1, result.Consumption.Attempts);
        Check.Equal(null, result.FinalResponse);
        fixture.Calls.Expect(CompletedCalls);
        var output = await Capture(() => { SmokeCli.ReportCoordination(result); return Task.CompletedTask; });
        Check.Equal(false, output.Contains("fixture-private"));
        if (reason == RequiredTokenUsageUnavailable)
            Check.Equal(true, output.Contains("Total tokens: unavailable"));
    }

    private static async Task CoordinatedSmokeRejectsCachedPostQuota()
    {
        var reads = 0;
        using var fixture = new Fixture(adjustQuota: quota => ++reads == 1 ? quota :
            quota with { Observation = quota.Observation! with { FromCache = true } });
        var result = await fixture.Run();
        Check.Equal(ResultValidationFailed, result.Outcome);
        Check.Equal(PostExecutionQuotaUnavailable, result.Reason);
        Check.Equal(ExecutionStageOutcome.Rejected, result.Lifecycle[^2].Outcome);
        fixture.Calls.Expect(CompletedCalls);
    }

    private static async Task CoordinatedCodexPreservesSubscriptionLoginCheck()
    {
        using var fixture = new Fixture();
        File.WriteAllText(Path.Combine(fixture.Workspace, "login-unavailable"), "");
        var result = await fixture.Run();
        Check.Equal(ExecutionFailed, result.Outcome);
        Check.Equal(ExecutionStatus.AuthenticationUnavailable, result.ProviderStatus);
        fixture.Calls.Expect([.. DiscoveryCalls, "quota", "login", "quota"]);
    }

    private static async Task CoordinatedCodexPreservesProjectRulePreflight()
    {
        using var fixture = new Fixture();
        var rules = Directory.CreateDirectory(Path.Combine(fixture.Workspace, ".codex", "rules"));
        File.WriteAllText(Path.Combine(rules.FullName, "fixture.rules"), "# synthetic");
        var result = await fixture.Run();
        Check.Equal(ExecutionFailed, result.Outcome);
        Check.Equal(ExecutionStatus.PolicyUnavailable, result.ProviderStatus);
        fixture.Calls.Expect([.. DiscoveryCalls, "quota", "quota"]);
    }

    private static async Task CoordinatedCodexCancellationReachesSubprocess()
    {
        using var fixture = new Fixture();
        using var caller = new CancellationTokenSource();
        var pending = fixture.Run(model: "fixture-hang", cancellationToken: caller.Token);
        var marker = Path.Combine(fixture.Workspace, "exec-started");
        var pid = await ExecutionTests.WaitForMarkerAsync(marker);
        caller.Cancel();
        var result = await pending;
        Check.Equal(Cancelled, result.Outcome);
        Check.Equal(CallerCancelled, result.Reason);
        ExecutionTests.CheckExited(pid);
        Check.Equal(1, result.Consumption.Attempts);
        fixture.Calls.Expect([.. DiscoveryCalls, "quota", "login", "exec"]);
    }

    private static async Task CoordinationDeadlineBoundsCodexCatalogue()
    {
        using var fixture = new Fixture("catalogue-hang");
        var result = await fixture.Run(r => r with { CoordinationTimeout = TimeSpan.FromSeconds(2) });
        Check.Equal(TimedOut, result.Outcome);
        Check.Equal(CoordinationDeadlineExceeded, result.Reason);
        Check.Equal(ExecutionStage.RuntimeModelValidation, result.Lifecycle[^2].Stage);
        Check.Equal(0, result.Consumption.Attempts);
        fixture.Calls.Expect(DiscoveryCalls);
    }

    private static async Task CoordinatedCodexTimeoutAllowsOneAttempt()
    {
        using var fixture = new Fixture();
        var result = await fixture.Run(r => r with
        {
            Execution = r.Execution with { Timeout = TimeSpan.FromSeconds(2) }
        }, model: "fixture-hang");
        Check.Equal(TimedOut, result.Outcome);
        var marker = Path.Combine(fixture.Workspace, "exec-started");
        ExecutionTests.CheckExited(int.Parse(await File.ReadAllTextAsync(marker)));
        Check.Equal(1, result.Consumption.Attempts);
        fixture.Calls.Expect([.. DiscoveryCalls, "quota", "login", "exec"]);
    }

    private sealed class Fixture(string scenario = "", Func<QuotaSnapshot, QuotaSnapshot>? adjustQuota = null,
        Func<ExecutionResult, ExecutionResult>? adjustResult = null) : IDisposable
    {
        // This descriptor applies to synthetic child processes only. The production
        // descriptor is exercised separately and cannot clear static policy.
        private static readonly ProviderCapabilities Capabilities = CodexProvider.Descriptor with
        {
            ToolIsolation = CodexProvider.Descriptor.ToolIsolation
                .SetItem(ToolIsolationGuarantee.BlocksAllToolExecution, CapabilitySupport.Supported)
                .SetItem(ToolIsolationGuarantee.BlocksExternalDataDisclosure, CapabilitySupport.Supported)
                .SetItem(ToolIsolationGuarantee.BlocksExternalSideEffects, CapabilitySupport.Supported)
        };

        private readonly TestDirectory workspace = new();
        internal InvocationLog Calls { get; } = new(scenario);
        internal string Workspace => workspace.Path;

        internal async Task<CoordinatedExecutionResult> Run(
            Func<CoordinatedExecutionRequest, CoordinatedExecutionRequest>? configure = null,
            string model = "fixture-smoke", string effort = "high", CancellationToken cancellationToken = default)
        {
            await using var registry = new ProviderRegistry();
            registry.Register(Capabilities, true, async token => new FixtureProvider(
                await CodexProvider.ConnectAsync(TestData.Options(), cancellationToken: token), adjustQuota, adjustResult));
            var fallbackAcquisitions = 0;
            registry.Register(Capabilities with { ProviderId = "unexpected-fallback" }, true, _ =>
            {
                Interlocked.Increment(ref fallbackAcquisitions);
                throw new InvalidOperationException("Unexpected fallback acquisition.");
            });
            var request = SmokeCli.CreateRequest(model, effort, Workspace);
            var result = await new ExecutionCoordinator(registry, TimeProvider.System)
                .ExecuteAsync(configure?.Invoke(request) ?? request, cancellationToken);
            Check.Equal(0, fallbackAcquisitions);
            return result;
        }

        public void Dispose()
        {
            Calls.Dispose();
            workspace.Dispose();
        }

        private sealed class FixtureProvider(CodexProvider provider, Func<QuotaSnapshot, QuotaSnapshot>? quota,
            Func<ExecutionResult, ExecutionResult>? result) : IProviderCapabilitySource, IProviderHealthCheck,
            IModelCatalogue, IQuotaDiscovery, IAgentExecution, IAsyncDisposable
        {
            ProviderCapabilities IProviderCapabilitySource.Capabilities => Capabilities;
            public Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken) =>
                provider.CheckHealthAsync(cancellationToken);
            public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(bool includeHidden, CancellationToken cancellationToken) =>
                provider.ListModelsAsync(includeHidden, cancellationToken);
            public async Task<QuotaSnapshot> ReadQuotaAsync(CancellationToken cancellationToken)
            {
                var snapshot = await provider.ReadQuotaAsync(cancellationToken);
                return quota?.Invoke(snapshot) ?? snapshot;
            }

            public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken)
            {
                var execution = await provider.ExecuteAsync(request, cancellationToken);
                return result?.Invoke(execution) ?? execution;
            }

            public ValueTask DisposeAsync() => provider.DisposeAsync();
        }
    }

    private sealed class InvocationLog : IDisposable
    {
        private const string Variable = "CODEX_HOME";
        private readonly string? prior = Environment.GetEnvironmentVariable(Variable);
        private readonly TestDirectory directory = new();
        private readonly string path;

        internal InvocationLog(string scenario = "")
        {
            var home = Directory.CreateDirectory(Path.Combine(directory.Path, "fixture-invocations")).FullName;
            path = Path.Combine(home, "invocations");
            File.WriteAllText(path + ".scenario", scenario);
            Environment.SetEnvironmentVariable(Variable, home);
        }

        internal void Expect(params string[] calls) =>
            Check.Sequence(calls, File.Exists(path) ? File.ReadAllLines(path) : []);

        public void Dispose()
        {
            Environment.SetEnvironmentVariable(Variable, prior);
            directory.Dispose();
        }
    }

    private static async Task<string> Capture(Func<Task> work)
    {
        var stdout = Console.Out;
        var stderr = Console.Error;
        using var output = new StringWriter();
        Console.SetOut(output);
        Console.SetError(output);
        try
        {
            await work();
            return output.ToString();
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }
}
