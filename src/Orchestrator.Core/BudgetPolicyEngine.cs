namespace Orchestrator.Core;

/// <summary>Pure preflight evaluation of a proposal that has already passed execution policy.</summary>
public static class BudgetPolicyEngine
{
    public static BudgetEvaluationResult Evaluate(BudgetEvaluationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Provider is null)
            return Deny(BudgetReasonCode.ProviderNotRegistered);
        if (!request.Provider.Enabled)
            return Deny(BudgetReasonCode.ProviderDisabled);
        if (!Valid(request))
            return Deny(BudgetReasonCode.InvalidInput);

        var authorisation = request.Authorisation;
        var funding = request.Provider.Capabilities.Funding;
        if (funding == ExecutionFunding.Unknown || !Enum.IsDefined(funding))
            return Deny(BudgetReasonCode.UnknownFunding);
        if (request.RedeemCredit)
            return Deny(BudgetReasonCode.CreditRedemptionDisabled);

        var tierDenial = request.Tier?.Kind switch
        {
            null or ServiceTierKind.Standard => BudgetReasonCode.WithinBudget,
            ServiceTierKind.Fast => authorisation.FastTier
                ? BudgetReasonCode.WithinBudget : BudgetReasonCode.FastTierNotAuthorised,
            ServiceTierKind.Priority => authorisation.PriorityTier
                ? BudgetReasonCode.WithinBudget : BudgetReasonCode.PriorityTierNotAuthorised,
            _ => BudgetReasonCode.UnknownServiceTier
        };
        if (tierDenial != BudgetReasonCode.WithinBudget)
            return Deny(tierDenial);

        if (request.IsFallback && (funding is ExecutionFunding.PrepaidMonetaryCredit or ExecutionFunding.MeteredMonetary)
            && !authorisation.PaidFallback)
            return Deny(BudgetReasonCode.PaidFallbackNotAuthorised);

        var resourceDenial = CheckResourceLimits(request);
        if (resourceDenial is not null)
            return resourceDenial;

        var estimate = request.Estimate;
        if ((funding != ExecutionFunding.Subscription && estimate.AdditionalUsageCredits > 0) ||
            (funding != ExecutionFunding.PrepaidMonetaryCredit && estimate.PrepaidCreditDebit?.Amount > 0) ||
            (funding != ExecutionFunding.MeteredMonetary && estimate.MeteredSpend?.Amount > 0) ||
            (funding != ExecutionFunding.Local && estimate.LocalComputeSlots > 0))
            return Deny(BudgetReasonCode.FundingEstimateMismatch);

        if (funding is not (ExecutionFunding.Local or ExecutionFunding.Subscription) &&
            authorisation.RequireNoUsageCreditConsumption &&
            request.Provider.Capabilities.PreventsAdditionalUsageCredits != CapabilitySupport.Supported)
            return Deny(BudgetReasonCode.UsageCreditPreventionUnconfirmed);

