using static Confluxor.Core.BudgetPolicyEngine;

namespace Confluxor.Core;

internal static class SubscriptionBudget
{
    private const long MaximumWindowMinutes = long.MaxValue / TimeSpan.TicksPerMinute;

    internal static BudgetEvaluationResult Evaluate(BudgetEvaluationRequest request)
    {
        var authorisation = request.Authorisation;
        var estimate = request.Estimate.AdditionalUsageCredits;
        var preventsCredits =
            request.Provider!.Capabilities.PreventsAdditionalUsageCredits == CapabilitySupport.Supported;
        if (!authorisation.SubscriptionInference)
            return Deny(BudgetReasonCode.SubscriptionNotAuthorised);
        if (request.Provider.PersonalProviderManagedSubscription)
        {
            if (authorisation.PersonalSubscriptionQualification != request.Provider.CommittedDispatchQualification ||
                authorisation.RequireNoUsageCreditConsumption || authorisation.AdditionalUsageCredits ||
                authorisation.UsageCreditRoute is not null || request.Policy.MaximumAdditionalUsageCredits is not null ||
                estimate is not null || request.IsFallback || request.Tier is not null ||
                authorisation.MonetaryApiSpending || authorisation.PaidFallback)
                return Deny(BudgetReasonCode.UsageCreditPreventionUnconfirmed);
            return Allowed() with { CreditProtection = SubscriptionCreditProtection.ProviderManaged };
        }
        if (authorisation.PersonalSubscriptionQualification is not null)
            return Deny(BudgetReasonCode.UsageCreditPreventionUnconfirmed);
        if (estimate > 0 && !authorisation.AdditionalUsageCredits)
            return Deny(BudgetReasonCode.UsageCreditsNotAuthorised);
        if (authorisation.RequireNoUsageCreditConsumption && !preventsCredits)
            return Deny(BudgetReasonCode.UsageCreditPreventionUnconfirmed);
        if (estimate > 0 && preventsCredits)
            return Deny(BudgetReasonCode.FundingEstimateMismatch);
        if (request.Policy.MaximumAdditionalUsageCredits is { } limit)
        {
            if (estimate is null && !preventsCredits)
                return Deny(BudgetReasonCode.ResourceEstimateUnavailable);
            if (estimate > limit)
                return Deny(BudgetReasonCode.UsageCreditLimitExceeded);
        }

        var decision = CheckQuota(request);
        return decision.Outcome == BudgetOutcome.Allowed
            ? decision with
            {
                CreditProtection = preventsCredits ? SubscriptionCreditProtection.ConfirmedPrevention
                    : SubscriptionCreditProtection.BestEffortQuota
            }
            : decision;
    }

