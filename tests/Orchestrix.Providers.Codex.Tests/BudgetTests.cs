using System.Collections.Immutable;
using Orchestrix.Core;
using Orchestrix.Providers.Codex;

internal static class BudgetTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Reset = Now.AddMinutes(10);
    private static readonly SpendingAuthorisation MonetaryGrant = new()
    {
        MonetaryApiSpending = true,
        MonetaryCeiling = new(10m, "USD")
    };

    internal static IEnumerable<(string Name, Func<Task> Run)> Cases
    {
        get
        {
            Action[] cases =
            [
                DefaultDeniesMonetarySpending, AllowsAuthorisedSubscription, RequiresSubscriptionAuthorisation,
                AppliesReserveBoundary, DefersExhaustedCapacity, UsesLatestBlockingReset, OmitsUnknownReset,
                RejectsStaleQuota, RejectsMissingRequiredQuota, HandlesOptionalSecondaryWindow,
                EvaluatesAdditionalBuckets, MergesDuplicateBuckets, RejectsContradictoryQuota,
                RejectsDisallowedOrdinaryUsage, RejectsReachedSpendControl, RejectsUnknownFunding,
                KeepsUsageCreditsIndependentOfCurrency, RequiresExtraUsageCreditGrant, ChecksUsageCreditLimits,
                RequiresConfirmedCreditPrevention, RejectsUnknownMonetaryCost, DistinguishesZeroMonetaryCost,
                RequiresExplicitMonetaryCeiling, ChecksPrepaidBalance, ChecksTaskMonetaryLimits,
                ChecksGlobalProviderAndProjectMonetaryLimits, ChecksDailyAndMonthlyLimits,
                EnforcesAllApplicableScopes, RejectsUnknownMonetaryCapacity, RejectsIncompatibleCurrencies,
                ChecksInputOutputAndTotalTokenLimits, CountsInclusiveTokenTotals, ChecksExecutionDuration,
                ChecksExecutionAttempts, RestrictsFastAndPriorityTiers, RestrictsPaidFallback, DisablesRedemption,
                ValidatesNumericInputs, RejectsArithmeticOverflow, HardDenialPrecedesDeferral,
                UsesDeterministicEvaluationTime, ChecksLocalComputeCapacity, PreservesCodexFundingAndAgentMode
            ];
            return cases.Select(test => (test.Method.Name, (Func<Task>)(() =>
            {
                test();
                return Task.CompletedTask;
            }))).Append((nameof(EvaluatesBudgetsWithoutInitialisingProviders), EvaluatesBudgetsWithoutInitialisingProviders));
        }
    }

    private static void DefaultDeniesMonetarySpending()
    {
        Expect(Metered() with { Authorisation = new() }, BudgetReasonCode.MonetarySpendingNotAuthorised);
        Expect(Prepaid() with { Authorisation = new() }, BudgetReasonCode.MonetarySpendingNotAuthorised);
    }

    private static void AllowsAuthorisedSubscription()
    {
        var request = Subscription();
        Expect(request, BudgetReasonCode.WithinBudget);
        Check.Equal(SubscriptionCreditProtection.BestEffortQuota, BudgetPolicyEngine.Evaluate(request).CreditProtection);
    }

    private static void RequiresSubscriptionAuthorisation() =>
        Expect(Subscription() with { Authorisation = new() }, BudgetReasonCode.SubscriptionNotAuthorised);

    private static void AppliesReserveBoundary()
    {
        Expect(WithMainBucket(MainBucket(95)), BudgetReasonCode.WithinBudget);
        Expect(WithMainBucket(MainBucket(96)), BudgetReasonCode.SubscriptionReserveInsufficient, BudgetOutcome.Deferred, Reset);
        Expect(WithMainBucket(MainBucket(98)) with { Policy = new() { MinimumSubscriptionRemainingPercent = 2 } },
            BudgetReasonCode.WithinBudget);
    }

    private static void DefersExhaustedCapacity()
    {
        Expect(WithMainBucket(MainBucket(100)) with { Policy = new() { MinimumSubscriptionRemainingPercent = 0 } },
            BudgetReasonCode.SubscriptionCapacityExhausted, BudgetOutcome.Deferred, Reset);
    }

    private static void UsesLatestBlockingReset()
    {
        var later = Reset.AddHours(1);
        var bucket = MainBucket(100) with { Secondary = new(99, 120, later.ToOffset(TimeSpan.FromHours(1))) };
        Expect(WithMainBucket(bucket), BudgetReasonCode.SubscriptionCapacityExhausted, BudgetOutcome.Deferred, later);
        Expect(WithMainBucket(bucket with { Secondary = new(94, 120, later) }),
            BudgetReasonCode.SubscriptionCapacityExhausted, BudgetOutcome.Deferred, Reset);
    }

    private static void OmitsUnknownReset()
    {
        var bucket = MainBucket(100) with { Secondary = new(98, 120, null) };
        Expect(WithMainBucket(bucket), BudgetReasonCode.SubscriptionCapacityExhausted, BudgetOutcome.Deferred);
        Expect(WithMainBucket(bucket with { Primary = new(100, 300, null) }),
            BudgetReasonCode.SubscriptionCapacityExhausted, BudgetOutcome.Deferred);
    }

    private static void RejectsStaleQuota()
    {
        Expect(WithMainBucket(MainBucket(), observed: Now.AddSeconds(-61)), BudgetReasonCode.QuotaStale);
        Expect(WithMainBucket(MainBucket(), observed: Now.AddSeconds(-60)), BudgetReasonCode.WithinBudget);
        Expect(WithMainBucket(MainBucket(), observed: Now.AddSeconds(1)), BudgetReasonCode.QuotaInvalid);
        Expect(WithMainBucket(MainBucket() with { Primary = new(100, 300, Now) }), BudgetReasonCode.QuotaStale);
    }

    private static void RejectsMissingRequiredQuota()
    {
        Expect(Subscription() with { SubscriptionQuota = null }, BudgetReasonCode.QuotaUnavailable);
        Expect(WithMainBucket(MainBucket() with { Primary = null }), BudgetReasonCode.QuotaUnavailable);
        Expect(WithMainBucket(MainBucket() with { SpendControlReached = null }), BudgetReasonCode.QuotaUnavailable);
        Expect(WithMainBucket(MainBucket() with { SpendControlReached = null }) with
            { Policy = new() { RequireSpendControlStatus = false } }, BudgetReasonCode.WithinBudget);
        var request = Subscription();
        Expect(request with { SubscriptionQuota = request.SubscriptionQuota! with
        {
            Snapshot = request.SubscriptionQuota!.Snapshot with { OrdinaryUsageAllowed = null }
        } }, BudgetReasonCode.QuotaUnavailable);
    }

    private static void HandlesOptionalSecondaryWindow()
    {
        var request = WithMainBucket(MainBucket() with { Secondary = null });
        Expect(request, BudgetReasonCode.WithinBudget);
        Expect(request with { Policy = new() { RequireSecondaryWindow = true } }, BudgetReasonCode.QuotaUnavailable);
    }

    private static void EvaluatesAdditionalBuckets()
    {
        var policy = new BudgetPolicy { RequiredAdditionalBucketIds = ["pool"] };
        Expect(Subscription() with { Policy = policy }, BudgetReasonCode.QuotaUnavailable);
        var extra = new RateLimitBucket(Secondary: new(97, 60, Reset), SpendControlReached: false);
        Expect(WithMainBucket(MainBucket(), additional: new() { ["pool"] = extra }) with { Policy = policy },
            BudgetReasonCode.SubscriptionReserveInsufficient, BudgetOutcome.Deferred, Reset);
        Expect(WithMainBucket(MainBucket(), additional: new() { ["pool"] = extra with { Secondary = null } }),
            BudgetReasonCode.QuotaUnavailable);
    }

    private static void MergesDuplicateBuckets()
    {
        var duplicate = new RateLimitBucket(Primary: new(100, null, Reset), SpendControlReached: false);
        var main = MainBucket(100) with { Primary = new(100, 300, null), SpendControlReached = null };
        Expect(WithMainBucket(main, additional: new() { ["shared"] = duplicate }),
            BudgetReasonCode.SubscriptionCapacityExhausted, BudgetOutcome.Deferred, Reset);
        var ambiguous = WithMainBucket(main with { LimitId = null }, additional: new() { ["shared"] = duplicate });
        Expect(ambiguous, BudgetReasonCode.QuotaUnavailable);
        Expect(ambiguous with { SubscriptionQuota = ambiguous.SubscriptionQuota! with { MainBucketId = "shared" } },
            BudgetReasonCode.SubscriptionCapacityExhausted, BudgetOutcome.Deferred, Reset);
    }

    private static void RejectsContradictoryQuota()
    {
        Expect(WithMainBucket(MainBucket(), additional: new() { ["shared"] = MainBucket(100) }), BudgetReasonCode.QuotaContradictory);
        Expect(WithMainBucket(MainBucket(), additional: new() { ["alias"] = MainBucket() }), BudgetReasonCode.QuotaContradictory);
        Expect(WithMainBucket(MainBucket(), additional: new()
        {
            ["shared"] = MainBucket() with { SpendControlReached = true }
        }), BudgetReasonCode.QuotaContradictory);
        Expect(WithMainBucket(MainBucket(), additional: new()
        {
            ["shared"] = MainBucket() with { Primary = new(50, 300, Reset.AddMinutes(1)) }
        }), BudgetReasonCode.QuotaContradictory);
        var unknownBalance = new CreditBalance(null, true, false) { ReportedAmount = "99999999999999999999999999999" };
        Expect(WithMainBucket(MainBucket() with { Credits = unknownBalance }, additional: new()
        {
            ["shared"] = new(Credits: new(5m, true, false))
        }), BudgetReasonCode.QuotaContradictory);
    }

    private static void RejectsDisallowedOrdinaryUsage() =>
        Expect(WithMainBucket(MainBucket(100), ordinary: false), BudgetReasonCode.OrdinaryUsageDisallowed);

    private static void RejectsReachedSpendControl()
    {
        Expect(WithMainBucket(MainBucket(100) with { SpendControlReached = true }), BudgetReasonCode.SpendControlReached);
        Expect(WithMainBucket(MainBucket() with { IndividualLimit = new("10", "10", 0, Reset) }),
            BudgetReasonCode.QuotaContradictory);
        Expect(WithMainBucket(MainBucket() with { SpendControlReached = null, IndividualLimit = new("10", "10", 0, Reset) }),
            BudgetReasonCode.SpendControlReached);
        Expect(WithMainBucket(MainBucket() with { RateLimitReachedType = "unspecified" }), BudgetReasonCode.QuotaUnavailable);
    }

    private static void RejectsUnknownFunding() =>
        Expect(Metered() with { Provider = Provider(ExecutionFunding.Unknown, id: "codex") },
            BudgetReasonCode.UnknownFunding);

    private static void KeepsUsageCreditsIndependentOfCurrency()
    {
        var request = WithMainBucket(MainBucket() with { Credits = new(100m, true, false) });
        Expect(request with
        {
            Provider = Provider(ExecutionFunding.PrepaidMonetaryCredit),
            Authorisation = MonetaryGrant,
            Estimate = new() { PrepaidCreditDebit = new(1m, "USD") }
        }, BudgetReasonCode.PrepaidBalanceUnavailable);
        Expect(request with
        {
            Authorisation = request.Authorisation with { AdditionalUsageCredits = true },
            Estimate = new() { AdditionalUsageCredits = 1m },
            PrepaidBalance = new(50m, "EUR")
        }, BudgetReasonCode.WithinBudget);
        Expect(request with { Estimate = new() { MeteredSpend = new(1m, "USD") } },
            BudgetReasonCode.FundingEstimateMismatch);
    }

    private static void RequiresExtraUsageCreditGrant()
    {
        var request = WithMainBucket(MainBucket() with { Credits = new(2m, true, false) });
        Expect(request with
        {
            Estimate = new() { AdditionalUsageCredits = 1m },
            Authorisation = MonetaryGrant with { SubscriptionInference = true }
        }, BudgetReasonCode.UsageCreditsNotAuthorised);
        Expect(request with { Estimate = new() { AdditionalUsageCredits = 0m } }, BudgetReasonCode.WithinBudget);
    }

    private static void ChecksUsageCreditLimits()
    {
        var request = WithMainBucket(MainBucket() with { Credits = new(2m, true, false) });
        request = request with
        {
            Authorisation = request.Authorisation with { AdditionalUsageCredits = true },
            Estimate = new() { AdditionalUsageCredits = 2m }
        };
        Expect(request, BudgetReasonCode.WithinBudget);
        Expect(request with { Policy = new() { MaximumAdditionalUsageCredits = 1m } },
            BudgetReasonCode.UsageCreditLimitExceeded);
        Expect(request with { Estimate = new() { AdditionalUsageCredits = 3m } },
            BudgetReasonCode.UsageCreditCapacityExceeded);
        Expect(request with { SubscriptionQuota = WithMainBucket(MainBucket() with { Credits = new(null, true, false) })
            .SubscriptionQuota }, BudgetReasonCode.UsageCreditCapacityUnavailable);
        Expect(request with { SubscriptionQuota = Subscription().SubscriptionQuota },
            BudgetReasonCode.UsageCreditCapacityUnavailable);
        Expect(request with { Estimate = new(), Policy = new() { MaximumAdditionalUsageCredits = 0m } },
            BudgetReasonCode.ResourceEstimateUnavailable);
    }

    private static void RequiresConfirmedCreditPrevention()
    {
        var request = Subscription();
        request = request with { Authorisation = request.Authorisation with { RequireNoUsageCreditConsumption = true } };
        Expect(request with { Estimate = new() { AdditionalUsageCredits = 0m } },
            BudgetReasonCode.UsageCreditPreventionUnconfirmed);
        var confirmed = request with
        {
            Provider = Provider(ExecutionFunding.Subscription, prevention: CapabilitySupport.Supported)
        };
        Expect(confirmed, BudgetReasonCode.WithinBudget);
        Check.Equal(SubscriptionCreditProtection.ConfirmedPrevention,
            BudgetPolicyEngine.Evaluate(confirmed).CreditProtection);
        Expect(confirmed with { Authorisation = confirmed.Authorisation with { AdditionalUsageCredits = true },
            Estimate = new() { AdditionalUsageCredits = 1m } }, BudgetReasonCode.FundingEstimateMismatch);
        var api = Metered() with { Authorisation = MonetaryGrant with { RequireNoUsageCreditConsumption = true } };
        Expect(api, BudgetReasonCode.WithinBudget);
        Expect(api with { Estimate = api.Estimate with { AdditionalUsageCredits = 1m } },
            BudgetReasonCode.FundingEstimateMismatch);
    }

    private static void RejectsUnknownMonetaryCost() =>
        Expect(Metered() with { Estimate = new() }, BudgetReasonCode.MonetaryCostUnknown);

    private static void DistinguishesZeroMonetaryCost()
    {
        var request = Metered() with
        {
            Estimate = new() { MeteredSpend = new(0m, "USD") },
            Authorisation = MonetaryGrant with { MonetaryCeiling = new(0m, "USD") }
        };
        Expect(request, BudgetReasonCode.WithinBudget);
        Expect(request with { Authorisation = new() }, BudgetReasonCode.MonetarySpendingNotAuthorised);
        Expect(request with { Estimate = new() }, BudgetReasonCode.MonetaryCostUnknown);
    }

    private static void RequiresExplicitMonetaryCeiling()
    {
        Expect(Metered(), BudgetReasonCode.WithinBudget);
        Expect(Metered() with { Authorisation = new() { MonetaryApiSpending = true } },
            BudgetReasonCode.MonetaryCeilingMissing);
        Expect(Metered() with { Authorisation = MonetaryGrant with { MonetaryCeiling = new(1m, "USD") } },
            BudgetReasonCode.MonetaryCeilingExceeded);
    }

    private static void ChecksPrepaidBalance()
    {
        Expect(Prepaid(), BudgetReasonCode.WithinBudget);
        Expect(Prepaid() with { PrepaidBalance = null }, BudgetReasonCode.PrepaidBalanceUnavailable);
        Expect(Prepaid() with { PrepaidBalance = new(0m, "USD") }, BudgetReasonCode.PrepaidBalanceInsufficient);
        Expect(Prepaid() with { PrepaidBalance = new(10m, "EUR") }, BudgetReasonCode.CurrencyIncompatible);
    }

    private static void ChecksTaskMonetaryLimits() => CheckScope(MonetaryBudgetScope.Task, "task");

    private static void ChecksGlobalProviderAndProjectMonetaryLimits()
    {
        CheckScope(MonetaryBudgetScope.Global);
        CheckScope(MonetaryBudgetScope.Provider, "fake");
        CheckScope(MonetaryBudgetScope.Project, "project");
    }

    private static void ChecksDailyAndMonthlyLimits()
    {
        CheckScope(MonetaryBudgetScope.Daily);
        CheckScope(MonetaryBudgetScope.Monthly);
    }

    private static void EnforcesAllApplicableScopes()
    {
        var request = Metered() with
        {
            Policy = new()
            {
                MonetaryLimits =
                [
                    Limit(MonetaryBudgetScope.Monthly, remaining: 1.99m),
                    Limit(MonetaryBudgetScope.Task, "task", remaining: 2m),
                    Limit(MonetaryBudgetScope.Project, "project", remaining: 3m),
                    Limit(MonetaryBudgetScope.Provider, "another-provider", remaining: 0m),
                    Limit(MonetaryBudgetScope.Global, remaining: 2m)
                ]
            }
        };
        Expect(request, BudgetReasonCode.MonetaryLimitExceeded, scope: MonetaryBudgetScope.Monthly);
        Expect(request with { Policy = new() { MonetaryLimits = request.Policy.MonetaryLimits.RemoveAt(0) } },
            BudgetReasonCode.WithinBudget);
        Expect(request with { Policy = new() { MonetaryLimits = [Limit(MonetaryBudgetScope.Global, remaining: 1m),
            Limit(MonetaryBudgetScope.Task, "task", remaining: 1m)] } },
            BudgetReasonCode.MonetaryLimitExceeded, scope: MonetaryBudgetScope.Global);
    }

    private static void RejectsUnknownMonetaryCapacity()
    {
        Expect(Metered() with { Policy = new() { MonetaryLimits = [Limit(MonetaryBudgetScope.Daily)] } },
            BudgetReasonCode.MonetaryCapacityUnavailable, scope: MonetaryBudgetScope.Daily);
        Expect(Metered() with { TaskId = null, Policy = new()
        {
            MonetaryLimits = [Limit(MonetaryBudgetScope.Task, "task", remaining: 10m)]
        } }, BudgetReasonCode.MonetaryCapacityUnavailable, scope: MonetaryBudgetScope.Task);
    }

    private static void RejectsIncompatibleCurrencies()
    {
        Expect(Metered() with { Estimate = new() { MeteredSpend = new(2m, "GBP") } },
            BudgetReasonCode.CurrencyIncompatible);
        Expect(Metered() with { Policy = new()
        {
            MonetaryLimits = [new(new(MonetaryBudgetScope.Project, "project"), new(10m, "EUR"), 10m)]
        } }, BudgetReasonCode.CurrencyIncompatible, scope: MonetaryBudgetScope.Project);
    }

    private static void ChecksInputOutputAndTotalTokenLimits()
    {
        var request = Subscription() with { Estimate = new() { InputTokens = 20, OutputTokens = 10 } };
        Expect(request with { Policy = new() { MaximumInputTokens = 19 } }, BudgetReasonCode.InputTokenLimitExceeded);
        Expect(request with { Policy = new() { MaximumOutputTokens = 9 } }, BudgetReasonCode.OutputTokenLimitExceeded);
        Expect(request with { Policy = new() { MaximumTotalTokens = 29 } }, BudgetReasonCode.TotalTokenLimitExceeded);
        Expect(request with { Estimate = new() { InputTokens = 20 }, Policy = new() { MaximumTotalTokens = 30 } },
            BudgetReasonCode.ResourceEstimateUnavailable);
    }

    private static void CountsInclusiveTokenTotals()
    {
        var observed = new ObservedExecutionResources { Tokens = new(20, 8, 2, 10, 6) };
        Check.Equal(30L, observed.Tokens!.TotalTokens);
        Expect(Subscription() with
        {
            Estimate = new() { InputTokens = 20, OutputTokens = 10 },
            Policy = new() { MaximumInputTokens = 20, MaximumOutputTokens = 10, MaximumTotalTokens = 30 }
        }, BudgetReasonCode.WithinBudget);
    }

    private static void ChecksExecutionDuration()
    {
        var request = Subscription() with { Policy = new() { MaximumDuration = TimeSpan.FromSeconds(5) } };
        Expect(request, BudgetReasonCode.ResourceEstimateUnavailable);
        Expect(request with { Estimate = new() { Duration = TimeSpan.FromSeconds(5) } }, BudgetReasonCode.WithinBudget);
        Expect(request with { Estimate = new() { Duration = TimeSpan.FromSeconds(6) } },
            BudgetReasonCode.DurationLimitExceeded);
    }

    private static void ChecksExecutionAttempts()
    {
        Expect(Subscription() with { AttemptsAlreadyUsed = null }, BudgetReasonCode.ResourceEstimateUnavailable);
        Expect(Subscription() with { Estimate = new() { Attempts = null } }, BudgetReasonCode.ResourceEstimateUnavailable);
        Expect(Subscription() with { AttemptsAlreadyUsed = 1 }, BudgetReasonCode.AttemptLimitExceeded);
        Expect(Subscription() with { Estimate = new() { Attempts = 2 } }, BudgetReasonCode.AttemptLimitExceeded);
        Expect(Subscription() with { AttemptsAlreadyUsed = 1, Policy = new() { MaximumAttempts = 2 } },
            BudgetReasonCode.WithinBudget);
    }

    private static void RestrictsFastAndPriorityTiers()
    {
        var request = Metered();
        var tier = new ServiceTier("custom-tier", "", "");
        Expect(request with { Tier = tier }, BudgetReasonCode.UnknownServiceTier);
        Expect(request with { Tier = tier with { Kind = ServiceTierKind.Fast } }, BudgetReasonCode.FastTierNotAuthorised);
        Expect(request with { Tier = tier with { Kind = ServiceTierKind.Priority },
            Authorisation = MonetaryGrant with { FastTier = true } }, BudgetReasonCode.PriorityTierNotAuthorised);
        Expect(request with { Tier = tier with { Kind = ServiceTierKind.Fast },
            Authorisation = MonetaryGrant with { FastTier = true } }, BudgetReasonCode.WithinBudget);
        Expect(request with { Tier = tier with { Kind = ServiceTierKind.Priority },
            Authorisation = MonetaryGrant with { PriorityTier = true } }, BudgetReasonCode.WithinBudget);
        Expect(request with { Tier = tier with { Kind = ServiceTierKind.Fast },
            Authorisation = new() { FastTier = true } }, BudgetReasonCode.MonetarySpendingNotAuthorised);
    }

    private static void RestrictsPaidFallback()
    {
        Expect(Metered() with { IsFallback = true }, BudgetReasonCode.PaidFallbackNotAuthorised);
        Expect(Prepaid() with { IsFallback = true }, BudgetReasonCode.PaidFallbackNotAuthorised);
        Expect(Metered() with { IsFallback = true, Authorisation = MonetaryGrant with { PaidFallback = true } },
            BudgetReasonCode.WithinBudget);
        Expect(Metered() with { IsFallback = true, Authorisation = new() { PaidFallback = true } },
            BudgetReasonCode.MonetarySpendingNotAuthorised);
    }

    private static void DisablesRedemption() =>
        Expect(Subscription() with
        {
            RedeemCredit = true,
            Authorisation = new() { SubscriptionInference = true, CreditRedemption = true }
        }, BudgetReasonCode.CreditRedemptionDisabled);

    private static void ValidatesNumericInputs()
    {
        var request = Subscription();
        BudgetEvaluationRequest[] invalid =
        [
            request with { Policy = new() { MinimumSubscriptionRemainingPercent = -1 } },
            request with { Policy = new() { MinimumSubscriptionRemainingPercent = 101 } },
            request with { Policy = new() { MaximumQuotaAge = TimeSpan.FromTicks(-1) } },
            request with { Policy = new() { MaximumTotalTokens = -1 } },
            request with { Policy = new() { MaximumDuration = TimeSpan.FromTicks(-1) } },
            request with { Policy = new() { MaximumAttempts = -1 } },
            request with { Policy = new() { MaximumAdditionalUsageCredits = -1m } },
            request with { Estimate = new() { Attempts = 0 } },
            request with { Estimate = new() { Attempts = -1 } },
            request with { AttemptsAlreadyUsed = -1 },
            request with { Estimate = new() { InputTokens = -1 } },
            request with { Estimate = new() { OutputTokens = -1 } },
            request with { Estimate = new() { Duration = TimeSpan.FromTicks(-1) } },
            request with { Estimate = new() { AdditionalUsageCredits = -1m } },
            request with { LocalComputeSlotsAvailable = -1 },
            Metered() with { Estimate = new() { MeteredSpend = new(-1m, "USD") } },
            Metered() with { Estimate = new() { MeteredSpend = new(1m, "usd") } },
            Prepaid() with { PrepaidBalance = new(-1m, "USD") },
            Metered() with { Policy = new() { MonetaryLimits = [Limit(MonetaryBudgetScope.Global, remaining: -1m)] } },
            Metered() with { Policy = new() { MonetaryLimits = [Limit(MonetaryBudgetScope.Global, remaining: 11m)] } },
            Metered() with { Policy = new() { MonetaryLimits =
                [Limit(MonetaryBudgetScope.Global), Limit(MonetaryBudgetScope.Global)] } }
        ];
        foreach (var item in invalid)
            Expect(item, BudgetReasonCode.InvalidInput);

        Expect(WithMainBucket(MainBucket(-1)), BudgetReasonCode.QuotaInvalid);
        Expect(WithMainBucket(MainBucket(101)), BudgetReasonCode.QuotaInvalid);
        Expect(WithMainBucket(MainBucket() with { Secondary = new(5, 0, null) }), BudgetReasonCode.QuotaInvalid);
        Expect(WithMainBucket(MainBucket() with { Secondary = new(5, long.MaxValue, null) }), BudgetReasonCode.QuotaInvalid);
        Expect(WithMainBucket(MainBucket() with { Credits = new(-2m, true, false) }), BudgetReasonCode.QuotaInvalid);
    }

    private static void RejectsArithmeticOverflow()
    {
        Expect(Subscription() with { Estimate = new() { InputTokens = long.MaxValue, OutputTokens = 1 } },
            BudgetReasonCode.ArithmeticOverflow);
        Expect(Subscription() with { AttemptsAlreadyUsed = int.MaxValue }, BudgetReasonCode.ArithmeticOverflow);
        var maximum = new MonetaryAmount(decimal.MaxValue, "USD");
        Expect(Metered() with
        {
            Estimate = new() { MeteredSpend = maximum },
            Authorisation = MonetaryGrant with { MonetaryCeiling = maximum },
            Policy = new() { MonetaryLimits = [new(new(MonetaryBudgetScope.Global), maximum, decimal.MaxValue)] }
        }, BudgetReasonCode.WithinBudget);
    }

    private static void HardDenialPrecedesDeferral()
    {
        var exhausted = WithMainBucket(MainBucket(100));
        Expect(exhausted with { Authorisation = new() }, BudgetReasonCode.SubscriptionNotAuthorised);
        Expect(exhausted with { AttemptsAlreadyUsed = 1 }, BudgetReasonCode.AttemptLimitExceeded);
        Expect(exhausted with { Authorisation = exhausted.Authorisation with { AdditionalUsageCredits = true },
            Estimate = new() { AdditionalUsageCredits = 1m } }, BudgetReasonCode.UsageCreditCapacityUnavailable);
        Expect(WithMainBucket(MainBucket(100), additional: new() { ["other"] = new(Primary: new(20, 50, Reset),
            SpendControlReached: true) }), BudgetReasonCode.SpendControlReached);
        Expect(exhausted, BudgetReasonCode.SubscriptionCapacityExhausted, BudgetOutcome.Deferred, Reset);
    }

    private static void UsesDeterministicEvaluationTime()
    {
        var request = WithMainBucket(MainBucket(100));
        var first = BudgetPolicyEngine.Evaluate(request);
        Check.Equal(first, BudgetPolicyEngine.Evaluate(request));
        Expect(request with { EvaluationTime = Now.AddSeconds(60) }, BudgetReasonCode.SubscriptionCapacityExhausted,
            BudgetOutcome.Deferred, Reset);
        Expect(request with { EvaluationTime = Now.AddSeconds(61) }, BudgetReasonCode.QuotaStale);
        Expect(request with { EvaluationTime = Now.AddTicks(-1) }, BudgetReasonCode.QuotaInvalid);
    }

    private static void ChecksLocalComputeCapacity()
    {
        var request = new BudgetEvaluationRequest(Provider(ExecutionFunding.Local), new(), new(),
            new() { LocalComputeSlots = 2 }, Now) { LocalComputeSlotsAvailable = 2 };
        Expect(request, BudgetReasonCode.WithinBudget);
        Expect(request with { LocalComputeSlotsAvailable = 0 }, BudgetReasonCode.LocalCapacityInsufficient,
            BudgetOutcome.Deferred);
        Expect(request with { LocalComputeSlotsAvailable = null }, BudgetReasonCode.LocalCapacityUnavailable);
        Expect(request with { Estimate = new() }, BudgetReasonCode.LocalCapacityUnavailable);
    }

    private static void PreservesCodexFundingAndAgentMode()
    {
        var descriptor = CodexProvider.Descriptor;
        Check.Equal(ExecutionFunding.Subscription, descriptor.Funding);
        Check.Equal(true, descriptor.SupportsExecutionMode(ExecutionMode.AgentExecution));
        Check.Equal(false, descriptor.SupportsExecutionMode(ExecutionMode.PureInference));
        var request = Subscription() with { Provider = new(descriptor, true) };
        Expect(request, BudgetReasonCode.WithinBudget);
        Expect(request with { Authorisation = request.Authorisation with { RequireNoUsageCreditConsumption = true } },
            BudgetReasonCode.UsageCreditPreventionUnconfirmed);
    }

    private static async Task EvaluatesBudgetsWithoutInitialisingProviders()
    {
        await using var registry = new ProviderRegistry();
        var registered = Provider(ExecutionFunding.Subscription);
        var calls = 0;
        registry.Register(registered.Capabilities, true, _ =>
        {
            calls++;
            throw new InvalidOperationException("Budget evaluation cannot acquire the provider.");
        });
        var snapshot = registry.ListEnabled().Single();
        Expect(Subscription() with { Provider = snapshot }, BudgetReasonCode.WithinBudget);
        Expect(Subscription() with { Provider = snapshot with { Enabled = false } }, BudgetReasonCode.ProviderDisabled);
        Expect(Subscription() with { Provider = null }, BudgetReasonCode.ProviderNotRegistered);
        Check.Equal(0, calls);
    }

    private static void CheckScope(MonetaryBudgetScope scope, string? id = null)
    {
        Expect(Metered() with { Policy = new() { MonetaryLimits = [Limit(scope, id, remaining: 2m)] } },
            BudgetReasonCode.WithinBudget);
        Expect(Metered() with { Policy = new() { MonetaryLimits = [Limit(scope, id, remaining: 1.99m)] } },
            BudgetReasonCode.MonetaryLimitExceeded, scope: scope);
    }

    private static MonetaryBudgetLimit Limit(MonetaryBudgetScope scope, string? id = null, decimal? remaining = null) =>
        new(new(scope, id), new(10m, "USD"), remaining);

    private static BudgetEvaluationRequest Metered() =>
        new(Provider(ExecutionFunding.MeteredMonetary), new(), MonetaryGrant, new() { MeteredSpend = new(2m, "USD") }, Now)
        {
            ProjectId = "project",
            TaskId = "task"
        };

    private static BudgetEvaluationRequest Prepaid() => Metered() with
    {
        Provider = Provider(ExecutionFunding.PrepaidMonetaryCredit),
        Estimate = new() { PrepaidCreditDebit = new(2m, "USD") },
        PrepaidBalance = new(2m, "USD")
    };

    private static BudgetEvaluationRequest Subscription() => WithMainBucket(MainBucket());

    private static RateLimitBucket MainBucket(int usedPercent = 50) =>
        new("shared", Primary: new(usedPercent, 300, Reset), SpendControlReached: false);

    private static BudgetEvaluationRequest WithMainBucket(RateLimitBucket main, bool? ordinary = true,
        DateTimeOffset? observed = null, Dictionary<string, RateLimitBucket>? additional = null) =>
        new(Provider(ExecutionFunding.Subscription), new(), new() { SubscriptionInference = true }, new(), Now)
        {
            SubscriptionQuota = new(new(ordinary, main,
                additional?.ToImmutableDictionary(StringComparer.Ordinal) ?? ImmutableDictionary<string, RateLimitBucket>.Empty,
                null), observed ?? Now)
        };

    private static ProviderRegistration Provider(ExecutionFunding funding, string id = "fake",
        CapabilitySupport prevention = CapabilitySupport.Unknown) =>
        new(new(id, ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty
            .Add(ExecutionMode.AgentExecution, CapabilitySupport.Supported),
            CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown,
            CapabilitySupport.Unknown, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
            ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty)
        {
            Funding = funding,
            PreventsAdditionalUsageCredits = prevention
        }, true);

    private static void Expect(BudgetEvaluationRequest request, BudgetReasonCode reason,
        BudgetOutcome outcome = BudgetOutcome.Denied, DateTimeOffset? reconsideration = null,
        MonetaryBudgetScope? scope = null)
    {
        if (reason == BudgetReasonCode.WithinBudget)
            outcome = BudgetOutcome.Allowed;
        var result = BudgetPolicyEngine.Evaluate(request);
        Check.Equal(outcome, result.Outcome);
        Check.Equal(reason, result.Reason);
        Check.Equal(reconsideration, result.EarliestReconsideration);
        Check.Equal(scope, result.Scope);
    }
}
