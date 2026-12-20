using System.Collections.Immutable;

namespace Confluxor.Core;

public sealed record RouteIdentity(string ProviderId, string Model, string? ReasoningEffort = null);

/// <summary>Trusted snapshot for an exact route and the task payload under consideration.</summary>
public sealed record RouteSnapshot(RouteIdentity Route, string Version, DateTimeOffset ObservedAt,
    bool OperatorAllowed, bool PayloadDisclosureAllowed, bool Healthy, bool ModelAvailable,
    EstimatedExecutionResources Estimate)
{
    public MonetaryApiCreditBalance? PrepaidBalance { get; init; }
    public SubscriptionQuotaEvidence? SubscriptionQuota { get; init; }
    public int? LocalComputeSlotsAvailable { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? StableBinding { get; init; }
}

/// <summary>One reviewed observation produced from an independent check on a comparable fixture.</summary>
public sealed record ReviewedRouteObservation(RouteIdentity Route, string FixtureId, string ReviewVersion,
    DateTimeOffset ReviewedAt, bool VerifiedPass, TimeSpan Latency, long TotalTokens);

public sealed record RouteComparison(string Version, string TaskClass, ExecutionMode Mode,
    ImmutableArray<string> FixtureIds, ImmutableArray<ReviewedRouteObservation> Observations);

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<RoutePriority>))]
public enum RoutePriority { Weighted, Quality, Latency, MaximumCost, Privacy, Local, Provider }

public sealed record RoutingPreferences(string Version)
{
    public RoutePriority Priority { get; init; }
    public string? PreferredProvider { get; init; }
    public bool SubscriptionFirst { get; init; }
    public int QualityWeight { get; init; } = 8;
    public int LatencyWeight { get; init; } = 1;
    public int TokenWeight { get; init; } = 1;
    public TimeSpan LatencyTarget { get; init; } = TimeSpan.FromSeconds(10);
    public long TokenTarget { get; init; } = 2000;
    public TimeSpan MaximumSnapshotAge { get; init; } = TimeSpan.FromMinutes(1);
    public TimeSpan MaximumReviewAge { get; init; } = TimeSpan.FromDays(30);
    public int MinimumReviewedFixtures { get; init; } = 2;
}

/// <summary>Trusted caller evaluates one task against its payload-specific snapshots and offline comparison.</summary>
public sealed record RoutingRequest(string TaskId, string TaskClass, DateTimeOffset EvaluationTime,
    TaskExecutionRequirements Requirements, ExecutionAuthorisation Authorisation,
    BudgetPolicy Budget, SpendingAuthorisation Spending, RoutingPreferences Preferences,
    ImmutableArray<RouteSnapshot> Candidates, RouteComparison Comparison)
{
    public string? ProjectId { get; init; }
    public string? WorkingDirectory { get; init; }
    public int? AttemptsAlreadyUsed { get; init; } = 0;
    public bool AllowAuthorisedSubscriptionCredits { get; init; }
    public bool IsFallback { get; init; }
    public bool PinnedPersonalSubscription { get; init; }
    public FundingTaskScope? FundingScope { get; init; }
}

public enum RouteGate
{
    Eligible,
    UnregisteredOrDisabled,
    OperatorRestricted,
    DisclosureDenied,
    SnapshotStaleOrFuture,
    ProviderOrModelUnavailable,
    ExecutionPolicy,
    PolicyBindingUnavailable,
    UnsupportedFunding,
    BudgetPolicy
}

public enum RouteEvidenceCoverage { Unavailable, Sparse, Partial, Complete }

public sealed record RouteAssessment(RouteIdentity Route, string SnapshotVersion, RouteGate Gate)
{
    public ExecutionPolicyReasonCode? ExecutionReason { get; init; }
    public BudgetReasonCode? BudgetReason { get; init; }
    public BudgetOutcome? BudgetOutcome { get; init; }
    public DateTimeOffset? EarliestReconsideration { get; init; }
    public ExecutionFunding? Funding { get; init; }
    public InferenceLocation Location { get; init; }
    public decimal? MaximumUsd { get; init; }
    public decimal? ReviewedPassRate { get; init; }
    public decimal? AverageLatencyTicks { get; init; }
    public decimal? AverageTotalTokens { get; init; }
    public RouteEvidenceCoverage Coverage { get; init; }
    public decimal? Score { get; init; }
    public ImmutableArray<string> ReviewVersions { get; init; } = [];
    public int ReviewedFixtures { get; init; }
}