    private static BudgetEvaluationResult CheckQuota(BudgetEvaluationRequest request)
    {
        var time = request.EvaluationTime;
        var policy = request.Policy;
        if (request.SubscriptionQuota is not { Snapshot: { } snapshot } evidence)
            return Deny(BudgetReasonCode.QuotaUnavailable);
        if (evidence.ObservedAt > time)
            return Deny(BudgetReasonCode.QuotaInvalid);
        if (time - evidence.ObservedAt > policy.MaximumQuotaAge)
            return Deny(BudgetReasonCode.QuotaStale);

        var normalisationFailure = CollectBuckets(evidence, out var buckets);
        if (normalisationFailure is { } failure)
            return Deny(failure);
        var main = buckets[0];
        if (buckets.Any(bucket => bucket.SpendControlReached is false &&
                bucket.IndividualLimit?.RemainingPercent == 0))
            return Deny(BudgetReasonCode.QuotaContradictory);

        if (snapshot.OrdinaryUsageAllowed is false)
            return Deny(BudgetReasonCode.OrdinaryUsageDisallowed);
        if (buckets.Any(bucket => bucket.SpendControlReached is true ||
                bucket.IndividualLimit?.RemainingPercent == 0))
            return Deny(BudgetReasonCode.SpendControlReached);

        if (snapshot.OrdinaryUsageAllowed is null || main.Primary is null ||
            (policy.RequireSecondaryWindow && main.Secondary is null) ||
            buckets.Any(bucket => (bucket.Primary is null && bucket.Secondary is null) ||
                (policy.RequireSpendControlStatus && bucket.SpendControlReached is null)) ||
            policy.RequiredAdditionalBucketIds.Any(id => buckets.Skip(1).All(bucket => bucket.LimitId != id)))
            return Deny(BudgetReasonCode.QuotaUnavailable);

        var windows = buckets.SelectMany(bucket => new[] { bucket.Primary, bucket.Secondary })
            .OfType<RateLimitWindow>().ToArray();
        if (windows.Any(window => window.ResetsAt <= time) ||
            buckets.Any(bucket => bucket.IndividualLimit?.ResetsAt <= time))
            return Deny(BudgetReasonCode.QuotaStale);

        // The provider-specific label has no portable interpretation without corroborating capacity data.
        if (buckets.Any(bucket => bucket.RateLimitReachedType is not null &&
            bucket.Primary?.UsedPercent != 100 && bucket.Secondary?.UsedPercent != 100))
            return Deny(BudgetReasonCode.QuotaUnavailable);

        if (request.Estimate.AdditionalUsageCredits is > 0 and { } credits)
        {
            var balances = buckets.Select(bucket => bucket.Credits).OfType<CreditBalance>().ToArray();
            if (balances.Any(balance => !balance.HasCredits || (!balance.Unlimited && balance.Amount < credits)))
                return Deny(BudgetReasonCode.UsageCreditCapacityExceeded);
            if (balances.Length == 0 || balances.Any(balance => !balance.Unlimited && balance.Amount is null))
                return Deny(BudgetReasonCode.UsageCreditCapacityUnavailable);
        }

        var blocked = windows.Where(window =>
            window.UsedPercent == 100 || 100 - window.UsedPercent < policy.MinimumSubscriptionRemainingPercent)
            .ToArray();
        if (blocked.Length == 0)
            return Allowed();

        var reason = blocked.Any(window => window.UsedPercent == 100)
            ? BudgetReasonCode.SubscriptionCapacityExhausted : BudgetReasonCode.SubscriptionReserveInsufficient;
        // Recheck no earlier than all blocking windows can reset, if each reset is known.
        var reconsideration = blocked.Any(window => window.ResetsAt is null)
            ? null : blocked.Max(window => window.ResetsAt)?.ToUniversalTime();
        return new(BudgetOutcome.Deferred, reason, reconsideration);
    }