        return funding switch
        {
            ExecutionFunding.Subscription => SubscriptionBudget.Evaluate(request),
            ExecutionFunding.PrepaidMonetaryCredit => CheckMonetary(request, estimate.PrepaidCreditDebit, prepaid: true),
            ExecutionFunding.MeteredMonetary => CheckMonetary(request, estimate.MeteredSpend, prepaid: false),
            ExecutionFunding.Local => CheckLocal(request),
            _ => Deny(BudgetReasonCode.UnknownFunding)
        };
    }

    private static BudgetEvaluationResult? CheckResourceLimits(BudgetEvaluationRequest request)
    {
        var estimate = request.Estimate;
        var policy = request.Policy;
        if (estimate.Attempts is not { } proposedAttempts || request.AttemptsAlreadyUsed is not { } previousAttempts)
            return Deny(BudgetReasonCode.ResourceEstimateUnavailable);

        long? total;
        int attempts;
        try
        {
            total = checked(estimate.InputTokens + estimate.OutputTokens);
            attempts = checked(previousAttempts + proposedAttempts);
        }
        catch (OverflowException)
        {
            return Deny(BudgetReasonCode.ArithmeticOverflow);
        }

        if ((policy.MaximumInputTokens.HasValue && !estimate.InputTokens.HasValue) ||
            (policy.MaximumOutputTokens.HasValue && !estimate.OutputTokens.HasValue) ||
            (policy.MaximumTotalTokens.HasValue && !total.HasValue) ||
            (policy.MaximumDuration.HasValue && !estimate.Duration.HasValue))
            return Deny(BudgetReasonCode.ResourceEstimateUnavailable);

        if (estimate.InputTokens > policy.MaximumInputTokens)
            return Deny(BudgetReasonCode.InputTokenLimitExceeded);
        if (estimate.OutputTokens > policy.MaximumOutputTokens)
            return Deny(BudgetReasonCode.OutputTokenLimitExceeded);
        if (total > policy.MaximumTotalTokens)
            return Deny(BudgetReasonCode.TotalTokenLimitExceeded);
        if (estimate.Duration > policy.MaximumDuration)
            return Deny(BudgetReasonCode.DurationLimitExceeded);

        return attempts > policy.MaximumAttempts ? Deny(BudgetReasonCode.AttemptLimitExceeded) : null;
    }

    private static BudgetEvaluationResult CheckMonetary(
        BudgetEvaluationRequest request, MonetaryAmount? cost, bool prepaid)
    {
        if (!request.Authorisation.MonetaryApiSpending)
            return Deny(BudgetReasonCode.MonetarySpendingNotAuthorised);
        if (request.Authorisation.MonetaryCeiling is not { } ceiling)
            return Deny(BudgetReasonCode.MonetaryCeilingMissing);
        if (cost is null)
            return Deny(BudgetReasonCode.MonetaryCostUnknown);
        if (cost.CurrencyCode != ceiling.CurrencyCode)
            return Deny(BudgetReasonCode.CurrencyIncompatible);
        if (cost.Amount > ceiling.Amount)
            return Deny(BudgetReasonCode.MonetaryCeilingExceeded);

        // Remaining is already net of charges and reservations supplied by the caller.
        foreach (var budget in request.Policy.MonetaryLimits.OrderBy(limit => limit.Key.Scope))
        {
            var scope = budget.Key.Scope;
            var id = scope switch
            {
                MonetaryBudgetScope.Provider => request.Provider!.Capabilities.ProviderId,
                MonetaryBudgetScope.Project => request.ProjectId,
                MonetaryBudgetScope.Task => request.TaskId,
                _ => null
            };
            if (budget.Key.Id is not null)
            {
                if (id is null)
                    return Deny(BudgetReasonCode.MonetaryCapacityUnavailable, scope);
                if (budget.Key.Id != id)
                    continue;
            }

            if (cost.CurrencyCode != budget.Limit.CurrencyCode)
                return Deny(BudgetReasonCode.CurrencyIncompatible, scope);
            if (cost.Amount > budget.Limit.Amount)
                return Deny(BudgetReasonCode.MonetaryLimitExceeded, scope);
            if (budget.Remaining is not { } remaining)
                return Deny(BudgetReasonCode.MonetaryCapacityUnavailable, scope);
            if (cost.Amount > remaining)
                return Deny(BudgetReasonCode.MonetaryLimitExceeded, scope);
        }

        if (prepaid)
        {
            if (request.PrepaidBalance is not { } balance)
                return Deny(BudgetReasonCode.PrepaidBalanceUnavailable);
            if (balance.CurrencyCode != cost.CurrencyCode)
                return Deny(BudgetReasonCode.CurrencyIncompatible);
            if (cost.Amount > balance.Amount)
                return Deny(BudgetReasonCode.PrepaidBalanceInsufficient);
        }

        return Allowed();
    }

    private static BudgetEvaluationResult CheckLocal(BudgetEvaluationRequest request)
    {
        if (request.Estimate.LocalComputeSlots is not { } required ||
            request.LocalComputeSlotsAvailable is not { } available)
            return Deny(BudgetReasonCode.LocalCapacityUnavailable);

        return required > available
            ? new(BudgetOutcome.Deferred, BudgetReasonCode.LocalCapacityInsufficient) : Allowed();
    }

    private static bool Valid(BudgetEvaluationRequest request)
    {
        var policy = request.Policy;
        var estimate = request.Estimate;
        return request.Authorisation is not null && policy is not null && estimate is not null &&
            !string.IsNullOrWhiteSpace(request.Provider!.Capabilities?.ProviderId) &&
            ValidOptionalId(request.ProjectId) && ValidOptionalId(request.TaskId) &&
            (request.Tier is null || !string.IsNullOrWhiteSpace(request.Tier.Id)) &&
            policy.MinimumSubscriptionRemainingPercent is >= 0 and <= 100 &&
            policy.MaximumQuotaAge >= TimeSpan.Zero &&
            !policy.RequiredAdditionalBucketIds.IsDefault &&
            policy.RequiredAdditionalBucketIds.All(id => !string.IsNullOrWhiteSpace(id)) &&
            policy.MaximumAdditionalUsageCredits is not < 0 &&
            policy.MaximumInputTokens is not < 0 && policy.MaximumOutputTokens is not < 0 &&
            policy.MaximumTotalTokens is not < 0 && !(policy.MaximumDuration < TimeSpan.Zero) &&
            policy.MaximumAttempts >= 0 && request.AttemptsAlreadyUsed is not < 0 && estimate.Attempts is not <= 0 &&
            estimate.AdditionalUsageCredits is not < 0 && estimate.InputTokens is not < 0 &&
            estimate.OutputTokens is not < 0 && !(estimate.Duration < TimeSpan.Zero) &&
            estimate.LocalComputeSlots is not <= 0 && request.LocalComputeSlotsAvailable is not < 0 &&
            ValidMoney(request.Authorisation.MonetaryCeiling) &&
            ValidMoney(estimate.PrepaidCreditDebit) && ValidMoney(estimate.MeteredSpend) &&
            (request.PrepaidBalance is null ||
                (request.PrepaidBalance.Amount >= 0 && ValidCurrency(request.PrepaidBalance.CurrencyCode))) &&
            ValidBudgets(policy);
    }

    private static bool ValidBudgets(BudgetPolicy policy)
    {
        if (policy.MonetaryLimits.IsDefault)
            return false;

        var keys = new HashSet<MonetaryBudgetKey>();
        foreach (var budget in policy.MonetaryLimits)
        {
            if (budget?.Key is not { } key || !Enum.IsDefined(key.Scope) || !keys.Add(key) ||
                budget.Limit is null || !ValidMoney(budget.Limit) ||
                budget.Remaining < 0 || budget.Remaining > budget.Limit.Amount)
                return false;

            if (key.Scope is MonetaryBudgetScope.Provider or MonetaryBudgetScope.Project or MonetaryBudgetScope.Task)
            {
                if (string.IsNullOrWhiteSpace(key.Id))
                    return false;
            }
            else if (key.Id is not null)
                return false;
        }

        return true;
    }

    private static bool ValidOptionalId(string? id) => id is null || !string.IsNullOrWhiteSpace(id);

    internal static bool ValidMoney(MonetaryAmount? money) =>
        money is null || (money.Amount >= 0 && ValidCurrency(money.CurrencyCode));

    private static bool ValidCurrency(string currency) =>
        currency is { Length: 3 } && currency.All(character => character is >= 'A' and <= 'Z');

    internal static BudgetEvaluationResult Deny(BudgetReasonCode reason, MonetaryBudgetScope? scope = null) =>
        new(BudgetOutcome.Denied, reason, Scope: scope);

    internal static BudgetEvaluationResult Allowed() => new(BudgetOutcome.Allowed, BudgetReasonCode.WithinBudget);
}