public enum RoutingRationale
{
    NoEligibleRoute, InsufficientComparableEvidence, SubscriptionPreference, OnlyComparableRoute, HigherScore, OrdinalTieBreak, ConfiguredPriority, PinnedPersonalSubscription
}

public sealed record RoutingDecision(string TaskId, string AlgorithmVersion, string PreferencesVersion,
    string ComparisonVersion, DateTimeOffset EvaluatedAt, RoutingRationale Rationale, RouteIdentity? ProposedRoute,
    decimal? ScoreMargin, ImmutableArray<RouteAssessment> Assessments);

/// <summary>Advisory selection. Uses registry declarations and supplied evidence without acquiring a provider.</summary>
public static class EvidenceRouter
{
    public static RoutingDecision Evaluate(ProviderRegistry registry, RoutingRequest request)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(request);
        Validate(request);

        var registrations = registry.ListRegistered().ToDictionary(x => x.Capabilities.ProviderId, StringComparer.Ordinal);
        if (request.PinnedPersonalSubscription)
        {
            var candidate = request.Candidates.Single();
            var registration = registrations.GetValueOrDefault(candidate.Route.ProviderId);
            var assessment = Assess(candidate, registration, request);
            if (registration is not { PersonalProviderManagedSubscription: true } && assessment.Gate == RouteGate.Eligible)
                assessment = assessment with { Gate = RouteGate.UnsupportedFunding };
            var eligible = assessment.Gate == RouteGate.Eligible;
            return new(request.TaskId, "pinned-personal-subscription-v1", request.Preferences.Version, request.Comparison.Version,
                request.EvaluationTime, eligible ? RoutingRationale.PinnedPersonalSubscription : RoutingRationale.NoEligibleRoute,
                eligible ? candidate.Route : null, null, [assessment]);
        }
        var observations = request.Comparison.Observations.ToLookup(x => x.Route);
        var assessments = request.Candidates
            .OrderBy(x => x.Route.ProviderId, StringComparer.Ordinal)
            .ThenBy(x => x.Route.Model, StringComparer.Ordinal)
            .ThenBy(x => x.Route.ReasoningEffort, StringComparer.Ordinal)
            .Select(candidate =>
            {
                var gate = Assess(candidate, registrations.GetValueOrDefault(candidate.Route.ProviderId), request);
                return gate.Gate == RouteGate.Eligible ? Score(gate, observations[candidate.Route], request) : gate;
            }).ToImmutableArray();

