using Confluxor.Core.Observability;
using System.Collections.Immutable;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using static Confluxor.Core.CoordinatedExecutionOutcome;
using static Confluxor.Core.CoordinationReason;
using static Confluxor.Core.ExecutionStage;
using static Confluxor.Core.ExecutionStageOutcome;

namespace Confluxor.Core;

/// <summary>Application entry point for a single explicitly selected execution.</summary>
public sealed partial class ExecutionCoordinator(ProviderRegistry registry, TimeProvider timeProvider,
    IOrchestrationPersistence? persistence = null)
{
    private readonly ProviderRegistry registry = registry ?? throw new ArgumentNullException(nameof(registry));
    private readonly TimeProvider clock = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    private static readonly TimeSpan MaximumTimeout = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    public ExecutionCoordinator(ProviderRegistry registry, TimeProvider timeProvider) : this(registry, timeProvider, null) { }

    public Task<CoordinatedExecutionResult> ExecuteAsync(
        CoordinatedExecutionRequest request, CancellationToken cancellationToken = default) =>
        ExecuteAsync(request, null, cancellationToken);

    internal async Task<CoordinatedExecutionResult> ExecuteAsync(CoordinatedExecutionRequest request,
        Func<CancellationToken, Task<bool>>? checkDispatch, CancellationToken cancellationToken,
        Func<bool>? checkOperationalDispatch = null, ProviderHandoff? handoff = null)
    {
        var run = new Run(clock);
        if (cancellationToken.IsCancellationRequested)
            return run.Stop(CoordinatedExecutionOutcome.Cancelled, CallerCancelled);
        if (!Valid(request) || request.Execution.ContextBudget is { } context &&
            (!context.Fits(request.Execution.Prompt) || Context.ContextDisclosure.ContainsCredential(request.Execution.Prompt)) || (persistence is null
            ? request.PersistenceExecutionId is not null
            : request.PersistenceExecutionId is null || request.PersistenceExecutionId == Guid.Empty))
            return run.Stop(CoordinatedExecutionOutcome.InvalidRequest, CoordinationReason.InvalidRequest);

        if (request.StepInputs is { } inputs && (inputs.Authority.Scope.Task != request.TaskId ||
            (inputs.MembershipRevision is not null && (checkDispatch is null || handoff is null)) ||
            !inputs.Evaluate(Workflows.WorkflowBoundary.Dispatch, clock.GetUtcNow()).Covered))
            return run.Stop(CoordinatedExecutionOutcome.ExecutionPolicyDenied, CoordinationReason.ExecutionPolicy);

        var coordinationRemaining = request.CoordinationTimeout - run.Elapsed;
        var remaining = request.Execution.LimitExecutionDuration(clock.GetUtcNow(), coordinationRemaining);
        if (remaining <= TimeSpan.Zero)
            return run.Stop(CoordinatedExecutionOutcome.TimedOut, remaining < coordinationRemaining
                ? ExecutionDeadlineExceeded : CoordinationDeadlineExceeded);
        using var deadline = new CancellationTokenSource(remaining, clock);
        using var coordination = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        var token = coordination.Token;
        DurableExecution? durable = null;
        if (persistence is not null)
        {
            var record = new ExecutionRecord(request.PersistenceExecutionId!.Value, request.TaskId, request.ProjectId,
                request.ProviderId, request.Execution.Mode, clock.GetUtcNow());
            durable = new DurableExecution(persistence, record, clock);
            if (!await durable.CreateAsync(token).ConfigureAwait(false))
                return durable.Failure(run.Stop(CoordinatedExecutionOutcome.PersistenceUnavailable, durable.FailureReason));
        }

        var result = await ExecuteCoreAsync(request, run, durable, checkDispatch, cancellationToken, deadline, token, checkOperationalDispatch, handoff).ConfigureAwait(false);
        if (remaining < coordinationRemaining && result.Reason == CoordinationDeadlineExceeded && deadline.IsCancellationRequested)
            result = result with { Reason = ExecutionDeadlineExceeded };
        return durable is null ? result : await durable.SettleAsync(result, run.AttemptInvoked).ConfigureAwait(false);
    }

    private async Task<CoordinatedExecutionResult> ExecuteCoreAsync(CoordinatedExecutionRequest request, Run run,
        DurableExecution? durable, Func<CancellationToken, Task<bool>>? checkDispatch, CancellationToken cancellationToken,
        CancellationTokenSource deadline, CancellationToken token, Func<bool>? checkOperationalDispatch, ProviderHandoff? handoff)
    {
        CancellationTokenSource? executionDeadline = null;
        Task<T> Start<T>(Func<CancellationToken, Task<T>> begin, CancellationToken ct) =>
            handoff is null ? begin(ct) : handoff.StartAsync(begin, ct);

        try
        {
            if (checkOperationalDispatch?.Invoke() == false)
                return run.Stop(CoordinatedExecutionOutcome.ExecutionPolicyDenied, CoordinationReason.ExecutionPolicy);
            run.Next(StaticProviderDiscovery);
            token.ThrowIfCancellationRequested();
            var registration = registry.FindRegistration(request.ProviderId);
            if (registration is null)
                return run.Stop(ProviderUnavailable, ProviderUnknown);
            if (!registration.Enabled)
                return run.Stop(ProviderUnavailable, ProviderDisabled);

            run.Next(CapabilityValidation);
            var capabilities = registration.Capabilities;
            if (ExecutionPolicy.CheckMode(capabilities, request.Execution.Mode) is { } modeDenial)
            {
                run.Policy = new(ExecutionPolicyOutcome.Denied, modeDenial);
                return run.Stop(CapabilityIncompatible, ExecutionModeUnsupported);
            }

            var requirements = request.Requirements with
            {
                Enforcement = request.Requirements.Enforcement with
                {
                    Sandbox = request.Execution.Sandbox ?? request.Requirements.Enforcement.Sandbox
                }
            };
            var scope = requirements.RequiredAccess;
            var workspace = scope.WorkspaceRoot ?? request.ExecutionAuthorisation.GrantedAccess?.WorkspaceRoot;
            if (workspace is not null && !ExecutionPolicy.IsWorkingDirectoryWithin(request.Execution.WorkingDirectory, workspace))
                return run.Stop(CoordinatedExecutionOutcome.InvalidRequest, WorkingDirectoryOutsidePolicy);

            var requiresBinding = request.Tier is not null || workspace is not null ||
                !scope.ReadPaths.IsDefaultOrEmpty || !scope.WritePaths.IsDefaultOrEmpty ||
                !scope.McpServers.IsDefaultOrEmpty || !scope.McpTools.IsDefaultOrEmpty ||
                requirements.Enforcement.RequireStructuredOutput;
            if (requiresBinding && capabilities.PolicyBoundExecution != CapabilitySupport.Supported)
                return run.Stop(CapabilityIncompatible, PolicyBindingUnsupported);

            run.Next(ExecutionPolicyEvaluation);
            var policy = ExecutionPolicy.Evaluate(registration, requirements, request.ExecutionAuthorisation);
            run.Policy = policy;
            if (policy.Outcome == ExecutionPolicyOutcome.Denied)
            {
                var outcome = policy.Reason.Code switch
                {
                    ExecutionPolicyReasonCode.InvalidRequirements or ExecutionPolicyReasonCode.InvalidAuthorisation =>
                        CoordinatedExecutionOutcome.InvalidRequest,
                    ExecutionPolicyReasonCode.CapabilityUnsupported or ExecutionPolicyReasonCode.CapabilityUnknown
                        or ExecutionPolicyReasonCode.CapabilityUnverified => CapabilityIncompatible,
                    _ => ExecutionPolicyDenied
                };
                return run.Stop(outcome, CoordinationReason.ExecutionPolicy);
            }

            // An approval outcome is provisional while independent static hard denials are checked.
            run.Next(InitialBudgetPreflight, policy.Outcome == ExecutionPolicyOutcome.ApprovalRequired
                ? EvidenceRequired : Passed);
            run.InitialEvaluatedAt = clock.GetUtcNow();
            var budget = new BudgetEvaluationRequest(registration, request.Budget,
                request.SpendingAuthorisation, request.Estimate, run.InitialEvaluatedAt.Value)
            {
                ProjectId = request.ProjectId, TaskId = request.TaskId, Tier = request.Tier,
                PrepaidBalance = request.PrepaidBalance, LocalComputeSlotsAvailable = request.LocalComputeSlotsAvailable,
                IsFallback = request.IsFallback, AttemptsAlreadyUsed = request.AttemptsAlreadyUsed
            };
            if (registration.PersonalProviderManagedSubscription &&
                (durable is null || checkDispatch is null || handoff is null ||
                 request.Execution.DurableProviderDispatch is not { PersonalProviderManagedSubscription: true } binding ||
                 binding.Qualification != registration.CommittedDispatchQualification ||
                 binding.Dispatch != request.PersistenceExecutionId || binding.Model != request.Execution.Model ||
                 binding.Provider != request.ProviderId || binding.Funding != ExecutionFunding.Subscription ||
                 binding.FundingAuthority is not null))
                return run.Stop(BudgetDenied, UsageCreditEnforcementUnavailable);
            var initial = BudgetPolicyEngine.Evaluate(budget);
            run.Initial = initial;
            var needsQuota = capabilities.Funding == ExecutionFunding.Subscription &&
                initial is { Outcome: BudgetOutcome.Denied, Reason: BudgetReasonCode.QuotaUnavailable };
            if (initial.Outcome == BudgetOutcome.Denied && !needsQuota)
                return run.Stop(initial.Reason == BudgetReasonCode.InvalidInput
                    ? CoordinatedExecutionOutcome.InvalidRequest : BudgetDenied, CoordinationReason.BudgetPolicy);

            if (request.Budget.MaximumDuration == TimeSpan.Zero)
                return run.Stop(BudgetDenied, ExecutionDurationExhausted);
            var monetary = MonetaryExecutionPolicy.IsMonetary(capabilities.Funding);
            var reservation = request.ReservedMonetaryInvocation;
            bool CurrentMonetaryAuthority() => !monetary ||
                (reservation is not null && durable is not null && checkDispatch is not null &&
                request.Execution.Mode == ExecutionMode.PureInference && request.Tier is null &&
                request.PersistenceExecutionId == reservation.Dispatch && reservation.Authorisation == request.SpendingAuthorisation.MonetaryRoute &&
                reservation.EvidenceDigest == registration.MonetaryEvidence?.EvidenceDigest &&
                MonetaryExecutionPolicy.Allowed(registration, request.TaskId,
                    new(request.ProviderId, request.Execution.Model, request.Execution.ReasoningEffort?.Id),
                    request.SpendingAuthorisation, request.Estimate, clock.GetUtcNow()));
            if (!CurrentMonetaryAuthority()) return run.Stop(BudgetDenied, MonetaryEnforcementUnavailable);
            var creditLimit = request.ReservedCreditInvocation;
            var usesCredits = capabilities.Funding == ExecutionFunding.Subscription && request.SpendingAuthorisation.AdditionalUsageCredits;
            bool CurrentCreditAuthority() => !usesCredits || (creditLimit is not null && durable is not null && checkDispatch is not null &&
                request.Execution.Mode == ExecutionMode.PureInference && request.Tier is null &&
                request.PersistenceExecutionId == creditLimit.Dispatch && creditLimit.Authorisation == request.SpendingAuthorisation.UsageCreditRoute &&
                creditLimit.EvidenceDigest == registration.UsageCreditEvidence?.EvidenceDigest &&
                SubscriptionCreditExecutionPolicy.Allowed(registration, request.TaskId,
                    new(request.ProviderId, request.Execution.Model, request.Execution.ReasoningEffort?.Id),
                    request.SpendingAuthorisation, request.Budget, request.Estimate, clock.GetUtcNow()));
            if (!CurrentCreditAuthority()) return run.Stop(BudgetDenied, UsageCreditEnforcementUnavailable);
            if (needsQuota && !capabilities.SupportsSubscriptionQuota)
                return run.Stop(RuntimeEvidenceUnavailable, QuotaDiscoveryUnavailable);
            if (policy.Outcome == ExecutionPolicyOutcome.ApprovalRequired)
                return run.Stop(ApprovalRequired, CoordinationReason.ExecutionPolicy,
                    needsQuota ? EvidenceRequired : initial.Outcome == BudgetOutcome.Deferred ? Rejected : Passed);
            if (initial.Outcome == BudgetOutcome.Deferred)
                return run.Stop(BudgetDeferred, CoordinationReason.BudgetPolicy);

            if (request.Acceptance.RequirePostExecutionQuota && !capabilities.SupportsSubscriptionQuota)
                return run.Stop(RuntimeEvidenceUnavailable, PostExecutionQuotaUnavailable);
            if (request.ValidateModelAndReasoningEffort && !capabilities.SupportsModelCatalogue)
                return run.Stop(RuntimeEvidenceUnavailable, ModelCatalogueUnavailable);

            run.Next(ProviderAcquisition, needsQuota ? EvidenceRequired : Passed);
            token.ThrowIfCancellationRequested();
            // Even a factory that blocks before returning its task cannot block the coordinator's wait.
            if (checkDispatch is not null && !await checkDispatch(token).ConfigureAwait(false))
                return run.Stop(CoordinatedExecutionOutcome.ExecutionPolicyDenied, CoordinationReason.ExecutionPolicy);
            if (checkOperationalDispatch?.Invoke() == false)
                return run.Stop(CoordinatedExecutionOutcome.ExecutionPolicyDenied, CoordinationReason.ExecutionPolicy);
            var provider = await Task.Run(() => Start(ct =>
            {
                if (checkOperationalDispatch?.Invoke() == false) throw new OperationalDispatchStoppedException();
                return registry.AcquireAsync(request.ProviderId, ct, cancelFactoryOnWithdrawal: handoff is not null);
            }, token), token).WaitAsync(token).ConfigureAwait(false);
            var useBoundExecution = requiresBinding ||
                (provider is IAgentExecution && request.Execution.Mode == ExecutionMode.PureInference);
            var actualCapabilities = await RunProviderOperationAsync(
                _ => Task.FromResult(provider.Capabilities), token).ConfigureAwait(false);
            if (!capabilities.Matches(actualCapabilities) || provider is not IExecutionProvider executor ||
                (monetary && provider is not IMonetaryBoundExecution) || (usesCredits && provider is not IUsageCreditBoundExecution) ||
                (useBoundExecution && (capabilities.PolicyBoundExecution != CapabilitySupport.Supported ||
                    provider is not IPolicyBoundExecution)))
                return run.Stop(CapabilityIncompatible, ProviderCapabilityMismatch);

            run.Next(RuntimeHealthDiscovery);
            if (provider is not IProviderHealthCheck health)
                return run.Stop(RuntimeEvidenceUnavailable, HealthUnavailable);
            var healthResult = await RunProviderOperationAsync(ct => Start(health.CheckHealthAsync, ct), token).ConfigureAwait(false);
            if (healthResult?.Status != ProviderHealthStatus.Healthy)
                return run.Stop(ProviderUnavailable, ProviderUnhealthy);

            if (request.ValidateModelAndReasoningEffort)
            {
                run.Next(RuntimeModelValidation);
                if (provider is not IModelCatalogue catalogue)
                    return run.Stop(RuntimeEvidenceUnavailable, ModelCatalogueUnavailable);
                var models = await RunProviderOperationAsync(
                    ct => Start(inner => catalogue.ListModelsAsync(cancellationToken: inner), ct), token).ConfigureAwait(false);
                if (models is null)
                    return run.Stop(RuntimeEvidenceUnavailable, ModelCatalogueUnavailable);
                if (!models.Any(model => !model.Hidden && model.Model == request.Execution.Model &&
                    model.SupportedReasoningEfforts.Any(option => option.Effort == request.Execution.ReasoningEffort)))
                    return run.Stop(CapabilityIncompatible, ModelOrReasoningEffortUnsupported);
            }

            run.Next(RuntimeQuotaDiscovery);
            SubscriptionQuotaEvidence? evidence = null;
            if (needsQuota)
            {
                if (provider is not IQuotaDiscovery quota)
                    return run.Stop(RuntimeEvidenceUnavailable, QuotaDiscoveryUnavailable);
                var snapshot = await RunProviderOperationAsync(ct => Start(quota.ReadQuotaAsync, ct), token).ConfigureAwait(false);
                run.Before = snapshot;
                if (snapshot?.ObservedAt is not { } observedAt)
                    return run.Stop(RuntimeEvidenceUnavailable, QuotaDiscoveryUnavailable);
                run.QuotaObservedAt = observedAt;
                evidence = new(snapshot, observedAt);
            }

            run.Next(FinalBudgetEvaluation, needsQuota ? Passed : Skipped);
            token.ThrowIfCancellationRequested();
            run.FinalEvaluatedAt = clock.GetUtcNow();
            var final = BudgetPolicyEngine.Evaluate(budget with
            {
                EvaluationTime = run.FinalEvaluatedAt.Value, SubscriptionQuota = evidence
            });
            run.Final = final;
            if (final.Outcome != BudgetOutcome.Allowed)
                return run.Stop(FinalBudgetOutcome(final), CoordinationReason.BudgetPolicy);

            run.Next(ExecutionDispatch);
            token.ThrowIfCancellationRequested();
            if (run.Elapsed >= request.CoordinationTimeout)
                return run.Stop(CoordinatedExecutionOutcome.TimedOut, CoordinationDeadlineExceeded);
            if (durable is not null && !await durable.StartAsync(run.Evidence, token).ConfigureAwait(false))
                return run.Stop(CoordinatedExecutionOutcome.PersistenceUnavailable, durable.FailureReason);
            token.ThrowIfCancellationRequested();
            if (checkDispatch is not null && !await checkDispatch(token).ConfigureAwait(false))
                return run.Stop(CoordinatedExecutionOutcome.ExecutionPolicyDenied, CoordinationReason.ExecutionPolicy);
            if (!CurrentMonetaryAuthority()) return run.Stop(BudgetDenied, MonetaryEnforcementUnavailable);
            if (!CurrentCreditAuthority()) return run.Stop(BudgetDenied, UsageCreditEnforcementUnavailable);
            var executionLimit = ExecutionLimit(request);
            executionDeadline = executionLimit is { } limit ? new(limit, clock) : null;
            using var execution = CancellationTokenSource.CreateLinkedTokenSource(
                token, executionDeadline?.Token ?? CancellationToken.None);
            var executionToken = execution.Token;
            var effective = requirements with { RequiredAccess = policy.EffectiveAccess! };
            var adapterRequest = request.Execution with { ProviderHandoff = handoff };
            var result = await RunProviderOperationAsync(operationToken => Start(async ct =>
            {
                executionToken.ThrowIfCancellationRequested();
                ct.ThrowIfCancellationRequested();
                if (checkOperationalDispatch?.Invoke() == false) throw new OperationalDispatchStoppedException();
                if (!CurrentMonetaryAuthority()) throw new FinancialAuthorityExpiredException(MonetaryEnforcementUnavailable);
                if (!CurrentCreditAuthority()) throw new FinancialAuthorityExpiredException(UsageCreditEnforcementUnavailable);
                if (!run.TryStartAttempt()) throw new OperationCanceledException(ct);
                using var inference = EngineTrace.Start(EngineOperation.Inference, dispatch: request.PersistenceExecutionId);
                inference?.SetTag("confluxor.provider", request.ProviderId);
                Task<ExecutionResult> invocation;
                if (monetary)
                    invocation = ((IMonetaryBoundExecution)provider).ExecuteWithMonetaryLimitAsync(adapterRequest, effective,
                        request.Tier, reservation!, ct);
                else if (usesCredits)
                    invocation = ((IUsageCreditBoundExecution)provider).ExecuteWithCreditLimitAsync(adapterRequest, effective,
                        request.Tier, creditLimit!, ct);
                else
                    invocation = useBoundExecution
                        ? ((IPolicyBoundExecution)provider).ExecuteAsync(adapterRequest, effective, request.Tier, ct)
                        : executor.ExecuteAsync(adapterRequest, ct);
                var receipt = await invocation.ConfigureAwait(false);
                inference?.SetTag("confluxor.provider.status", receipt.Status);
                if (receipt.Usage?.OutputTokens is >= 0 and var output)
                    inference?.SetTag("confluxor.output.tokens", output);
                return receipt;
            }, operationToken), executionToken, request.ObserveLateResponse).ConfigureAwait(false);

            run.Next(ResultValidation);
            var observed = ExecutionResultValidation.Observed(result);
            var actual = monetary ? MonetaryExecutionPolicy.Attributed(result, reservation!) : null;
            if (actual is not null)
                observed = capabilities.Funding == ExecutionFunding.MeteredMonetary
                    ? observed with { MeteredSpend = actual } : observed with { PrepaidCreditDebit = actual };
            if (usesCredits)
                observed = observed with { AdditionalUsageCredits = SubscriptionCreditExecutionPolicy.Attributed(result, creditLimit!) };
            var overrun = ExecutionResultValidation.HasResourceOverrun(request, capabilities, observed) ||
                (actual is not null && actual.Amount > reservation!.Authorisation.Maximum.Amount);
            var (outcomeAfterResult, reasonAfterResult) = ExecutionResultValidation.Validate(request, capabilities, result, overrun);
            if (outcomeAfterResult == Succeeded && monetary && actual is null)
                (outcomeAfterResult, reasonAfterResult) = (ResultValidationFailed, MonetaryReceiptUnavailable);
            if (outcomeAfterResult == Succeeded && usesCredits && observed.AdditionalUsageCredits is null)
                (outcomeAfterResult, reasonAfterResult) = (ResultValidationFailed, UsageCreditReceiptUnavailable);
            var validationPassed = outcomeAfterResult == Succeeded;
            run.Next(ResourceAccounting, validationPassed ? Passed : Rejected, validationPassed ? null : reasonAfterResult);
            run.Account(result, observed, overrun, request.Acceptance.ExpectedTrimmedResponse);
            var interruption = Interruption(cancellationToken, deadline, executionDeadline);
            if (outcomeAfterResult is not (CoordinatedExecutionOutcome.Cancelled or CoordinatedExecutionOutcome.TimedOut))
            {
                if (interruption is { } stopped)
                    return run.Stop(stopped.Outcome, stopped.Reason, Passed);
                if (run.Elapsed >= request.CoordinationTimeout)
                    return run.Stop(CoordinatedExecutionOutcome.TimedOut, CoordinationDeadlineExceeded, Passed);
            }
            executionDeadline?.Dispose();
            executionDeadline = null;
            if (request.Acceptance.RequirePostExecutionQuota && result is not null &&
                outcomeAfterResult is not (CoordinatedExecutionOutcome.Cancelled or CoordinatedExecutionOutcome.TimedOut))
            {
                run.Next(PostExecutionQuotaDiscovery);
                var postReadStartedAt = clock.GetUtcNow();
                QuotaSnapshot? after = null;
                try
                {
                    if (provider is IQuotaDiscovery postQuota)
                        after = await RunProviderOperationAsync(ct => Start(postQuota.ReadQuotaAsync, ct), token).ConfigureAwait(false);
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    // Preserve the execution result while reporting a failed observation.
                }

                token.ThrowIfCancellationRequested();
                var evaluatedAt = clock.GetUtcNow();
                if (run.Elapsed >= request.CoordinationTimeout)
                    return run.Stop(CoordinatedExecutionOutcome.TimedOut, CoordinationDeadlineExceeded);
                if (after?.RateLimits?.Primary is null || after.ObservedAt is not { } postObservedAt ||
                    postObservedAt < postReadStartedAt || postObservedAt > evaluatedAt ||
                    evaluatedAt - postObservedAt > request.Budget.MaximumQuotaAge ||
                    after.Observation?.FromCache == true)
                {
                    return run.Stop(
                        validationPassed ? ResultValidationFailed : outcomeAfterResult,
                        validationPassed ? PostExecutionQuotaUnavailable : reasonAfterResult,
                        Rejected, PostExecutionQuotaUnavailable);
                }
                run.After = after;
            }
            return run.Stop(outcomeAfterResult, reasonAfterResult, Passed);
        }
        catch (Exception error)
        {
            run.CloseAttempt();
            if (Interruption(cancellationToken, deadline, executionDeadline) is { } stopped)
                return run.Stop(stopped.Outcome, stopped.Reason);
            if (error is FinancialAuthorityExpiredException expired) return run.Stop(BudgetDenied, expired.Reason);
            if (error is OperationalDispatchStoppedException or ProviderHandoffDeniedException)
                return run.Stop(CoordinatedExecutionOutcome.ExecutionPolicyDenied, CoordinationReason.ExecutionPolicy);
            if (error is TimeoutException)
                return run.Stop(CoordinatedExecutionOutcome.TimedOut, ProviderOperationTimedOut);
            if (error is OperationCanceledException && run.Stage == ExecutionDispatch)
                return run.Stop(CoordinatedExecutionOutcome.Cancelled, ProviderCancelled);
            return run.Stage switch
            {
                StaticProviderDiscovery => run.Stop(ProviderUnavailable, RegistryUnavailable),
                RuntimeHealthDiscovery => run.Stop(ProviderUnavailable, ProviderUnhealthy),
                RuntimeModelValidation => run.Stop(RuntimeEvidenceUnavailable, ModelCatalogueUnavailable),
                RuntimeQuotaDiscovery => run.Stop(RuntimeEvidenceUnavailable, QuotaDiscoveryUnavailable),
                ExecutionDispatch => run.Stop(ExecutionFailed, ProviderExecutionException),
                ResultValidation or ResourceAccounting => run.Stop(ResultValidationFailed, InvalidProviderResult),
                _ => run.Stop(ProviderUnavailable, ProviderAcquisitionFailed)
            };
        }
        finally
        {
            executionDeadline?.Dispose();
        }
    }

    private sealed class OperationalDispatchStoppedException : Exception;

    private async Task<T> RunProviderOperationAsync<T>(Func<CancellationToken, Task<T>> operation,
        CancellationToken token, Func<T, Task>? observeLate = null)
    {
        var borrowed = registry.RunBorrowedAsync(async () =>
        {
            // Propagate the signal asynchronously so provider cancellation callbacks cannot block the coordinator.
            using var providerCancellation = new CancellationTokenSource();
            Task? cancellation = null;
            var signal = token.UnsafeRegister(_ => cancellation = providerCancellation.CancelAsync(), null);
            try
            {
                token.ThrowIfCancellationRequested();
                return await operation(providerCancellation.Token).ConfigureAwait(false);
            }
            finally
            {
                await signal.DisposeAsync().ConfigureAwait(false);
                if (cancellation is not null)
                    await cancellation.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }, token);
        try { return await borrowed.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (borrowed.IsCompletedSuccessfully)
        {
            // Preserve a response already received at the cancellation boundary.
            return await borrowed.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (observeLate is not null)
        {
            // The original request ends here. Only trusted observation continues.
            _ = ObserveLateAsync();
            throw;
        }

        async Task ObserveLateAsync()
        {
            try { await observeLate!(await borrowed.ConfigureAwait(false)).ConfigureAwait(false); }
            catch (Exception error)
            {
                using var trace = EngineTrace.Start(EngineOperation.Recovery);
                trace?.SetTag("confluxor.recovery.error", error.GetType().Name);
            }
        }
    }

    private static CoordinatedExecutionOutcome FinalBudgetOutcome(BudgetEvaluationResult decision) =>
        decision.Outcome == BudgetOutcome.Deferred ? BudgetDeferred :
        decision.Reason is BudgetReasonCode.QuotaUnavailable or BudgetReasonCode.QuotaStale or
            BudgetReasonCode.QuotaInvalid or BudgetReasonCode.QuotaContradictory or
            BudgetReasonCode.UsageCreditCapacityUnavailable ? RuntimeEvidenceUnavailable : BudgetDenied;

    private static TimeSpan? ExecutionLimit(CoordinatedExecutionRequest request)
    {
        var limit = request.Execution.Timeout;
        // The total coordination deadline already bounds any duration greater than its timer range.
        if (request.Budget.MaximumDuration is { } budget && budget < request.CoordinationTimeout &&
            (limit is null || budget < limit))
            limit = budget;
        return limit;
    }

    private static (CoordinatedExecutionOutcome Outcome, CoordinationReason Reason)? Interruption(
        CancellationToken caller, CancellationTokenSource deadline, CancellationTokenSource? executionDeadline)
    {
        if (caller.IsCancellationRequested)
            return (CoordinatedExecutionOutcome.Cancelled, CallerCancelled);
        if (deadline.IsCancellationRequested)
            return (CoordinatedExecutionOutcome.TimedOut, CoordinationDeadlineExceeded);
        if (executionDeadline?.IsCancellationRequested == true)
            return (CoordinatedExecutionOutcome.TimedOut, ExecutionDeadlineExceeded);
        return null;
    }

    private static bool Valid(CoordinatedExecutionRequest? request) =>
        request is { Execution: { } execution, Requirements: { RequiredAccess: not null, Enforcement: not null },
            ExecutionAuthorisation: not null, Acceptance: not null, Budget: not null, SpendingAuthorisation: not null, Estimate: not null }
        && !string.IsNullOrWhiteSpace(request.ProviderId) && !string.IsNullOrWhiteSpace(request.TaskId)
        && (request.ProjectId is null || !string.IsNullOrWhiteSpace(request.ProjectId))
        && !string.IsNullOrWhiteSpace(execution.Prompt) && !string.IsNullOrWhiteSpace(execution.Model)
        && Enum.IsDefined(execution.Mode) && execution.Mode == request.Requirements.Mode
        && (execution.Mode == ExecutionMode.PureInference || (execution.ReasoningEffort is not null &&
            !string.IsNullOrWhiteSpace(execution.WorkingDirectory) && execution.Sandbox is not null))
        && (execution.WorkingDirectory is null || !string.IsNullOrWhiteSpace(execution.WorkingDirectory))
        && (!request.ValidateModelAndReasoningEffort || execution.ReasoningEffort is not null)
        && (execution.Sandbox is null || (Enum.IsDefined(execution.Sandbox.Value) &&
            (request.Requirements.Enforcement.Sandbox is null || request.Requirements.Enforcement.Sandbox == execution.Sandbox)))
        && (execution.Timeout is null || ValidTimeout(execution.Timeout.Value))
        && request.Estimate.Attempts is null or 1
        && ValidTimeout(request.CoordinationTimeout);

    private sealed class FinancialAuthorityExpiredException(CoordinationReason reason) : Exception
    {
        public CoordinationReason Reason { get; } = reason;
    }

    private static bool ValidTimeout(TimeSpan timeout) => timeout > TimeSpan.Zero && timeout <= MaximumTimeout;

    private static CoordinatedQuotaEvidence? Summarize(QuotaSnapshot? snapshot)
    {
        if (snapshot?.RateLimits is not { } main || snapshot.RateLimitsByLimitId is null)
            return null;

        var buckets = snapshot.RateLimitsByLimitId.Values.Prepend(main).OfType<RateLimitBucket>()
            .Select(bucket => new QuotaBucketEvidence(bucket.Primary, bucket.Secondary, bucket.SpendControlReached,
                bucket.IndividualLimit?.RemainingPercent, bucket.IndividualLimit?.ResetsAt));
        return new(snapshot.OrdinaryUsageAllowed, [.. buckets], snapshot.ObservedAt, snapshot.Observation);
    }

    private static decimal? CreditDelta(QuotaSnapshot? before, QuotaSnapshot? after)
    {
        if (before?.RateLimits?.Credits is not { Unlimited: false, Amount: { } start } ||
            after?.RateLimits?.Credits is not { Unlimited: false, Amount: { } end })
            return null;

        try
        {
            return end - start;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private sealed class Run(TimeProvider clock)
    {
        private readonly long started = clock.GetTimestamp();
        private readonly ImmutableArray<ExecutionStageEvidence>.Builder stages = ImmutableArray.CreateBuilder<ExecutionStageEvidence>();
        private ObservedExecutionResources consumption = new();
        private ExecutionResult? providerResult;
        private bool resourceOverrun;
        private int attempt;

        internal ExecutionStage Stage { get; private set; }
        internal ExecutionPolicyResult? Policy { get; set; }
        internal BudgetEvaluationResult? Initial { get; set; }
        internal BudgetEvaluationResult? Final { get; set; }
        internal QuotaSnapshot? Before { get; set; }
        internal QuotaSnapshot? After { get; set; }
        internal bool? ExpectedResponseMatched { get; private set; }
        internal DateTimeOffset? QuotaObservedAt { get; set; }
        internal DateTimeOffset? InitialEvaluatedAt { get; set; }
        internal DateTimeOffset? FinalEvaluatedAt { get; set; }
        internal TimeSpan Elapsed => clock.GetElapsedTime(started);
        internal ImmutableArray<ExecutionStageEvidence> Evidence => stages.ToImmutable();
        internal bool AttemptInvoked => Volatile.Read(ref attempt) == 1;

        internal bool TryStartAttempt() => Interlocked.CompareExchange(ref attempt, 1, 0) == 0;
        internal void CloseAttempt() => Interlocked.CompareExchange(ref attempt, -1, 0);

        internal void Next(ExecutionStage next, ExecutionStageOutcome outcome = Passed, CoordinationReason? reason = null)
        {
            stages.Add(new(Stage, outcome, clock.GetUtcNow(), reason));
            Stage = next;
        }

        internal void Account(ExecutionResult? result, ObservedExecutionResources observed, bool overrun, string? expected)
        {
            providerResult = result;
            consumption = observed;
            resourceOverrun = overrun;
            if (expected is not null && result?.FinalResponse is not null)
                ExpectedResponseMatched = ExecutionResultValidation.ResponseMatches(result, expected);
        }

        internal CoordinatedExecutionResult Stop(CoordinatedExecutionOutcome outcome, CoordinationReason reason,
            ExecutionStageOutcome? stageOutcome = null, CoordinationReason? stageReason = null)
        {
            var terminal = outcome switch
            {
                Succeeded => Passed,
                CoordinatedExecutionOutcome.Cancelled => ExecutionStageOutcome.Cancelled,
                CoordinatedExecutionOutcome.TimedOut => ExecutionStageOutcome.TimedOut,
                _ => Rejected
            };
            Next(Completion, stageOutcome ?? terminal, stageOutcome == Passed ? null : stageReason ?? reason);
            stages.Add(new(Completion, terminal, clock.GetUtcNow(), reason));
            return new(outcome, reason, stages.ToImmutable(), Elapsed,
                consumption with { Attempts = Volatile.Read(ref attempt) == 1 ? 1 : 0 })
            {
                PolicyOutcome = Policy?.Outcome, PolicyReason = Policy?.Reason, InitialBudget = Initial, FinalBudget = Final,
                InitialBudgetEvaluatedAt = InitialEvaluatedAt, FinalBudgetEvaluatedAt = FinalEvaluatedAt,
                QuotaObservedAt = QuotaObservedAt, QuotaBefore = Summarize(Before), QuotaAfter = Summarize(After),
                UsageCreditBalanceDelta = CreditDelta(Before, After), ExpectedResponseMatched = ExpectedResponseMatched,
                ProviderStatus = providerResult is { } report && Enum.IsDefined(report.Status) ? report.Status : null,
                OutputLimitExceeded = providerResult is { OutputLimitExceeded: true, Status: ExecutionStatus.InvalidOutput or ExecutionStatus.PartialOutput },
                UnavailableAdapter = providerResult?.UnavailableAdapter,
                ProviderExitCode = providerResult?.ExitCode,
                ToolActivity = ExecutionResultValidation.ValidTelemetry(providerResult?.ToolActivity) ? providerResult?.ToolActivity : null,
                ObservedResourceLimitExceeded = resourceOverrun,
                FinalResponse = outcome == Succeeded ? providerResult?.FinalResponse : null
            };
        }
    }
}