    private static BudgetReasonCode? CollectBuckets(SubscriptionQuotaEvidence evidence, out List<RateLimitBucket> buckets)
    {
        buckets = [];
        var snapshot = evidence.Snapshot;
        var main = snapshot.RateLimits;
        if (main is null || snapshot.RateLimitsByLimitId is null)
            return BudgetReasonCode.QuotaUnavailable;
        if (!ValidBucket(main) || (evidence.MainBucketId is not null &&
            string.IsNullOrWhiteSpace(evidence.MainBucketId)))
            return BudgetReasonCode.QuotaInvalid;
        if (main.LimitId is not null && evidence.MainBucketId is not null && main.LimitId != evidence.MainBucketId)
            return BudgetReasonCode.QuotaContradictory;

        main = main with { LimitId = main.LimitId ?? evidence.MainBucketId };
        if (main.LimitId is null && snapshot.RateLimitsByLimitId.Count != 0)
            return BudgetReasonCode.QuotaUnavailable;

        buckets.Add(main);
        foreach (var (id, bucket) in snapshot.RateLimitsByLimitId.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(id) || bucket is null || !ValidBucket(bucket))
                return BudgetReasonCode.QuotaInvalid;
            if (bucket.LimitId is not null && bucket.LimitId != id)
                return BudgetReasonCode.QuotaContradictory;
            if (id != main.LimitId)
            {
                buckets.Add(bucket with { LimitId = id });
                continue;
            }

            if (!MergeMainBucket(main, bucket, out var merged))
                return BudgetReasonCode.QuotaContradictory;
            buckets[0] = merged;
        }
        return null;
    }

    private static bool MergeMainBucket(RateLimitBucket main, RateLimitBucket duplicate, out RateLimitBucket merged)
    {
        var conflict = false;
        var primary = MergeWindow(main.Primary, duplicate.Primary, ref conflict);
        var secondary = MergeWindow(main.Secondary, duplicate.Secondary, ref conflict);
        var credits = main.Credits ?? duplicate.Credits;
        if (main.Credits is { } left && duplicate.Credits is { } right)
        {
            conflict |= left.HasCredits != right.HasCredits || left.Unlimited != right.Unlimited;
            if (left.Amount is null && left.ReportedAmount is not null)
                conflict |= right.Amount is not null ||
                    (right.ReportedAmount is not null && left.ReportedAmount != right.ReportedAmount);
            if (right.Amount is null && right.ReportedAmount is not null)
                conflict |= left.Amount is not null;
            credits = left with { Amount = MergeValue(left.Amount, right.Amount, ref conflict) };
        }

        var spendControl = MergeValue(main.SpendControlReached, duplicate.SpendControlReached, ref conflict);
        var individual = main.IndividualLimit ?? duplicate.IndividualLimit;
        if (main.IndividualLimit is { } first && duplicate.IndividualLimit is { } second)
            conflict |= first.RemainingPercent != second.RemainingPercent || first.ResetsAt != second.ResetsAt;
        var reached = main.RateLimitReachedType ?? duplicate.RateLimitReachedType;
        conflict |= main.RateLimitReachedType is not null && duplicate.RateLimitReachedType is not null &&
            main.RateLimitReachedType != duplicate.RateLimitReachedType;
        merged = main with
        {
            Primary = primary,
            Secondary = secondary,
            Credits = credits,
            SpendControlReached = spendControl,
            IndividualLimit = individual,
            RateLimitReachedType = reached
        };
        return !conflict;
    }

    private static RateLimitWindow? MergeWindow(RateLimitWindow? first, RateLimitWindow? second, ref bool conflict)
    {
        if (first is null || second is null)
            return first ?? second;
        conflict |= first.UsedPercent != second.UsedPercent;
        return first with
        {
            ResetsAt = MergeValue(first.ResetsAt, second.ResetsAt, ref conflict),
            WindowDurationMinutes = MergeValue(first.WindowDurationMinutes, second.WindowDurationMinutes, ref conflict)
        };
    }

    private static T? MergeValue<T>(T? first, T? second, ref bool conflict) where T : struct, IEquatable<T>
    {
        conflict |= first.HasValue && second.HasValue && !first.Value.Equals(second.Value);
        return first ?? second;
    }

    private static bool ValidBucket(RateLimitBucket bucket) =>
        (bucket.LimitId is null || !string.IsNullOrWhiteSpace(bucket.LimitId)) &&
        ValidWindow(bucket.Primary) && ValidWindow(bucket.Secondary) &&
        bucket.IndividualLimit?.RemainingPercent is not (< 0 or > 100) &&
        (bucket.RateLimitReachedType is null || !string.IsNullOrWhiteSpace(bucket.RateLimitReachedType)) &&
        (bucket.Credits is null || (bucket.Credits.Amount is not < 0 &&
            (bucket.Credits.HasCredits || (!bucket.Credits.Unlimited && bucket.Credits.Amount is not > 0))));

    private static bool ValidWindow(RateLimitWindow? window) =>
        window is null || (window.UsedPercent is >= 0 and <= 100 &&
            window.WindowDurationMinutes is not (<= 0 or > MaximumWindowMinutes));
}