        return Rank(request, assessments);
    }

    /// <summary>Compare separately authorized single-route requests. Each monetary grant stays bound to its exact recipient.</summary>
    public static RoutingDecision EvaluateGranted(ProviderRegistry registry, ImmutableArray<RoutingRequest> requests)
    {
        if (requests.IsDefaultOrEmpty) throw new ArgumentException("Expected at least one granted route.");
        var first = requests[0];
        if (requests.Any(r => r.Candidates.Length != 1 || r.TaskId != first.TaskId || r.TaskClass != first.TaskClass ||
            r.Requirements != first.Requirements || r.FundingScope != first.FundingScope ||
            r.EvaluationTime != first.EvaluationTime || r.Preferences != first.Preferences) ||
            requests.Select(r => r.Candidates[0].Route).Distinct().Count() != requests.Length)
            throw new ArgumentException("Route comparisons must share one evaluation scope.");
        var fixtures = requests.SelectMany(r => r.Comparison.FixtureIds).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToImmutableArray();
        var assessed = requests.Select(r => Evaluate(registry, r with { Comparison = r.Comparison with { FixtureIds = fixtures } })
            .Assessments.Single()).OrderBy(a => a.Route.ProviderId, StringComparer.Ordinal)
            .ThenBy(a => a.Route.Model, StringComparer.Ordinal).ToImmutableArray();
        // Bind every route's benchmark version. Sorting and length prefixes make this independent of grant order.
        using var evidence = new MemoryStream();
        using (var writer = new BinaryWriter(evidence, System.Text.Encoding.UTF8, true))
        {
            foreach (var request in requests.OrderBy(r => r.Candidates[0].Route.ProviderId, StringComparer.Ordinal)
                         .ThenBy(r => r.Candidates[0].Route.Model, StringComparer.Ordinal)
                         .ThenBy(r => r.Candidates[0].Route.ReasoningEffort, StringComparer.Ordinal))
            {
                writer.Write(request.Candidates[0].Route.ProviderId);
                writer.Write(request.Candidates[0].Route.Model);
                writer.Write(request.Candidates[0].Route.ReasoningEffort ?? "");
                writer.Write(request.Comparison.Version);
            }
        }
        return Rank(first, assessed) with { AlgorithmVersion = "granted-routing-v2",
            ComparisonVersion = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(evidence.ToArray())) };
    }

    private static RoutingDecision Rank(RoutingRequest request, ImmutableArray<RouteAssessment> assessments)
    {
        var comparable = assessments.Where(x => x.Score.HasValue).ToArray();
        var subscriptionPreferred = request.Preferences.SubscriptionFirst &&
            comparable.Any(x => x.Funding == ExecutionFunding.Subscription) &&
            comparable.Any(x => x.Funding != ExecutionFunding.Subscription);
        var p = request.Preferences;
        var pool = comparable.Where(x => !subscriptionPreferred || x.Funding == ExecutionFunding.Subscription);
        // All primary keys are comparable within this decision. An unknown cost or location never wins on that dimension.
        var ranked = pool.OrderByDescending(x => p.Priority switch
        {
            RoutePriority.Quality => x.ReviewedPassRate,
            RoutePriority.Latency => -x.AverageLatencyTicks,
            RoutePriority.MaximumCost => -x.MaximumUsd,
            RoutePriority.Privacy => x.Location == InferenceLocation.InsideDeployment ? 1m : 0m,
            RoutePriority.Local => x.Funding == ExecutionFunding.Local && x.Location == InferenceLocation.InsideDeployment ? 1m : 0m,
            RoutePriority.Provider => x.Route.ProviderId == p.PreferredProvider ? 1m : 0m,
            _ => 0m
        }).ThenByDescending(x => x.Score).ToArray();
        var first = ranked.FirstOrDefault();
        decimal? margin = ranked.Length > 1 && p.Priority == RoutePriority.Weighted ? first!.Score - ranked[1].Score : null;
        var rationale = first is null
            ? assessments.Any(x => x.Gate == RouteGate.Eligible)
                ? RoutingRationale.InsufficientComparableEvidence : RoutingRationale.NoEligibleRoute
            : subscriptionPreferred ? RoutingRationale.SubscriptionPreference
            : ranked.Length == 1 ? RoutingRationale.OnlyComparableRoute
            : p.Priority != RoutePriority.Weighted ? RoutingRationale.ConfiguredPriority
            : margin == 0 ? RoutingRationale.OrdinalTieBreak : RoutingRationale.HigherScore;
        return new(request.TaskId, "routing-v1", request.Preferences.Version, request.Comparison.Version,
            request.EvaluationTime, rationale, first?.Route, margin, assessments);
    }

    private static RouteAssessment Assess(RouteSnapshot candidate, ProviderRegistration? provider, RoutingRequest request)
    {
        RouteAssessment Result(RouteGate gate) => new(candidate.Route, candidate.Version, gate)
        {
            Funding = provider?.Capabilities.Funding, Location = provider?.Capabilities.InferenceLocation ?? InferenceLocation.Unspecified,
            MaximumUsd = provider?.Capabilities.Funding switch
            {
                ExecutionFunding.Local => 0m,
                ExecutionFunding.Subscription when !request.AllowAuthorisedSubscriptionCredits => 0m,
                ExecutionFunding.MeteredMonetary when candidate.Estimate.MeteredSpend is { CurrencyCode: "USD" } amount => amount.Amount,
                ExecutionFunding.PrepaidMonetaryCredit when candidate.Estimate.PrepaidCreditDebit is { CurrencyCode: "USD" } debit => debit.Amount,
                _ => null
            }
        };

        if (provider is not { Enabled: true })
            return Result(RouteGate.UnregisteredOrDisabled);
        if (!candidate.OperatorAllowed)
            return Result(RouteGate.OperatorRestricted);
        if (!candidate.PayloadDisclosureAllowed)
            return Result(RouteGate.DisclosureDenied);
        if (!Fresh(candidate.ObservedAt, request.EvaluationTime, request.Preferences.MaximumSnapshotAge))
            return Result(RouteGate.SnapshotStaleOrFuture);
        if (!candidate.Healthy || !candidate.ModelAvailable)
            return Result(RouteGate.ProviderOrModelUnavailable);

        var policy = ExecutionPolicy.Evaluate(provider, request.Requirements, request.Authorisation);
        if (policy.Outcome != ExecutionPolicyOutcome.Allowed)
            return Result(RouteGate.ExecutionPolicy) with { ExecutionReason = policy.Reason.Code };

        var scope = request.Requirements.RequiredAccess;
        var root = scope.WorkspaceRoot ?? request.Authorisation.GrantedAccess.WorkspaceRoot;
        if ((root is not null && !ExecutionPolicy.IsWorkingDirectoryWithin(request.WorkingDirectory, root)) ||
            ((root is not null || !scope.ReadPaths.IsDefaultOrEmpty || !scope.WritePaths.IsDefaultOrEmpty ||
              !scope.McpServers.IsDefaultOrEmpty || !scope.McpTools.IsDefaultOrEmpty ||
              request.Requirements.Enforcement.RequireStructuredOutput) &&
             provider.Capabilities.PolicyBoundExecution != CapabilitySupport.Supported))
            return Result(RouteGate.PolicyBindingUnavailable);

        var funding = provider.Capabilities.Funding;
        var monetary = MonetaryExecutionPolicy.IsMonetary(funding);
        if (funding is not (ExecutionFunding.Local or ExecutionFunding.Subscription) &&
            (!monetary || request.Spending.MonetaryRoute is not { } grant ||
                request.FundingScope != new FundingTaskScope(grant.Workspace, grant.Member, grant.WorkId, grant.Revision) ||
                !MonetaryExecutionPolicy.Allowed(provider, request.TaskId, candidate.Route, request.Spending,
                candidate.Estimate, request.EvaluationTime)) ||
            (funding == ExecutionFunding.Subscription && !provider.Capabilities.SupportsSubscriptionQuota && !provider.PersonalProviderManagedSubscription))
            return Result(RouteGate.UnsupportedFunding);

        var spending = request.Spending;
        if (provider.PersonalProviderManagedSubscription && (request.Candidates.Length != 1 || request.IsFallback ||
            candidate.Version != provider.CommittedDispatchQualification))
            return Result(RouteGate.UnsupportedFunding);
        if (funding == ExecutionFunding.Subscription && !provider.PersonalProviderManagedSubscription)
        {
            if (request.AllowAuthorisedSubscriptionCredits && spending.AdditionalUsageCredits)
            {
                if ((request.IsFallback || request.Candidates.Length > 1) && !spending.PaidFallback)
                    return Result(RouteGate.BudgetPolicy) with { BudgetReason = BudgetReasonCode.PaidFallbackNotAuthorised,
                        BudgetOutcome = BudgetOutcome.Denied };
                if (spending.UsageCreditRoute?.Scope != request.FundingScope ||
                    !SubscriptionCreditExecutionPolicy.Allowed(provider, request.TaskId, candidate.Route, spending,
                        request.Budget, candidate.Estimate, request.EvaluationTime))
                    return Result(RouteGate.UnsupportedFunding);
            }
            else spending = spending with { RequireNoUsageCreditConsumption = true, AdditionalUsageCredits = false };
        }
        var budget = BudgetPolicyEngine.Evaluate(new(provider, request.Budget, spending, candidate.Estimate, request.EvaluationTime)
        {
            ProjectId = request.ProjectId, TaskId = request.TaskId, AttemptsAlreadyUsed = request.AttemptsAlreadyUsed,
            SubscriptionQuota = candidate.SubscriptionQuota, LocalComputeSlotsAvailable = candidate.LocalComputeSlotsAvailable,
            PrepaidBalance = candidate.PrepaidBalance,
            IsFallback = request.IsFallback || monetary && request.Candidates.Length > 1
        });
        return budget.Outcome == BudgetOutcome.Allowed && request.Budget.MaximumDuration != TimeSpan.Zero
            ? Result(RouteGate.Eligible)
            : Result(RouteGate.BudgetPolicy) with
            {
                BudgetReason = budget.Outcome == BudgetOutcome.Allowed ? BudgetReasonCode.DurationLimitExceeded : budget.Reason,
                BudgetOutcome = budget.Outcome == BudgetOutcome.Allowed ? BudgetOutcome.Denied : budget.Outcome,
                EarliestReconsideration = budget.EarliestReconsideration
            };
    }

    private static RouteAssessment Score(RouteAssessment assessment, IEnumerable<ReviewedRouteObservation> observations,
        RoutingRequest request)
    {
        var preferences = request.Preferences;
        var comparable = observations.Where(x => Fresh(x.ReviewedAt, request.EvaluationTime, preferences.MaximumReviewAge))
            .OrderBy(x => x.FixtureId, StringComparer.Ordinal).ToArray();
        var coverage = comparable.Length == 0 ? RouteEvidenceCoverage.Unavailable
            : comparable.Length < preferences.MinimumReviewedFixtures ? RouteEvidenceCoverage.Sparse
            : comparable.Length < request.Comparison.FixtureIds.Length ? RouteEvidenceCoverage.Partial
            : RouteEvidenceCoverage.Complete;
        // Rank on the entire fixed fixture set to avoid promoting selectively observed routes.
        decimal? score = coverage == RouteEvidenceCoverage.Complete
            ? comparable.Average(x =>
                (x.VerifiedPass ? preferences.QualityWeight : 0) +
                preferences.LatencyWeight * Math.Min(1m, (decimal)preferences.LatencyTarget.Ticks / Math.Max(1, x.Latency.Ticks)) +
                preferences.TokenWeight * Math.Min(1m, (decimal)preferences.TokenTarget / Math.Max(1, x.TotalTokens)))
            : null;
        return assessment with
        {
            ReviewedPassRate = score.HasValue ? comparable.Average(x => x.VerifiedPass ? 1m : 0m) : null,
            AverageLatencyTicks = score.HasValue ? comparable.Average(x => (decimal)x.Latency.Ticks) : null,
            AverageTotalTokens = score.HasValue ? comparable.Average(x => (decimal)x.TotalTokens) : null,
            Coverage = coverage, Score = score, ReviewedFixtures = comparable.Length,
            ReviewVersions = comparable.Select(x => x.ReviewVersion).Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal).ToImmutableArray()
        };
    }

    private static bool Fresh(DateTimeOffset observed, DateTimeOffset evaluated, TimeSpan maximumAge) =>
        observed <= evaluated && evaluated - observed <= maximumAge;

    private static void Validate(RoutingRequest request)
    {
        var p = request.Preferences;
        var c = request.Comparison;
        if (string.IsNullOrWhiteSpace(request.TaskId) || string.IsNullOrWhiteSpace(request.TaskClass) ||
            string.IsNullOrWhiteSpace(p.Version) || string.IsNullOrWhiteSpace(c.Version) ||
            c.TaskClass != request.TaskClass || c.Mode != request.Requirements.Mode ||
            p.MinimumReviewedFixtures <= 0 || p.MaximumReviewAge <= TimeSpan.Zero ||
            p.MaximumSnapshotAge <= TimeSpan.Zero || p.LatencyTarget <= TimeSpan.Zero || p.TokenTarget <= 0 ||
            !Enum.IsDefined(p.Priority) || p.Priority == RoutePriority.Provider && string.IsNullOrWhiteSpace(p.PreferredProvider) ||
            p.QualityWeight < 0 || p.QualityWeight == 0 && p.LatencyWeight == 0 && p.TokenWeight == 0 || p.LatencyWeight < 0 || p.TokenWeight < 0 ||
            request.Candidates.IsDefault || c.FixtureIds.IsDefault || c.Observations.IsDefault ||
            (request.PinnedPersonalSubscription
                ? request.Candidates.Length != 1 || request.IsFallback || !c.FixtureIds.IsEmpty || !c.Observations.IsEmpty
                : c.FixtureIds.IsEmpty))
            throw new ArgumentException("Invalid routing configuration or comparison.", nameof(request));

        var fixtures = c.FixtureIds.ToHashSet(StringComparer.Ordinal);
        if (fixtures.Count != c.FixtureIds.Length || fixtures.Any(string.IsNullOrWhiteSpace) ||
            request.Candidates.Any(x => !ValidRoute(x.Route) || string.IsNullOrWhiteSpace(x.Version) ||
                x.Estimate.Attempts != 1) ||
            request.Candidates.Select(x => x.Route).Distinct().Count() != request.Candidates.Length ||
            c.Observations.Any(x => !ValidRoute(x.Route) || !fixtures.Contains(x.FixtureId) ||
                string.IsNullOrWhiteSpace(x.ReviewVersion) || x.Latency < TimeSpan.Zero || x.TotalTokens < 0) ||
            c.Observations.Select(x => (x.Route, x.FixtureId)).Distinct().Count() != c.Observations.Length)
            throw new ArgumentException("Invalid or ambiguous routing evidence.", nameof(request));
    }

    private static bool ValidRoute(RouteIdentity route) => !string.IsNullOrWhiteSpace(route.ProviderId) &&
        !string.IsNullOrWhiteSpace(route.Model) &&
        (route.ReasoningEffort is null || !string.IsNullOrWhiteSpace(route.ReasoningEffort));
}
