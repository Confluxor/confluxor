using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using Orchestrator.Core;
using static Orchestrator.Core.CapabilitySupport;
using static Orchestrator.Core.CoordinatedExecutionOutcome;
using static Orchestrator.Core.CoordinationReason;

internal static partial class CoordinatorTests
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private const string PrivateText = "private-synthetic-marker";

    internal static readonly (string Name, Func<Task> Run)[] Cases =
    [
        (nameof(CoordinatesSuccessfulExecution), CoordinatesSuccessfulExecution),
        ("UnknownProviderStopsBeforeAcquisition", () => RejectStatic(r => r with { ProviderId = "unknown" }, ProviderUnavailable, ProviderUnknown)),
        (nameof(DisabledProviderStopsBeforeAcquisition), DisabledProviderStopsBeforeAcquisition),
        ("InvalidModeBindingStopsBeforeAcquisition", () => RejectStatic(r => r with
            { Requirements = new(ExecutionMode.AgentExecution) }, CoordinatedExecutionOutcome.InvalidRequest, CoordinationReason.InvalidRequest)),
        (nameof(UnsupportedModeStopsBeforeAcquisition), UnsupportedModeStopsBeforeAcquisition),
        (nameof(PureInferenceNeverInvokesLegacyAgent), PureInferenceNeverInvokesLegacyAgent),
        ("PolicyDenialStopsBeforeAcquisition", () => RejectStatic(r => r with
            { ExecutionAuthorisation = new() }, ExecutionPolicyDenied, CoordinationReason.ExecutionPolicy)),
        ("MissingApprovalStopsBeforeAcquisition", () => RejectStatic(RequireApproval, ApprovalRequired, CoordinationReason.ExecutionPolicy)),
        ("HardBudgetDenialPrecedesApproval", () => RejectStatic(r => RequireApproval(r) with
            { SpendingAuthorisation = new() }, BudgetDenied, CoordinationReason.BudgetPolicy, BudgetReasonCode.SubscriptionNotAuthorised)),
        (nameof(MonetaryAuthorisationDenialIsStatic), MonetaryAuthorisationDenialIsStatic),
        (nameof(EligibleMonetaryCannotDispatch), EligibleMonetaryCannotDispatch),
        ("MissingSubscriptionGrantStopsBeforeAcquisition", () => RejectStatic(r => r with
            { SpendingAuthorisation = new() }, BudgetDenied, CoordinationReason.BudgetPolicy, BudgetReasonCode.SubscriptionNotAuthorised)),
        ("HardCreditPreventionRequiresCapability", () => RejectStatic(r => r with
            { SpendingAuthorisation = r.SpendingAuthorisation with { RequireNoUsageCreditConsumption = true } },
            BudgetDenied, CoordinationReason.BudgetPolicy, BudgetReasonCode.UsageCreditPreventionUnconfirmed)),
        (nameof(ConfirmedCreditPreventionIsReported), ConfirmedCreditPreventionIsReported),
        (nameof(QuotaDiscoveryCapabilityIsRequired), QuotaDiscoveryCapabilityIsRequired),
        ("QuotaWithoutObservationIsUnavailable", () => RejectQuota(s => s with { ObservedAt = null }, RuntimeEvidenceUnavailable)),
        ("QuotaMissingRequiredWindowIsUnavailable", () => RejectQuota(s => s, RuntimeEvidenceUnavailable,
            BudgetReasonCode.QuotaUnavailable, r => r with { Budget = r.Budget with { RequireSecondaryWindow = true } })),
        (nameof(StaleQuotaIsRejectedAtFreshFinalTime), StaleQuotaIsRejectedAtFreshFinalTime),
        ("QuotaFromTheFutureIsRejected", () => RejectQuota(s => s with { ObservedAt = Now.AddSeconds(1) },
            RuntimeEvidenceUnavailable, BudgetReasonCode.QuotaInvalid)),
        (nameof(SubscriptionReserveDeferralPreservesReset), SubscriptionReserveDeferralPreservesReset),
        (nameof(ExhaustedQuotaWithoutResetDoesNotInventOne), ExhaustedQuotaWithoutResetDoesNotInventOne),
        ("RuntimeHardDenialPrecedesDeferral", () => RejectQuota(s => s with { OrdinaryUsageAllowed = false,
            RateLimits = s.RateLimits with { Primary = new(100, 5, Now + Minute) } }, BudgetDenied, BudgetReasonCode.OrdinaryUsageDisallowed)),
        (nameof(StaticHardDenialPrecedesDeferral), StaticHardDenialPrecedesDeferral),
        ("PriorAttemptsCountAgainstBudget", () => RejectStatic(r => r with { AttemptsAlreadyUsed = 1 },
            BudgetDenied, CoordinationReason.BudgetPolicy, BudgetReasonCode.AttemptLimitExceeded)),
        (nameof(AcquisitionFailureDoesNotTryFallback), AcquisitionFailureDoesNotTryFallback),
        (nameof(HealthFailureStopsQuotaAndExecution), HealthFailureStopsQuotaAndExecution),
        (nameof(LocalExecutionSkipsQuotaDiscovery), LocalExecutionSkipsQuotaDiscovery),
        (nameof(ApprovedExecutionCanProceed), ApprovedExecutionCanProceed),
        ("OutsideWorkingDirectoryStopsBeforeAcquisition", () => RejectStatic(r => r with
        {
            Requirements = r.Requirements with { RequiredAccess = new() { WorkspaceRoot = "/other" } }
        }, CoordinatedExecutionOutcome.InvalidRequest, WorkingDirectoryOutsidePolicy)),
        (nameof(RequestConstraintsArePreserved), RequestConstraintsArePreserved),
        ("ExplicitTierNeedsBindingBeforeAcquisition", () => RejectStatic(r => r with
            { Tier = new("standard", "Standard", "") { Kind = ServiceTierKind.Standard } }, CapabilityIncompatible, PolicyBindingUnsupported)),
        (nameof(PreventiveIsolationCannotBeInferredFromTelemetry), PreventiveIsolationCannotBeInferredFromTelemetry),
        ("ReportedToolViolationRejectsSuccess", () => RejectResult(r => r with
            { ToolActivity = new(ToolEventCoverage.CompletedStream, ShellCommands: 1) }, ReportedToolPolicyViolation)),
        ("RequiredTelemetryMustBeAvailable", () => RejectResult(r => r,
            RequiredToolTelemetryUnavailable, r => r with
            {
                Requirements = r.Requirements with { Enforcement = new() { RequireToolActivityTelemetry = true } }
            })),
        (nameof(ProviderFailureIsPreservedWithoutRetry), ProviderFailureIsPreservedWithoutRetry),
        ("ProviderTimeoutIsPreserved", () => ProviderOutcome(ExecutionStatus.TimedOut, TimedOut)),
        ("ProviderCancellationIsPreserved", () => ProviderOutcome(ExecutionStatus.Cancelled, Cancelled)),
        ("CallerCancellationBeforeAcquisition", () => CancelAt(ExecutionStage.RequestValidation)),
        ("CallerCancellationDuringAcquisition", () => CancelAt(ExecutionStage.ProviderAcquisition)),
        ("CallerCancellationDuringHealthDiscovery", () => CancelAt(ExecutionStage.RuntimeHealthDiscovery)),
        ("CallerCancellationDuringQuotaDiscovery", () => CancelAt(ExecutionStage.RuntimeQuotaDiscovery)),
        ("CallerCancellationDuringExecution", () => CancelAt(ExecutionStage.ExecutionDispatch)),
        (nameof(CoordinationDeadlineIncludesAcquisition), CoordinationDeadlineIncludesAcquisition),
        (nameof(CoordinationDeadlineIncludesRuntimeDiscovery), CoordinationDeadlineIncludesRuntimeDiscovery),
        (nameof(BlockingProviderCancellationCallbackCannotBlockDeadline), BlockingProviderCancellationCallbackCannotBlockDeadline),
        (nameof(ExecutionDeadlineUsesProviderTimeout), ExecutionDeadlineUsesProviderTimeout),
        (nameof(BudgetDurationCapsExecutionWait), BudgetDurationCapsExecutionWait),
        ("InvalidResultIsRejected", () => RejectResult(r => r with { FinalResponse = null }, InvalidProviderResult)),
        (nameof(MalformedUsageDoesNotLeakIntoEvidence), MalformedUsageDoesNotLeakIntoEvidence),
        (nameof(FailedAttemptReportsResourceOverrun), FailedAttemptReportsResourceOverrun),
        (nameof(InvalidStructuredResultIsRejected), InvalidStructuredResultIsRejected),
        (nameof(ReportedResourceLimitViolationIsAccounted), ReportedResourceLimitViolationIsAccounted),
        ("UnexpectedObservedCreditUseIsRejected", () => RejectResult(r => r with
            { AdditionalUsageCreditsConsumed = 1 }, ObservedResourceLimitExceeded)),
        (nameof(UnknownConsumptionIsDistinctFromZero), UnknownConsumptionIsDistinctFromZero),
        (nameof(InclusiveTokenAccounting), InclusiveTokenAccounting),
        (nameof(RegistryOwnsProviderAcrossAttempts), RegistryOwnsProviderAcrossAttempts),
        (nameof(RegistryDrainsDetachedProviderOperation), RegistryDrainsDetachedProviderOperation),
        (nameof(ConcurrentCallsKeepIndependentState), ConcurrentCallsKeepIndependentState),
        (nameof(LifecycleEvidenceIsSanitised), LifecycleEvidenceIsSanitised)
    ];


    private static async Task CoordinatesSuccessfulExecution()
    {
        await using var f = new Fixture();
        f.Provider.Quota = _ =>
        {
            f.Clock.Advance(TimeSpan.FromSeconds(1));
            return Task.FromResult(Snapshot(f.Clock.GetUtcNow()));
        };

        var result = await f.Run();
        Check.Equal(Succeeded, result.Outcome);
        Check.Equal("result", result.FinalResponse);
        Check.Equal(ExecutionStatus.Succeeded, result.ProviderStatus);
        Check.Equal(SubscriptionCreditProtection.BestEffortQuota, result.FinalBudget?.CreditProtection);
        Check.Equal(BudgetReasonCode.QuotaUnavailable, result.InitialBudget?.Reason);
        Check.Equal(Now, result.InitialBudgetEvaluatedAt);
        Check.Equal(Now.AddSeconds(1), result.FinalBudgetEvaluatedAt);
        Check.Equal(Now.AddSeconds(1), result.QuotaObservedAt);
        Check.Equal(TimeSpan.FromSeconds(1), result.CoordinationDuration);
        Check.Equal(TimeSpan.FromMilliseconds(50), result.Consumption.Duration);
        Check.Equal(1, result.Consumption.Attempts);
        Check.Sequence(new[] { ExecutionStage.RequestValidation, ExecutionStage.StaticProviderDiscovery, ExecutionStage.CapabilityValidation,
            ExecutionStage.ExecutionPolicyEvaluation, ExecutionStage.InitialBudgetPreflight, ExecutionStage.ProviderAcquisition,
            ExecutionStage.RuntimeHealthDiscovery, ExecutionStage.RuntimeQuotaDiscovery, ExecutionStage.FinalBudgetEvaluation,
            ExecutionStage.ExecutionDispatch, ExecutionStage.ResultValidation, ExecutionStage.ResourceAccounting, ExecutionStage.Completion },
            result.Lifecycle.Select(e => e.Stage));
        Check.Equal(ExecutionStageOutcome.EvidenceRequired,
            result.Lifecycle.Single(e => e.Stage == ExecutionStage.InitialBudgetPreflight).Outcome);
        Check.Sequence(new[] { "factory", "health", "quota", "execute" }, f.Calls);
    }

    private static async Task RejectStatic(Func<CoordinatedExecutionRequest, CoordinatedExecutionRequest> change,
        CoordinatedExecutionOutcome outcome, CoordinationReason reason, BudgetReasonCode? budgetReason = null)
    {
        await using var f = new Fixture();
        var result = await f.Run(change(f.Request));
        AssertStop(result, outcome, reason);
        if (budgetReason is not null)
            Check.Equal(budgetReason, result.InitialBudget?.Reason);
        Check.Equal(0, f.Calls.Count);
    }

    private static void AssertStop(CoordinatedExecutionResult result, CoordinatedExecutionOutcome outcome, CoordinationReason reason)
    {
        Check.Equal(outcome, result.Outcome);
        Check.Equal(reason, result.Reason);
        Check.Equal(ExecutionStage.Completion, result.Lifecycle[^1].Stage);
        Check.Equal(null, result.FinalResponse);
    }

    private static CoordinatedExecutionRequest RequireApproval(CoordinatedExecutionRequest request) =>
        request with { Requirements = request.Requirements with { RequiresHumanApproval = true } };

    private static async Task DisabledProviderStopsBeforeAcquisition()
    {
        await using var f = new Fixture(enabled: false);
        AssertStop(await f.Run(), ProviderUnavailable, ProviderDisabled);
        Check.Equal(0, f.Calls.Count);
    }

    private static async Task UnsupportedModeStopsBeforeAcquisition()
    {
        await using var f = new Fixture(Descriptor() with
        {
            ExecutionModes = ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.AgentExecution, Supported)
        });
        AssertStop(await f.Run(f.Request with
        {
            Execution = f.Request.Execution with { Mode = ExecutionMode.PureInference },
            Requirements = new(ExecutionMode.PureInference),
            ExecutionAuthorisation = new() { AllowedModes = [ExecutionMode.PureInference] }
        }), CapabilityIncompatible, ExecutionModeUnsupported);
        Check.Equal(0, f.Calls.Count);
    }

    private static async Task PureInferenceNeverInvokesLegacyAgent()
    {
        await using var f = new Fixture();
        f.Factory = _ => Task.FromResult<IProviderCapabilitySource>(new LegacyAgent(f.Provider.Capabilities, f.Calls));
        AssertStop(await f.Run(), CapabilityIncompatible, ProviderCapabilityMismatch);
        Check.Sequence(new[] { "factory" }, f.Calls);
    }

    private static async Task MonetaryAuthorisationDenialIsStatic()
    {
        await using var f = new Fixture(Descriptor() with { Funding = ExecutionFunding.MeteredMonetary });
        var result = await f.Run(f.Request with { Estimate = new() { MeteredSpend = new(1, "USD") } });
        AssertStop(result, BudgetDenied, CoordinationReason.BudgetPolicy);
        Check.Equal(BudgetReasonCode.MonetarySpendingNotAuthorised, result.InitialBudget?.Reason);
        Check.Equal(0, f.Calls.Count);
    }

    private static async Task EligibleMonetaryCannotDispatch()
    {
        foreach (var funding in new[] { ExecutionFunding.MeteredMonetary, ExecutionFunding.PrepaidMonetaryCredit })
        {
            await using var f = new Fixture(Descriptor() with { Funding = funding });
            var cost = new MonetaryAmount(1, "USD");
            var result = await f.Run(RequireApproval(f.Request) with
            {
                Estimate = funding == ExecutionFunding.MeteredMonetary ? new() { MeteredSpend = cost } :
                    new() { PrepaidCreditDebit = cost },
                PrepaidBalance = new(2, "USD"),
                SpendingAuthorisation = new() { MonetaryApiSpending = true, MonetaryCeiling = cost }
            });
            AssertStop(result, BudgetDenied, MonetaryEnforcementUnavailable);
            Check.Equal(BudgetOutcome.Allowed, result.InitialBudget?.Outcome);
            Check.Equal(ExecutionPolicyOutcome.ApprovalRequired, result.PolicyOutcome);
            Check.Equal(0, f.Calls.Count);
        }
    }

    private static async Task ConfirmedCreditPreventionIsReported()
    {
        await using var f = new Fixture(Descriptor() with { PreventsAdditionalUsageCredits = Supported });
        var result = await f.Run(f.Request with
        {
            SpendingAuthorisation = f.Request.SpendingAuthorisation with { RequireNoUsageCreditConsumption = true }
        });
        Check.Equal(Succeeded, result.Outcome);
        Check.Equal(SubscriptionCreditProtection.ConfirmedPrevention, result.FinalBudget?.CreditProtection);
    }

    private static async Task QuotaDiscoveryCapabilityIsRequired()
    {
        await using var f = new Fixture(Descriptor() with { QuotaDiscovery = Unsupported });
        AssertStop(await f.Run(), RuntimeEvidenceUnavailable, QuotaDiscoveryUnavailable);
        Check.Equal(0, f.Calls.Count);
    }

    private static async Task RejectQuota(Func<QuotaSnapshot, QuotaSnapshot> change,
        CoordinatedExecutionOutcome outcome, BudgetReasonCode? budgetReason = null,
        Func<CoordinatedExecutionRequest, CoordinatedExecutionRequest>? configure = null)
    {
        await using var f = new Fixture();
        f.Provider.Quota = _ => Task.FromResult(change(Snapshot(Now)));
        var result = await f.Run(configure?.Invoke(f.Request) ?? f.Request);
        AssertStop(result, outcome, budgetReason is null ? QuotaDiscoveryUnavailable : CoordinationReason.BudgetPolicy);
        Check.Equal(budgetReason, result.FinalBudget?.Reason);
        Check.Equal(0, result.Consumption.Attempts);
        Check.Sequence(new[] { "factory", "health", "quota" }, f.Calls);
    }

    private static async Task StaleQuotaIsRejectedAtFreshFinalTime()
    {
        await using var f = new Fixture();
        f.Provider.Quota = _ =>
        {
            f.Clock.Advance(Minute + TimeSpan.FromSeconds(1));
            return Task.FromResult(Snapshot(Now));
        };
        var result = await f.Run();
        AssertStop(result, RuntimeEvidenceUnavailable, CoordinationReason.BudgetPolicy);
        Check.Equal(Now, result.InitialBudgetEvaluatedAt);
        Check.Equal(Now.AddSeconds(61), result.FinalBudgetEvaluatedAt);
        Check.Equal(BudgetReasonCode.QuotaStale, result.FinalBudget?.Reason);
        Check.Sequence(new[] { "factory", "health", "quota" }, f.Calls);
    }

    private static Task SubscriptionReserveDeferralPreservesReset() => DeferredQuota(96, Now + Minute,
        BudgetReasonCode.SubscriptionReserveInsufficient);

    private static Task ExhaustedQuotaWithoutResetDoesNotInventOne() => DeferredQuota(100, null,
        BudgetReasonCode.SubscriptionCapacityExhausted);

    private static async Task DeferredQuota(int used, DateTimeOffset? reset, BudgetReasonCode reason)
    {
        await using var f = new Fixture();
        f.Provider.Quota = _ => Task.FromResult(Snapshot(Now) with { RateLimits = new(Primary: new(used, 5, reset), SpendControlReached: false) });
        var result = await f.Run();
        AssertStop(result, BudgetDeferred, CoordinationReason.BudgetPolicy);
        Check.Equal(reason, result.FinalBudget?.Reason);
        Check.Equal(reset, result.FinalBudget?.EarliestReconsideration);
        Check.Sequence(new[] { "factory", "health", "quota" }, f.Calls);
    }

    private static async Task AcquisitionFailureDoesNotTryFallback()
    {
        await using var f = new Fixture();
        f.Factory = _ => throw new InvalidOperationException(PrivateText);
        f.RegisterAlternative();
        AssertStop(await f.Run(), ProviderUnavailable, ProviderAcquisitionFailed);
        Check.Sequence(new[] { "factory" }, f.Calls);
    }

    private static async Task HealthFailureStopsQuotaAndExecution()
    {
        await using var f = new Fixture();
        f.Provider.Health = _ => Task.FromResult(new ProviderHealth(ProviderHealthStatus.Unavailable, PrivateText));
        var result = await f.Run();
        AssertStop(result, ProviderUnavailable, ProviderUnhealthy);
        Check.Equal(false, JsonSerializer.Serialize(result).Contains(PrivateText, StringComparison.Ordinal));
        Check.Sequence(new[] { "factory", "health" }, f.Calls);
    }

    private static async Task LocalExecutionSkipsQuotaDiscovery()
    {
        await using var f = new Fixture(Descriptor() with { Funding = ExecutionFunding.Local, QuotaDiscovery = Unsupported });
        var result = await f.Run(f.Request with { Estimate = new() { LocalComputeSlots = 1 }, LocalComputeSlotsAvailable = 1 });
        Check.Equal(Succeeded, result.Outcome);
        Check.Sequence(new[] { "factory", "health", "execute" }, f.Calls);
        Check.Equal(ExecutionStageOutcome.Skipped,
            result.Lifecycle.Single(e => e.Stage == ExecutionStage.RuntimeQuotaDiscovery).Outcome);
    }

    private static async Task StaticHardDenialPrecedesDeferral()
    {
        await using var f = new Fixture(Descriptor() with { Funding = ExecutionFunding.Local });
        var request = f.Request with { Estimate = new() { LocalComputeSlots = 2 }, LocalComputeSlotsAvailable = 1 };
        var deferral = await f.Run(request);
        AssertStop(deferral, BudgetDeferred, CoordinationReason.BudgetPolicy);
        Check.Equal(BudgetReasonCode.LocalCapacityInsufficient, deferral.InitialBudget?.Reason);
        var result = await f.Run(RequireApproval(request) with
        {
            Budget = request.Budget with { MaximumAttempts = 0 }
        });
        AssertStop(result, BudgetDenied, CoordinationReason.BudgetPolicy);
        Check.Equal(BudgetReasonCode.AttemptLimitExceeded, result.InitialBudget?.Reason);
        Check.Equal(0, f.Calls.Count);
    }

    private static async Task ApprovedExecutionCanProceed()
    {
        await using var f = new Fixture();
        var result = await f.Run(RequireApproval(f.Request) with
        {
            ExecutionAuthorisation = f.Request.ExecutionAuthorisation with { HumanApprovalGranted = true }
        });
        Check.Equal(Succeeded, result.Outcome);
        Check.Sequence(new[] { "factory", "health", "quota", "execute" }, f.Calls);
    }

    private static async Task RequestConstraintsArePreserved()
    {
        await using var f = new Fixture(Descriptor(ExecutionMode.AgentExecution) with
        {
            PolicyBoundExecution = Supported,
            ExecutionAccessSupport = ImmutableDictionary<ExecutionAccess, CapabilitySupport>.Empty
                .Add(ExecutionAccess.FilesystemRead, Supported).Add(ExecutionAccess.FilesystemWrite, Supported)
        });
        var tier = new ServiceTier("priority-id", "Priority", "") { Kind = ServiceTierKind.Priority };
        var scope = new ExecutionAccessScope
        {
            WorkspaceRoot = "/synthetic", Access = ExecutionAccess.FilesystemRead | ExecutionAccess.FilesystemWrite,
            ReadPaths = ["/synthetic/read"], WritePaths = ["/synthetic/write"]
        };
        var request = f.Request with
        {
            Tier = tier, SpendingAuthorisation = f.Request.SpendingAuthorisation with { PriorityTier = true },
            Execution = f.Request.Execution with { Sandbox = ExecutionSandbox.WorkspaceWrite, Timeout = Minute },
            Requirements = f.Request.Requirements with { RequiredAccess = scope },
            ExecutionAuthorisation = f.Request.ExecutionAuthorisation with { GrantedAccess = scope }
        };

        var result = await f.Run(request);
        Check.Equal(Succeeded, result.Outcome);
        Check.Equal(request.Execution, f.Provider.LastExecution);
        Check.Equal(tier, f.Provider.LastTier);
        Check.Equal(scope, f.Provider.LastRequirements?.RequiredAccess);
        Check.Equal(ExecutionSandbox.WorkspaceWrite, f.Provider.LastRequirements?.Enforcement.Sandbox);
        Check.Sequence(new[] { "factory", "health", "quota", "bound-execute" }, f.Calls);
    }

    private static async Task PreventiveIsolationCannotBeInferredFromTelemetry()
    {
        await using var f = new Fixture(Descriptor(ExecutionMode.AgentExecution) with
        {
            ToolIsolation = Descriptor().ToolIsolation.SetItem(ToolIsolationGuarantee.BlocksShellExecution, Unverified)
                .SetItem(ToolIsolationGuarantee.BlocksAllToolExecution, Unsupported)
        });
        f.Provider.Execute = (_, _) => Task.FromResult(Success() with { ToolActivity = new(ToolEventCoverage.CompletedStream) });
        var result = await f.Run();
        AssertStop(result, CapabilityIncompatible, CoordinationReason.ExecutionPolicy);
        Check.Equal(ExecutionPolicyReasonCode.CapabilityUnverified, result.PolicyReason?.Code);
        Check.Equal(0, f.Calls.Count);
    }

    private static async Task ProviderFailureIsPreservedWithoutRetry()
    {
        await ProviderOutcome(ExecutionStatus.AgentFailed, ExecutionFailed);
        await using var f = new Fixture();
        f.RegisterAlternative();
        f.Provider.Execute = (_, _) => throw new InvalidOperationException(PrivateText);
        var result = await f.Run();
        AssertStop(result, ExecutionFailed, ProviderExecutionException);
        Check.Equal(1, result.Consumption.Attempts);
        Check.Sequence(new[] { "factory", "health", "quota", "execute" }, f.Calls);
    }

    private static async Task ProviderOutcome(ExecutionStatus status, CoordinatedExecutionOutcome expected)
    {
        await using var f = new Fixture();
        f.RegisterAlternative();
        f.Provider.Execute = (_, _) => Task.FromResult(Success() with { Status = status, ExitCode = 7 });
        var result = await f.Run();
        Check.Equal(expected, result.Outcome);
        Check.Equal(status, result.ProviderStatus);
        Check.Equal(7, result.ProviderExitCode);
        Check.Equal(1, result.Consumption.Attempts);
        Check.Equal(10L, result.Consumption.Tokens?.InputTokens);
        Check.Sequence(new[] { "factory", "health", "quota", "execute" }, f.Calls);
    }

    private static async Task CancelAt(ExecutionStage stage)
    {
        await using var f = new Fixture();
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = Signal();
        var observed = Signal();
        async Task<T> Hold<T>(T value, CancellationToken token, bool sharedFactory = false)
        {
            entered.SetResult(token);
            if (sharedFactory)
                await release.Task;
            else
            {
                try
                {
                    await release.Task.WaitAsync(token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    observed.TrySetResult();
                    throw;
                }
            }
            return value;
        }

        switch (stage)
        {
            case ExecutionStage.RequestValidation: cancellation.Cancel(); break;
            case ExecutionStage.ProviderAcquisition: f.Factory = ct => Hold<IProviderCapabilitySource>(f.Provider, ct, true); break;
            case ExecutionStage.RuntimeHealthDiscovery: f.Provider.Health = ct => Hold(new ProviderHealth(ProviderHealthStatus.Healthy), ct); break;
            case ExecutionStage.RuntimeQuotaDiscovery: f.Provider.Quota = ct => Hold(Snapshot(Now), ct); break;
            case ExecutionStage.ExecutionDispatch: f.Provider.Execute = (_, ct) => Hold(Success(), ct); break;
            default: throw new ArgumentOutOfRangeException(nameof(stage));
        }

        try
        {
            var run = f.Run(token: cancellation.Token);
            if (stage != ExecutionStage.RequestValidation)
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            cancellation.Cancel();

            var result = await run.WaitAsync(TimeSpan.FromSeconds(3));
            AssertStop(result, Cancelled, CallerCancelled);
            Check.Equal(stage, result.Lifecycle[^2].Stage);
            Check.Equal(stage == ExecutionStage.ExecutionDispatch ? 1 : 0, result.Consumption.Attempts);
            if (stage == ExecutionStage.ProviderAcquisition)
                Check.Equal(false, (await entered.Task).IsCancellationRequested);
            else if (stage != ExecutionStage.RequestValidation)
                await observed.Task.WaitAsync(TimeSpan.FromSeconds(3));

            var expected = new[] { "factory", "health", "quota", "execute" };
            var expectedCount = stage switch
            {
                ExecutionStage.RequestValidation => 0,
                ExecutionStage.ProviderAcquisition => 1,
                ExecutionStage.RuntimeHealthDiscovery => 2,
                ExecutionStage.RuntimeQuotaDiscovery => 3,
                _ => 4
            };
            Check.Sequence(expected.Take(expectedCount), f.Calls);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    private static async Task CoordinationDeadlineIncludesAcquisition()
    {
        await using var f = new Fixture();
        var entered = Signal();
        var release = Signal();
        f.Factory = _ =>
        {
            entered.SetResult();
            release.Task.GetAwaiter().GetResult();
            return Task.FromResult<IProviderCapabilitySource>(f.Provider);
        };

        try
        {
            var execution = f.Run(f.Request with { CoordinationTimeout = Minute });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            f.Clock.Advance(Minute);
            var result = await execution.WaitAsync(TimeSpan.FromSeconds(3));
            AssertStop(result, TimedOut, CoordinationDeadlineExceeded);
            Check.Equal(ExecutionStage.ProviderAcquisition, result.Lifecycle[^2].Stage);
            Check.Equal(Minute, result.CoordinationDuration);
            Check.Sequence(new[] { "factory" }, f.Calls);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    private static async Task CoordinationDeadlineIncludesRuntimeDiscovery()
    {
        await using var f = new Fixture();
        var entered = Signal();
        var release = Signal();
        f.Provider.Quota = async _ =>
        {
            entered.SetResult();
            await release.Task;
            return Snapshot(Now);
        };
        try
        {
            var execution = f.Run(f.Request with { CoordinationTimeout = Minute });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            f.Clock.Advance(Minute);
            var result = await execution.WaitAsync(TimeSpan.FromSeconds(3));
            AssertStop(result, TimedOut, CoordinationDeadlineExceeded);
            Check.Equal(ExecutionStage.RuntimeQuotaDiscovery, result.Lifecycle[^2].Stage);
            Check.Equal(null, result.FinalBudget);
            Check.Sequence(new[] { "factory", "health", "quota" }, f.Calls);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    private static async Task BlockingProviderCancellationCallbackCannotBlockDeadline()
    {
        await using var f = new Fixture();
        var ready = Signal();
        var callbackEntered = Signal();
        var release = Signal();
        f.Provider.Quota = async ct =>
        {
            using var registration = ct.Register(() =>
            {
                callbackEntered.SetResult();
                release.Task.GetAwaiter().GetResult();
            });
            ready.SetResult();
            await release.Task;
            return Snapshot(Now);
        };
        try
        {
            var run = f.Run(f.Request with { CoordinationTimeout = Minute });
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await Task.Run(() => f.Clock.Advance(Minute)).WaitAsync(TimeSpan.FromSeconds(3));
            await callbackEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            AssertStop(await run.WaitAsync(TimeSpan.FromSeconds(3)), TimedOut, CoordinationDeadlineExceeded);
            Check.Sequence(new[] { "factory", "health", "quota" }, f.Calls);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    private static Task ExecutionDeadlineUsesProviderTimeout() => ExecutionDeadline(r =>
        r with { Execution = r.Execution with { Timeout = Minute } });

    private static Task BudgetDurationCapsExecutionWait() => ExecutionDeadline(r =>
        r with { Budget = r.Budget with { MaximumDuration = Minute }, Estimate = new() { Duration = Minute } });

    private static async Task ExecutionDeadline(Func<CoordinatedExecutionRequest, CoordinatedExecutionRequest> configure)
    {
        await using var f = new Fixture();
        var entered = Signal();
        f.Provider.Execute = async (_, ct) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Success();
        };
        var execution = f.Run(configure(f.Request));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        f.Clock.Advance(Minute);
        var result = await execution.WaitAsync(TimeSpan.FromSeconds(3));
        AssertStop(result, TimedOut, ExecutionDeadlineExceeded);
        Check.Equal(ExecutionStage.ExecutionDispatch, result.Lifecycle[^2].Stage);
        Check.Equal(1, result.Consumption.Attempts);
        Check.Equal(null, result.Consumption.Duration);
        Check.Sequence(new[] { "factory", "health", "quota", "execute" }, f.Calls);
    }

    private static async Task RejectResult(Func<ExecutionResult, ExecutionResult> change, CoordinationReason reason,
        Func<CoordinatedExecutionRequest, CoordinatedExecutionRequest>? configure = null)
    {
        await using var f = new Fixture();
        f.Provider.Execute = (_, _) => Task.FromResult(change(Success()));
        var result = await f.Run(configure?.Invoke(f.Request) ?? f.Request);
        AssertStop(result, ResultValidationFailed, reason);
        Check.Equal(1, result.Consumption.Attempts);
        Check.Equal(ExecutionStatus.Succeeded, result.ProviderStatus);
        Check.Equal(ExecutionStage.ResourceAccounting, result.Lifecycle[^2].Stage);
        Check.Sequence(new[] { "factory", "health", "quota", "execute" }, f.Calls);
    }

    private static async Task MalformedUsageDoesNotLeakIntoEvidence()
    {
        await using var f = new Fixture();
        f.Provider.Execute = (_, _) => Task.FromResult(Success() with { Usage = new(long.MaxValue, 0, null, 1, null) });
        var result = await f.Run();
        AssertStop(result, ResultValidationFailed, InvalidProviderResult);
        Check.Equal(null, result.Consumption.Tokens);
        Check.Equal(true, JsonSerializer.Serialize(result).Contains(nameof(result.Consumption), StringComparison.Ordinal));
    }

    private static async Task FailedAttemptReportsResourceOverrun()
    {
        await using var f = new Fixture();
        f.Provider.Execute = (_, _) => Task.FromResult(Success() with { Status = ExecutionStatus.AgentFailed });
        var result = await f.Run(f.Request with
        {
            Budget = f.Request.Budget with { MaximumInputTokens = 1 },
            Estimate = new() { InputTokens = 1 }
        });
        AssertStop(result, ExecutionFailed, ProviderExecutionStatus);
        Check.Equal(true, result.ObservedResourceLimitExceeded);
        Check.Equal(10L, result.Consumption.Tokens?.InputTokens);
    }

    private static async Task InvalidStructuredResultIsRejected()
    {
        await using var f = new Fixture(Descriptor() with { StructuredOutput = Supported, PolicyBoundExecution = Supported });
        var result = await f.Run(f.Request with { Requirements = ExecutionPolicyProfiles.StructuredInference() });
        AssertStop(result, ResultValidationFailed, InvalidProviderResult);
        Check.Equal(ExecutionStatus.Succeeded, result.ProviderStatus);
        Check.Sequence(new[] { "factory", "health", "quota", "bound-execute" }, f.Calls);
    }

    private static async Task ReportedResourceLimitViolationIsAccounted()
    {
        await using var f = new Fixture();
        var result = await f.Run(f.Request with
        {
            Budget = f.Request.Budget with { MaximumTotalTokens = 14 },
            Estimate = new() { InputTokens = 10, OutputTokens = 4 }
        });
        AssertStop(result, ResultValidationFailed, ObservedResourceLimitExceeded);
        Check.Equal(15L, result.Consumption.Tokens?.TotalTokens);
        Check.Equal(ExecutionStatus.Succeeded, result.ProviderStatus);
        Check.Equal(1, result.Consumption.Attempts);
    }

    private static async Task UnknownConsumptionIsDistinctFromZero()
    {
        await using var f = new Fixture();
        f.Provider.Execute = (_, _) => Task.FromResult(Success() with { Usage = null });
        var unknown = await f.Run();
        f.Provider.Execute = (_, _) => Task.FromResult(Success() with
        {
            Usage = new(0, 0, null, 0, null),
            AdditionalUsageCreditsConsumed = 0
        });
        var zero = await f.Run();
        Check.Equal(Succeeded, unknown.Outcome);
        Check.Equal(Succeeded, zero.Outcome);
        Check.Equal(null, unknown.Consumption.Tokens);
        Check.Equal(null, unknown.Consumption.AdditionalUsageCredits);
        Check.Equal(null, zero.Consumption.MeteredSpend);
        Check.Equal(0L, zero.Consumption.Tokens?.TotalTokens);
        Check.Equal(0m, zero.Consumption.AdditionalUsageCredits);
    }

    private static async Task InclusiveTokenAccounting()
    {
        await using var f = new Fixture();
        var result = await f.Run(f.Request with
        {
            Budget = f.Request.Budget with { MaximumTotalTokens = 15 },
            Estimate = new() { InputTokens = 10, OutputTokens = 5 }
        });
        Check.Equal(Succeeded, result.Outcome);
        Check.Equal(15L, result.Consumption.Tokens?.TotalTokens);
        Check.Equal(3L, result.Consumption.Tokens?.CachedInputTokens);
        Check.Equal(2L, result.Consumption.Tokens?.ReasoningOutputTokens);
    }

    private static async Task RegistryOwnsProviderAcrossAttempts()
    {
        await using var f = new Fixture();
        Check.Equal(Succeeded, (await f.Run()).Outcome);
        Check.Equal(Succeeded, (await f.Run()).Outcome);
        Check.Equal(0, f.Calls.Count(c => c == "dispose"));
        await f.Registry.DisposeAsync();
        Check.Sequence(new[] { "factory", "health", "quota", "execute", "health", "quota", "execute", "dispose" }, f.Calls);
    }

    private static async Task RegistryDrainsDetachedProviderOperation()
    {
        await using var f = new Fixture();
        var entered = Signal();
        var release = Signal();
        f.Provider.Execute = async (_, _) =>
        {
            entered.SetResult();
            await release.Task;
            return Success();
        };
        try
        {
            var run = f.Run(f.Request with { CoordinationTimeout = Minute });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            f.Clock.Advance(Minute);
            var result = await run.WaitAsync(TimeSpan.FromSeconds(3));
            AssertStop(result, TimedOut, CoordinationDeadlineExceeded);
            Check.Equal(null, result.Consumption.Tokens);
            var shutdown = f.Registry.DisposeAsync().AsTask();
            Check.Equal(false, shutdown.IsCompleted);
            Check.Equal(false, f.Calls.Contains("dispose"));
            release.SetResult();
            await shutdown.WaitAsync(TimeSpan.FromSeconds(3));
            Check.Equal("dispose", f.Calls.Last());
        }
        finally
        {
            release.TrySetResult();
        }
    }

    private static async Task ConcurrentCallsKeepIndependentState()
    {
        await using var f = new Fixture();
        var bothEntered = Signal();
        var release = Signal();
        var attempts = 0;
        f.Provider.Execute = async (request, _) =>
        {
            if (Interlocked.Increment(ref attempts) == 2)
                bothEntered.SetResult();
            await release.Task;
            return Success() with { FinalResponse = request.Prompt, Usage = request.Prompt == "a" ? null : new(1, 0, null, 2, null) };
        };
        try
        {
            var a = f.Run(f.Request with { TaskId = "a", Execution = f.Request.Execution with { Prompt = "a" } });
            var b = f.Run(f.Request with { TaskId = "b", Execution = f.Request.Execution with { Prompt = "b" } });
            await bothEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            release.SetResult();
            var results = await Task.WhenAll(a, b);
            Check.Sequence(new[] { "a", "b" }, results.Select(r => r.FinalResponse));
            Check.Sequence(new long?[] { null, 3 }, results.Select(r => r.Consumption.Tokens?.TotalTokens));
            Check.Sequence(new int?[] { 1, 1 }, results.Select(r => r.Consumption.Attempts));
            Check.Equal(1, f.Calls.Count(c => c == "factory"));
            Check.Equal(2, f.Calls.Count(c => c == "quota"));
        }
        finally
        {
            release.TrySetResult();
        }
    }

    private static async Task LifecycleEvidenceIsSanitised()
    {
        await using var f = new Fixture();
        f.Provider.Health = _ => Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy, PrivateText));
        f.Provider.Quota = _ => Task.FromResult(Snapshot(Now) with
        {
            RateLimits = Snapshot(Now).RateLimits with { LimitName = PrivateText }
        });
        f.Provider.Execute = (_, _) => Task.FromResult(Success() with
        {
            SessionId = PrivateText, Status = ExecutionStatus.AgentFailed, FinalResponse = PrivateText
        });
        var result = await f.Run(f.Request with { TaskId = PrivateText, ProjectId = PrivateText,
            Execution = f.Request.Execution with { Prompt = PrivateText, WorkingDirectory = "/" + PrivateText } });
        Check.Equal(false, JsonSerializer.Serialize(result).Contains(PrivateText, StringComparison.Ordinal));
        Check.Equal(ExecutionStatus.AgentFailed, result.ProviderStatus);
        Check.Equal(15L, result.Consumption.Tokens?.TotalTokens);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static ProviderCapabilities Descriptor(ExecutionMode mode = ExecutionMode.PureInference) =>
        new("selected", ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(mode, Supported),
            Supported, Supported, Supported, Unsupported, Supported,
            Enum.GetValues<ExecutionSandbox>().ToImmutableDictionary(sandbox => sandbox, _ => Supported),
            Enum.GetValues<ToolIsolationGuarantee>().ToImmutableDictionary(control => control, _ => Supported))
        { Funding = ExecutionFunding.Subscription };

    private static QuotaSnapshot Snapshot(DateTimeOffset observedAt) =>
        new(true, new(Primary: new(10, 5, Now.AddMinutes(10)), SpendControlReached: false),
            ImmutableDictionary<string, RateLimitBucket>.Empty, null) { ObservedAt = observedAt };

    private static ExecutionResult Success() =>
        new(ExecutionStatus.Succeeded, "synthetic-session", "result", new(10, 3, 1, 5, 2), TimeSpan.FromMilliseconds(50), 0);

    private sealed class Fixture : IAsyncDisposable
    {
        internal Fixture(ProviderCapabilities? capabilities = null, bool enabled = true)
        {
            capabilities ??= Descriptor();
            Provider = new(capabilities, Calls);
            Factory = _ => Task.FromResult<IProviderCapabilitySource>(Provider);
            Registry.Register(capabilities, enabled, token =>
            {
                Calls.Enqueue("factory");
                return Factory(token);
            });
            var mode = capabilities.ExecutionModes.Keys.Single();
            Request = new(capabilities.ProviderId, "task", new("prompt", "model-id", new("specific-effort"), "/synthetic") { Mode = mode },
                new(mode), new() { AllowedModes = [mode] }, new(),
                new() { SubscriptionInference = true }, new(), Minute * 3);
            Coordinator = new(Registry, Clock);
        }

        internal ProviderRegistry Registry { get; } = new();
        internal ManualClock Clock { get; } = new();
        internal ConcurrentQueue<string> Calls { get; } = new();
        internal FakeProvider Provider { get; }
        internal Func<CancellationToken, Task<IProviderCapabilitySource>> Factory { get; set; }
        internal CoordinatedExecutionRequest Request { get; }
        private ExecutionCoordinator Coordinator { get; }
        internal Task<CoordinatedExecutionResult> Run(CoordinatedExecutionRequest? request = null, CancellationToken token = default) =>
            Coordinator.ExecuteAsync(request ?? Request, token);

        internal void RegisterAlternative() => Registry.Register(Descriptor() with { ProviderId = "other" }, true, _ =>
        {
            Calls.Enqueue("alternative-factory");
            throw new InvalidOperationException("Unexpected fallback.");
        });

        public ValueTask DisposeAsync() => Registry.DisposeAsync();
    }

    private sealed class FakeProvider(ProviderCapabilities capabilities, ConcurrentQueue<string> calls)
        : IProviderCapabilitySource, IProviderHealthCheck, IQuotaDiscovery, IPolicyBoundExecution, IModelCatalogue, IAsyncDisposable
    {
        public ProviderCapabilities Capabilities => capabilities;
        internal Func<CancellationToken, Task<QuotaSnapshot>> Quota { get; set; } = _ => Task.FromResult(Snapshot(Now));
        internal Func<CancellationToken, Task<ProviderHealth>> Health { get; set; } = _ => Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy));
        internal Func<ExecutionRequest, CancellationToken, Task<ExecutionResult>> Execute { get; set; } = (_, _) => Task.FromResult(Success());
        internal ExecutionRequest? LastExecution { get; private set; }
        internal TaskExecutionRequirements? LastRequirements { get; private set; }
        internal ServiceTier? LastTier { get; private set; }

        public Task<QuotaSnapshot> ReadQuotaAsync(CancellationToken cancellationToken)
        {
            calls.Enqueue("quota");
            return Quota(cancellationToken);
        }

        public Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken)
        {
            calls.Enqueue("health");
            return Health(cancellationToken);
        }

        public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken)
        {
            calls.Enqueue("execute");
            return Execute(request, cancellationToken);
        }

        public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, TaskExecutionRequirements effectiveRequirements,
            ServiceTier? tier, CancellationToken cancellationToken)
        {
            calls.Enqueue("bound-execute");
            LastExecution = request;
            LastRequirements = effectiveRequirements;
            LastTier = tier;
            return Execute(request, cancellationToken);
        }

        public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(bool includeHidden, CancellationToken cancellationToken)
        {
            calls.Enqueue("catalogue");
            throw new InvalidOperationException("Unexpected metadata discovery.");
        }

        public ValueTask DisposeAsync()
        {
            calls.Enqueue("dispose");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class LegacyAgent(ProviderCapabilities capabilities, ConcurrentQueue<string> calls)
        : IProviderCapabilitySource, IAgentExecution
    {
        public ProviderCapabilities Capabilities => capabilities;
        public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken)
        {
            calls.Enqueue("legacy-agent");
            return Task.FromResult(Success());
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private readonly object gate = new();
        private readonly List<ManualTimer> timers = [];
        private long ticks;

        public override DateTimeOffset GetUtcNow() => Now.AddTicks(GetTimestamp());
        public override long GetTimestamp() => Interlocked.Read(ref ticks);
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        internal void Advance(TimeSpan by)
        {
            ManualTimer[] due;
            lock (gate)
            {
                var now = Interlocked.Add(ref ticks, by.Ticks);
                due = timers.Where(timer => timer.DueAt <= now).ToArray();
                foreach (var timer in due)
                    timer.DueAt = long.MaxValue;
            }
            foreach (var timer in due)
                timer.Fire();
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (gate)
            {
                var timer = new ManualTimer(this, callback, state);
                timer.Change(dueTime, period);
                timers.Add(timer);
                return timer;
            }
        }

        private sealed class ManualTimer(ManualClock owner, TimerCallback callback, object? state) : ITimer
        {
            internal long DueAt { get; set; }
            internal void Fire() => callback(state);

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (period != Timeout.InfiniteTimeSpan)
                    throw new NotSupportedException("Only one-shot timers are needed.");
                lock (owner.gate)
                    DueAt = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : owner.ticks + dueTime.Ticks;
                return true;
            }

            public void Dispose()
            {
                lock (owner.gate)
                    owner.timers.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
