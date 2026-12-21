using Confluxor.Core.Observability;
using System.Collections.Immutable;
using Confluxor.Core.Persistence;
using Confluxor.Core.Workflows;

namespace Confluxor.Core.Scheduling;

/// <summary>Trusted composition resolves an exact immutable work version and fresh caller authority.</summary>
public interface IScheduledExecutionResolver
{
    Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, CancellationToken cancellationToken);
}

/// <summary>Opt-in governed work resolver. Supplies trusted prerequisites and a durable checkpoint.</summary>
public interface IGovernedScheduledExecutionResolver : IScheduledExecutionResolver
{
    Task<ScheduledStepInputs> ResolveInputsAsync(ScheduledWork work, ClarificationEvent? checkpoint,
        CancellationToken cancellationToken);
    Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, ScheduledStepInputs inputs,
        CancellationToken cancellationToken);
}

public sealed record ScheduledExecutionResult(SchedulingResult Scheduling, CoordinatedExecutionResult? Execution = null);

/// <summary>
/// Executes at most one attempt after a newly acknowledged lease and dispatch intent. Replayed or
/// unconfirmed writes never authorize invocation. The existing coordinator retains all policy gates,
/// including independently enforced monetary limits. Resolution must not invoke a provider or spend resources.
/// </summary>
public sealed class ScheduledExecution(
    DurableScheduling scheduling, IOrchestrationPersistence persistence, ProviderRegistry registry,
    IScheduledExecutionResolver resolver, TimeProvider timeProvider, EngineeringOperationalControls? controls = null,
    Func<Guid, CoordinatedExecutionResult, CancellationToken, Task>? stageOutput = null,
    Func<CoordinatedExecutionResult, bool>? acceptsOutput = null, Func<bool>? hasCurrentIdentity = null)
{
    private readonly DurableScheduling scheduling = scheduling ?? throw new ArgumentNullException(nameof(scheduling));
    private readonly ExecutionCoordinator coordinator = new(registry, timeProvider,
        persistence ?? throw new ArgumentNullException(nameof(persistence)));
    private readonly TimeProvider clock = timeProvider;
    private readonly ProviderRegistry registry = registry ?? throw new ArgumentNullException(nameof(registry));
    private readonly IScheduledExecutionResolver resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));

    internal EngineeringIntentExecution? EngineeringIntent { get; init; }
    internal Func<CancellationToken, Task<bool>>? CheckSourceAuthority { get; init; }
    internal Func<bool>? InvocationCurrent { get; init; }

    public async Task<ScheduledExecutionResult> RunNextAsync(string worker, TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        await scheduling.RecoverAsync(cancellationToken).ConfigureAwait(false);
        var eligible = await scheduling.EligibleAsync(1, cancellationToken).ConfigureAwait(false);
        return eligible.IsEmpty ? new(new(SchedulingStatus.NoEligibleWork)) :
            await RunAsync(eligible[0].Work.Id, worker, leaseDuration, cancellationToken).ConfigureAwait(false);
    }

    public Task<ScheduledExecutionResult> RunAsync(Guid jobId, string worker, TimeSpan leaseDuration,
        CancellationToken cancellationToken = default) => RunAttemptAsync(jobId, worker, leaseDuration, null, cancellationToken);

    public Task<ScheduledExecutionResult> RunPersonalQualificationAsync(PersonalProviderQualification qualification,
        string worker, TimeSpan leaseDuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(qualification);
        if (hasCurrentIdentity is null || EngineeringIntent is not null)
            return Task.FromResult(new ScheduledExecutionResult(new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied)));
        return RunAttemptAsync(qualification.Operation, worker, leaseDuration, qualification, cancellationToken);
    }

    private async Task<ScheduledExecutionResult> RunAttemptAsync(Guid jobId, string worker, TimeSpan leaseDuration,
        PersonalProviderQualification? qualification, CancellationToken cancellationToken)
    {
        if (hasCurrentIdentity?.Invoke() == false)
            return new(new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied));
        if (controls is not null)
        {
            var pending = (await scheduling.ReadCheckpointAsync(jobId, 0, cancellationToken).ConfigureAwait(false)).Job;
            if (!controls.DispatchEnabled || pending is not null && !controls.MayDispatch(pending.Work.ProviderId))
                return new(new(SchedulingStatus.Denied, SchedulingReason.PolicyDeferred));
        }
        var acquired = qualification is null
            ? await scheduling.AcquireAsync(jobId, worker, Guid.NewGuid(), leaseDuration, EngineeringIntent, cancellationToken).ConfigureAwait(false)
            : await scheduling.AcquirePersonalQualificationAsync(qualification, worker, Guid.NewGuid(), leaseDuration,
                CurrentQualification, cancellationToken).ConfigureAwait(false);
        if (acquired.Status != SchedulingStatus.Applied) return new(acquired);
        var job = acquired.Job!;
        // A failed resolver leaves an undispatched lease recoverable after its deadline.
        ScheduledStepInputs? inputs = null;
        var memberHold = false;
        if (job.Governed)
        {
            var context = await scheduling.ReadCheckpointAsync(jobId, job.Claims, cancellationToken).ConfigureAwait(false);
            memberHold = context.Reservations.Any(r => r.Resource == SchedulingTransaction.MemberAllowanceUsd);
            var checkpoint = context.Current;
            if (resolver is not IGovernedScheduledExecutionResolver governed)
                return await RefusePreparationAsync(SchedulingReason.None, CoordinationReason.PolicyBindingUnsupported,
                    checkpoint?.Inputs).ConfigureAwait(false);
            if (checkpoint?.Inputs is { EngineeringPolicyDigest: not null, Definition.Mode: WorkflowMode.Build } &&
                (EngineeringIntent is null || checkpoint.Inputs.EngineeringIntent != EngineeringIntent))
                return await RefusePreparationAsync(SchedulingReason.None, CoordinationReason.ExecutionModeUnsupported,
                    checkpoint.Inputs).ConfigureAwait(false);
            inputs = await governed.ResolveInputsAsync(job.Work, checkpoint, cancellationToken).ConfigureAwait(false);
            if (checkpoint is not null && checkpoint.Inputs.Authority.Scope == inputs.Authority.Scope)
                inputs = SchedulingTransaction.CurrentInputs(checkpoint, inputs);
            var check = await scheduling.CheckPrerequisitesAsync(job, inputs, Workflows.WorkflowBoundary.Dispatch,
                cancellationToken).ConfigureAwait(false);
            if (check.Status == SchedulingStatus.Denied)
            {
                var deferred = await scheduling.DeferAsync(job.Lease!, null, cancellationToken).ConfigureAwait(false);
                return new(deferred with { Reason = check.Reason });
            }
            if (check.Status != SchedulingStatus.Applied) return new(check);
        }
        var request = inputs is null
            ? await resolver.ResolveAsync(job.Work, cancellationToken).ConfigureAwait(false)
            : await ((IGovernedScheduledExecutionResolver)resolver).ResolveAsync(job.Work, inputs, cancellationToken).ConfigureAwait(false);
        if (request is null || !Matches(job.Work, request) ||
            qualification is not null && !MatchesQualification(qualification, job.Work, request))
            return await RefusePreparationAsync(request is null ? SchedulingReason.WorkUnavailable : SchedulingReason.PolicyDenied,
                request is null ? CoordinationReason.ProviderAcquisitionFailed : CoordinationReason.InvalidRequest, inputs).ConfigureAwait(false);
        // Keep a settlement margin inside the lease.
        if (request.CoordinationTimeout <= TimeSpan.Zero || request.CoordinationTimeout + TimeSpan.FromSeconds(PersonalBuildTechnicalBounds.SettlementMarginSeconds) > leaseDuration)
            return await RefusePreparationAsync(SchedulingReason.PolicyDenied, CoordinationReason.ExecutionDurationExhausted, inputs)
                .ConfigureAwait(false);
        if (controls?.MayDispatch(job.Work.ProviderId) == false)
            return await RefusePreparationAsync(SchedulingReason.PolicyDeferred, CoordinationReason.ProviderDisabled, inputs)
                .ConfigureAwait(false);
        if (inputs is not null && request.Execution.ContextReceipt is { } contextReceipt)
        {
            var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(request.Execution.Prompt));
            inputs = inputs with { ContextReceipt = contextReceipt with { PromptSha256 = Convert.ToHexString(digest) } };
        }
        var dispatchId = Guid.NewGuid();
        MonetaryInvocationLimit? reserved = null;
        if (request.SpendingAuthorisation.MonetaryRoute is { } grant)
        {
            var registration = registry.FindRegistration(job.Work.ProviderId);
            if (registration?.MonetaryEvidence is not { } proof || !memberHold ||
                !MonetaryExecutionPolicy.HasReservedScope(grant, job.Work, inputs) ||
                !MonetaryExecutionPolicy.Allowed(registration, request.TaskId,
                    new(request.ProviderId, request.Execution.Model, request.Execution.ReasoningEffort?.Id),
                    request.SpendingAuthorisation, request.Estimate, clock.GetUtcNow()))
                return await RefusePreparationAsync(SchedulingReason.PolicyDenied, CoordinationReason.MonetaryEnforcementUnavailable, inputs)
                    .ConfigureAwait(false);
            // Successful Acquire reserved every global/provider currency limit and the member hold
            // atomically. The dispatch acknowledgement and current authority check fence their use.
            reserved = new(dispatchId, grant, proof.EvidenceDigest);
        }
        UsageCreditInvocationLimit? creditLimit = null;
        if (request.SpendingAuthorisation.UsageCreditRoute is { } creditGrant)
        {
            var registration = registry.FindRegistration(job.Work.ProviderId);
            var context = await scheduling.ReadCheckpointAsync(jobId, job.Claims, cancellationToken).ConfigureAwait(false);
            var creditAccounts = context.Reservations.Where(r => r.Resource == new ResourceKey(ResourceKind.UsageCredits) &&
                (r.Scope == CapacityScope.Global || r.Scope == CapacityScope.Provider && r.ScopeId == job.Work.ProviderId) &&
                r.Held >= creditGrant.MaximumCredits);
            if (registration?.UsageCreditEvidence is not { } proof || !memberHold ||
                creditAccounts.Select(a => a.Scope).Distinct().Count() != 2 ||
                !SubscriptionCreditExecutionPolicy.HasReservedScope(creditGrant, job.Work, inputs) ||
                !SubscriptionCreditExecutionPolicy.Allowed(registration, request.TaskId,
                    new(request.ProviderId, request.Execution.Model, request.Execution.ReasoningEffort?.Id),
                    request.SpendingAuthorisation, request.Budget, request.Estimate, clock.GetUtcNow()))
                return await RefusePreparationAsync(SchedulingReason.PolicyDenied, CoordinationReason.UsageCreditEnforcementUnavailable, inputs)
                    .ConfigureAwait(false);
            creditLimit = new(dispatchId, creditGrant, proof.EvidenceDigest);
        }
        if (!MayInvoke(starting: true))
            return await RefusePreparationAsync(SchedulingReason.PolicyDeferred, CoordinationReason.ExecutionPolicy, inputs)
                .ConfigureAwait(false);
        var providerRegistration = registry.FindRegistration(job.Work.ProviderId);
        var recoveryAuthority = providerRegistration?.OutcomeAuthority;
        var requiredQualification = providerRegistration?.CommittedDispatchQualification;
        var bindingQualification = requiredQualification ?? recoveryAuthority?.Qualification;
        // Use the recorded membership revision rather than a resolver-supplied stamp.
        // A distinct durable dispatch identity is created per admitted attempt.
        ScheduledProviderScope? scope = memberHold && inputs?.MembershipRevision is not null &&
            Guid.TryParseExact(inputs.Authority.Scope.Workspace, "D", out var workspace)
            ? new(dispatchId, workspace, inputs.Authority.Requester, jobId, job.Work.TaskId, job.Work.WorkVersion) : null;
        if (requiredQualification is not null &&
            (scope is null || scope.Workspace == Guid.Empty || scope.Member == Guid.Empty ||
                inputs?.ContextReceipt?.PromptSha256 is not { Length: 64 }))
            return await RefusePreparationAsync(SchedulingReason.PolicyDenied, CoordinationReason.ExecutionPolicy, inputs)
                .ConfigureAwait(false);

        // A generated Build stage carries no intent binding of its own. Its parent's current checkpoint, the
        // one the commit point checks, says whether the run was admitted on the stable Build route.
        string? admittedStableRoute = null;
        if (inputs?.BuildAttempt is not null &&
            SchedulingTransaction.TryGeneratedStage(job.Work.WorkReference, out var stageParent, out _, out _))
            admittedStableRoute = (await scheduling.ReadCheckpointAsync(stageParent, 0, cancellationToken).ConfigureAwait(false))
                .Current?.Inputs.EngineeringIntent?.StableRouteVersion;
        var proposedBinding = bindingQualification is not null && inputs is not null &&
            Guid.TryParseExact(inputs.Authority.Scope.Workspace, "D", out var bindingWorkspace)
            ? new ProviderDispatchBinding(bindingWorkspace, inputs.Authority.Requester, jobId, dispatchId,
                job.Lease!.Epoch, job.Work.ProviderId, request.Execution.Model, job.Work.Funding,
                bindingQualification, reserved?.EvidenceDigest ?? creditLimit?.EvidenceDigest, job.Work.WorkVersion, "")
                {
                    PersonalProviderManagedSubscription = providerRegistration?.PersonalProviderManagedSubscription == true,
                    CredentialGeneration = inputs.BuildAttempt is null ? null : providerRegistration?.CredentialGeneration,
                    // Only an intent admitted on the stable Build route carries that route. An exact-route
                    // intent stays bound to its qualification epoch, and the sender authority requires the
                    // binding to equal the parent's StableRouteVersion, including when both are absent.
                    StableBuildRoute = inputs.BuildAttempt is null || admittedStableRoute is null
                        ? null : providerRegistration?.StableBuildRoute
                }
            : null;
        var dispatch = inputs is null
            ? await scheduling.DispatchAsync(job.Lease!, dispatchId, cancellationToken).ConfigureAwait(false)
            : await scheduling.ApplyAsync(new SchedulingMutation.GovernedDispatch(job, dispatchId, inputs)
                {
                    Provider = proposedBinding,
                    RetainsEngineeringOutput = recoveryAuthority is IProviderRetainedEngineeringOutputAuthority
                }, cancellationToken).ConfigureAwait(false);
        if (dispatch.Status != SchedulingStatus.Applied) return new(dispatch);
        var committedBinding = proposedBinding is null ? null :
            (await scheduling.ReadCheckpointAsync(jobId, job.Lease!.Epoch, cancellationToken).ConfigureAwait(false))
                .Current?.ProviderDispatch;
        if (proposedBinding is not null &&
            (committedBinding?.ReservationDigest is not { Length: 64 } reservation || !reservation.All(char.IsAsciiHexDigit) ||
             (committedBinding with { ReservationDigest = "" }) != proposedBinding))
            return new(new(SchedulingStatus.Conflict, SchedulingReason.StaleLease));
        CoordinatedExecutionResult result;
        using (var invocation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        using (var finished = new CancellationTokenSource())
        {
            var watcher = inputs?.MembershipRevision is null ? Task.CompletedTask : WatchAuthorityAsync(invocation, finished.Token);
            try
            {
                result = await coordinator.ExecuteAsync(
                    request with { PersistenceExecutionId = dispatchId, Execution = request.Execution with { ScheduledScope = scope, DurableProviderDispatch = committedBinding },
                        StepInputs = inputs ?? request.StepInputs, ReservedMonetaryInvocation = reserved, ReservedCreditInvocation = creditLimit,
                        ObserveLateResponse = committedBinding is null || recoveryAuthority is null ? null : ObserveLateResponseAsync },
                    inputs?.MembershipRevision is null && controls is null && hasCurrentIdentity is null && CheckSourceAuthority is null
                        ? null : CheckDisclosureAndDispatchAsync, invocation.Token,
                    controls is null && hasCurrentIdentity is null ? null : () => MayInvoke(starting: true),
                    inputs?.MembershipRevision is null ? null : new(scheduling, job.Lease!, dispatchId,
                        () => MayInvoke(starting: true))).ConfigureAwait(false);

            }
            finally
            {
                await finished.CancelAsync().ConfigureAwait(false);
                await watcher.ConfigureAwait(false);
            }
        }

        var noDispatch = CanSettleWithoutProviderReceipt(inputs?.BuildAttempt, job.Work.Funding, result.Consumption.Attempts);
        // A final, attributable charge receipt can settle the billed resource even when
        // the provider rejected its generated output. Unobserved dimensions stay held.
        var finalCharge = reserved is not null && (result.Consumption.MeteredSpend ?? result.Consumption.PrepaidCreditDebit) is not null ||
            creditLimit is not null && result.Consumption.AdditionalUsageCredits.HasValue;
        var reportedOutputLimit = inputs?.BuildAttempt is not null && committedBinding?.PersonalProviderManagedSubscription == true &&
            result.OutputLimitExceeded && result.Consumption.Tokens is not null;
        var terminal = noDispatch || result.Consumption.Attempts > 0 && (result.ProviderStatus == ExecutionStatus.Succeeded || reportedOutputLimit) || finalCharge;
        var observations = job.Work.Resources.Where(r => r.Resource.Kind is not
                (ResourceKind.ConcurrentExecutions or ResourceKind.LocalComputeSlots))
            .Select(r => new ResourceObservation(r.Resource, noDispatch ? 0 : Observed(r.Resource, result.Consumption))).ToImmutableArray();
        if (memberHold && inputs?.UsageQuote is { } quote && SchedulingTransaction.ProviderCostKind(job.Work.Funding) is null)
            observations = observations.Add(new(SchedulingTransaction.MemberAllowanceUsd,
                noDispatch ? 0 : result.Consumption.Attempts == 1 ? quote.MaximumUsd : null));
        var outputValid = (acceptsOutput?.Invoke(result) ?? true) &&
            (committedBinding?.PersonalProviderManagedSubscription != true || result.Outcome == CoordinatedExecutionOutcome.Succeeded);
        var reference = reportedOutputLimit ? SchedulingTransaction.BuildOutputLimitReference(dispatchId) :
            outputValid ? $"execution:{dispatchId:N}" : $"v02-invalid-output:{dispatchId:N}";
        var adapter = result.ProviderStatus == ExecutionStatus.AuthenticationUnavailable
            ? GovernanceAdapter.Credentials : result.UnavailableAdapter;
        var evidence = new SettlementEvidence(Guid.NewGuid(), jobId, terminal, observations, reference)
        {
            Governance = noDispatch && result.Outcome != CoordinatedExecutionOutcome.Succeeded || !terminal
                ? new(result.Outcome == CoordinatedExecutionOutcome.BudgetDenied || result.ProviderStatus == ExecutionStatus.FundingUnavailable
                        ? GovernanceRule.FinancialAuthority : GovernanceRule.DispatchAuthority,
                    terminal ? GovernanceOutcome.Denied : GovernanceOutcome.Unconfirmed, dispatchId,
                    inputs?.Authority.Requester, PolicyDigest: inputs?.EngineeringPolicyDigest,
                    Before: (int?)result.ProviderStatus, After: (int)result.Reason, Adapter: adapter) : null
        };
        using var settlement = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        // Reconciliation is deliberate here: the worker may have completed after its lease expired.
        // Only attributable terminal evidence can release its remaining reservations.
        // Only an acknowledged terminal settlement may expose a staged result. If storage
        // fails after invocation, retain the dispatch intent for reconciliation.
        if (outputValid && stageOutput is not null && result.Outcome == CoordinatedExecutionOutcome.Succeeded)
            await stageOutput(dispatchId, result, settlement.Token).ConfigureAwait(false);
        var settled = await scheduling.ReconcileAsync(evidence, settlement.Token).ConfigureAwait(false);
        return new(settled, result);

        async Task ObserveLateResponseAsync(ExecutionResult response)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var observed = await recoveryAuthority!.VerifyResponseAsync(committedBinding!, response, deadline.Token).ConfigureAwait(false);
            await scheduling.RecordProviderOutcomeAsync(committedBinding!, observed).ConfigureAwait(false);
        }

        async Task<ScheduledExecutionResult> RefusePreparationAsync(SchedulingReason reason, CoordinationReason decision,
            ScheduledStepInputs? attributedInputs)
        {
            await scheduling.RecordDispatchPreparationRefusalAsync(job, attributedInputs, decision, clock.GetUtcNow(),
                cancellationToken).ConfigureAwait(false);
            var deferred = await scheduling.DeferAsync(job.Lease!, null, cancellationToken).ConfigureAwait(false);
            return new(reason == SchedulingReason.None ? deferred : deferred with { Reason = reason });
        }

        // Cancellation/revocation can arrive on another worker after the final dispatch fence.
        // A lost connection stops the local operation. Only attributable settlement releases a hold.
        async Task WatchAuthorityAsync(CancellationTokenSource invocation, CancellationToken finished)
        {
            try
            {
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), clock, finished).ConfigureAwait(false);
                    if (!await CheckCurrentDispatchAsync(finished, starting: false).ConfigureAwait(false)) break;
                }
            }
            catch (OperationCanceledException) when (finished.IsCancellationRequested) { return; }
            catch (Exception) when (!finished.IsCancellationRequested) { /* Authority could not be verified. */ }
            // Stop the effect even if the durable journal subsequently becomes unavailable.
            await invocation.CancelAsync().ConfigureAwait(false);
            using var auditDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await scheduling.RecordInvocationEvaluationAsync(job, dispatchId, inputs, false, clock.GetUtcNow(),
                auditDeadline.Token, revokedDuringInvocation: true).ConfigureAwait(false);
        }

        async Task<bool> CheckDisclosureAndDispatchAsync(CancellationToken token)
        {
            var allowed = await CheckCurrentDispatchAsync(token).ConfigureAwait(false) &&
                (CheckSourceAuthority is null || await CheckSourceAuthority(token).ConfigureAwait(false));
            if (allowed && request.Execution.ContextReceipt is { } receipt &&
                receipt.Sources.Any(source => source.Origin == nameof(Context.ContextOrigin.ReviewedExecution)))
            {
                // Reviewed history has a separate revocable grant on the source task.
                // Recheck at the last pre-invocation fence without polling Git after invocation.
                var fresh = inputs is not null && resolver is IGovernedScheduledExecutionResolver governed
                    ? await governed.ResolveAsync(job.Work, inputs, token).ConfigureAwait(false) : null;
                allowed = fresh?.Execution.Prompt == request.Execution.Prompt;
            }
            await scheduling.RecordInvocationEvaluationAsync(job, dispatchId, inputs, allowed, clock.GetUtcNow(), token)
                .ConfigureAwait(false);
            if (allowed && scheduling.HasDurableDispatchJournal &&
                (!await CheckCurrentDispatchAsync(token).ConfigureAwait(false) ||
                 CheckSourceAuthority is not null && !await CheckSourceAuthority(token).ConfigureAwait(false)))
            {
                await scheduling.RecordInvocationEvaluationAsync(job, dispatchId, inputs, false, clock.GetUtcNow(), token)
                    .ConfigureAwait(false);
                return false;
            }
            return allowed;
        }

        bool CurrentQualification() => qualification?.Current(clock.GetUtcNow()) == true &&
            hasCurrentIdentity?.Invoke() == true;

        bool MayInvoke(bool starting) => (qualification is null
            ? (starting ? hasCurrentIdentity : InvocationCurrent ?? hasCurrentIdentity)?.Invoke() != false
            : CurrentQualification()) &&
            (controls is null || (starting ? controls.MayDispatch(job.Work.ProviderId) : !controls.ProviderDisabled(job.Work.ProviderId)));

        async Task<bool> CheckCurrentDispatchAsync(CancellationToken token, bool starting = true)
        {
            if (!MayInvoke(starting)) return false;
            if (inputs?.MembershipRevision is null) return true;
            return await scheduling.MayInvokeTeamDispatchAsync(job.Lease!, dispatchId, clock, token,
                committedDispatch: !starting).ConfigureAwait(false) &&
                MayInvoke(starting);
        }

    }

    // The Worker counts starts it acknowledged locally. After durable remote dispatch,
    // a zero counter cannot prove that the separate sender wrote nothing upstream.
    private static bool CanSettleWithoutProviderReceipt(Workflows.BuildStageAttempt? attempt, ExecutionFunding funding,
        int? acknowledgedStarts) => acknowledgedStarts == 0 && (attempt is null || funding == ExecutionFunding.Local);

    private bool MatchesQualification(PersonalProviderQualification scope, ScheduledWork work, CoordinatedExecutionRequest request) =>
        registry.FindRegistration(work.ProviderId) is
            { Enabled: true, PersonalProviderManagedSubscription: true, CommittedDispatchQualification: { } qualification } &&
        qualification == scope.Qualification && request.Execution is { Mode: ExecutionMode.PureInference, WorkingDirectory: null,
            ReasoningEffort: null, ContextReceipt: { } receipt } &&
        request.Execution.Model == scope.Route.Model && request.Execution.Prompt == PersonalProviderQualification.Prompt &&
        request.Execution.AuthorityExpiresAt == scope.ExpiresAt && request.Requirements.Mode == ExecutionMode.PureInference &&
        receipt.PolicyDigest == work.WorkVersion && receipt.Recipient == work.ProviderId &&
        receipt.Model == scope.Route.Model && receipt.Stage == PersonalProviderQualification.WorkReference && receipt.Sources.IsEmpty &&
        request.Budget.MaximumOutputTokens == scope.OutputTokens && request.CoordinationTimeout <= TimeSpan.FromSeconds(30) &&
        request.Acceptance is { ExpectedTrimmedResponse: "READY", RequireTokenUsage: true } &&
        request.SpendingAuthorisation == new SpendingAuthorisation
            { SubscriptionInference = true, PersonalSubscriptionQualification = scope.Qualification };

    private bool Matches(ScheduledWork work, CoordinatedExecutionRequest request)
    {
        if (request.ProviderId != work.ProviderId || request.TaskId != work.TaskId || request.ProjectId != work.ProjectId ||
            request.PersistenceExecutionId is not null || registry.FindRegistration(work.ProviderId) is not { Enabled: true } registration ||
            registration.Capabilities.Funding != work.Funding)
            return false;
        foreach (var quantity in work.Resources)
        {
            var r = quantity.Resource;
            decimal? bound = r.Kind switch
            {
                ResourceKind.MonetarySpend or ResourceKind.PrepaidDebit => request.SpendingAuthorisation.MonetaryCeiling is { } ceiling &&
                    ceiling.CurrencyCode == r.Currency ? ceiling.Amount : null,
                ResourceKind.UsageCredits => request.SpendingAuthorisation.RequireNoUsageCreditConsumption ? 0 : request.Budget.MaximumAdditionalUsageCredits,
                ResourceKind.SubscriptionPercent => quantity.Amount, // Explicit admission budget; never inferred from tokens or currency.
                ResourceKind.InputTokens => request.Budget.MaximumInputTokens,
                ResourceKind.OutputTokens => request.Budget.MaximumOutputTokens,
                ResourceKind.TotalTokens => request.Budget.MaximumTotalTokens,
                ResourceKind.DurationTicks => request.CoordinationTimeout.Ticks,
                ResourceKind.Attempts => 1,
                ResourceKind.ConcurrentExecutions => 1,
                ResourceKind.LocalComputeSlots => request.Estimate.LocalComputeSlots,
                _ => null
            };
            if (bound is null or < 0 || quantity.Amount < bound) return false;
        }
        return true;
    }

    internal static decimal? Observed(ResourceKey key, ObservedExecutionResources value) => key.Kind switch
    {
        ResourceKind.MonetarySpend => value.MeteredSpend is { Amount: <= SchedulingTransaction.MaximumQuantity } spend && spend.CurrencyCode == key.Currency ? spend.Amount : null,
        ResourceKind.PrepaidDebit => value.PrepaidCreditDebit is { Amount: <= SchedulingTransaction.MaximumQuantity } debit && debit.CurrencyCode == key.Currency ? debit.Amount : null,
        ResourceKind.UsageCredits => value.AdditionalUsageCredits is <= SchedulingTransaction.MaximumQuantity ? value.AdditionalUsageCredits : null,
        ResourceKind.InputTokens => value.Tokens?.InputTokens,
        ResourceKind.OutputTokens => value.Tokens?.OutputTokens,
        ResourceKind.TotalTokens => value.Tokens?.TotalTokens,
        ResourceKind.DurationTicks => value.Duration?.Ticks,
        ResourceKind.Attempts => value.Attempts,
        // Shared quota snapshots cannot establish request-level consumption.
        _ => null
    };
}
