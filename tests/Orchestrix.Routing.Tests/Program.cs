using System.Collections.Immutable;
using Orchestrix.Core;

var now = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
await using var registry = new ProviderRegistry();
var alpha = new RouteIdentity("fixture-alpha", "model-1");
var beta = new RouteIdentity("fixture-beta", "model-2");
var subscription = new RouteIdentity("fixture-subscription", "model-5");
var paid = new RouteIdentity("fixture-paid", "model-3");
var unsafeRoute = new RouteIdentity("fixture-unverified", "model-4");
var acquisitionCalls = 0;
Register(alpha);
Register(beta);
Register(subscription, ExecutionFunding.Subscription);
Register(paid, ExecutionFunding.MeteredMonetary);
Register(unsafeRoute, preventiveControls: CapabilitySupport.Unverified);

var fixtures = new[] {
    new Fixture("heading", SyntheticEngineeringTask.DocumentationEdit, "# Setup", "heading present"),
    new Fixture("sort", SyntheticEngineeringTask.DataTransformation, "a,b,c", "rows sorted"),
    new Fixture("sum", SyntheticEngineeringTask.ArithmeticCorrection, "42", "sum confirmed")
};
var comparison = new RouteComparison("synthetic-v1", "small-edits", ExecutionMode.PureInference,
    fixtures.Select(x => x.Id).ToImmutableArray(),
    fixtures.SelectMany(x => new[] { Observe(alpha, x, true), Observe(beta, x, x.Id != "sum"), Observe(paid, x, true) })
        .ToImmutableArray());
var request = new RoutingRequest("synthetic-task", "small-edits", now, new(ExecutionMode.PureInference),
    new() { AllowedModes = [ExecutionMode.PureInference] }, new(), new(), new("preferences-v1"),
    [Snapshot(beta), Snapshot(paid), Snapshot(alpha), Snapshot(unsafeRoute)], comparison);

var verifier = new FixtureVerifier(fixtures);
var coordinator = new SyntheticEngineeringCoordinator(verifier, TimeProvider.System);
var tests = new (string Name, Action Run)[]
{
    ("Rank on independently reviewed outcomes before latency and token efficiency", () =>
    {
        var decision = EvidenceRouter.Evaluate(registry, request);
        Expect(decision.ProposedRoute == alpha && decision.Rationale == RoutingRationale.HigherScore);
        Expect(decision.AlgorithmVersion == "routing-v1" && decision.ComparisonVersion == "synthetic-v1");
        Expect(decision.PreferencesVersion == "preferences-v1" && decision.ScoreMargin > 0);
        var assessed = decision.Assessments.Single(x => x.Route == alpha);
        Expect(assessed.ReviewedFixtures == 3 && assessed.ReviewVersions.Contains("review-v1/sum"));
    }),
    ("New comparison version and ordinal tie are independent of input order", () =>
    {
        var revised = comparison with
        {
            Version = "synthetic-v2",
            Observations = fixtures.SelectMany(x => new[] { Observe(beta, x, true, "review-v2"),
                Observe(alpha, x, true, "review-v2") }).ToImmutableArray()
        };
        var decision = EvidenceRouter.Evaluate(registry, request with { Comparison = revised });
        var reversed = EvidenceRouter.Evaluate(registry, request with
        {
            Candidates = request.Candidates.Reverse().ToImmutableArray(),
            Comparison = revised with { Observations = revised.Observations.Reverse().ToImmutableArray() }
        });
        Expect(decision.ProposedRoute == alpha && decision.ProposedRoute == reversed.ProposedRoute);
        Expect(decision.Rationale == RoutingRationale.OrdinalTieBreak && decision.ScoreMargin == 0);
        Expect(decision.ComparisonVersion == "synthetic-v2");
    }),
    ("Disallow monetary funding, unverified controls, missing disclosure and stale availability", () =>
    {
        var decision = EvidenceRouter.Evaluate(registry, request with
        {
            Candidates = [Snapshot(paid), Snapshot(unsafeRoute),
                Snapshot(alpha) with { PayloadDisclosureAllowed = false },
                Snapshot(beta) with { ObservedAt = now.AddMinutes(-2) }]
        });
        Expect(decision.ProposedRoute is null && decision.Rationale == RoutingRationale.NoEligibleRoute);
        Expect(decision.Assessments.Single(x => x.Route == paid).Gate == RouteGate.UnsupportedFunding);
        Expect(decision.Assessments.Single(x => x.Route == unsafeRoute).Gate == RouteGate.ExecutionPolicy);
        Expect(decision.Assessments.Single(x => x.Route == alpha).Gate == RouteGate.DisclosureDenied);
        Expect(decision.Assessments.Single(x => x.Route == beta).Gate == RouteGate.SnapshotStaleOrFuture);
        Expect(acquisitionCalls == 0);
    }),
    ("Subscription preference is configurable and cannot overcome stale quota", () =>
    {
        var quota = new SubscriptionQuotaEvidence(new(true,
            new(Primary: new(20, 60, now.AddMinutes(20)), SpendControlReached: false),
            ImmutableDictionary<string, RateLimitBucket>.Empty, null), now);
        var candidate = Snapshot(subscription) with { Estimate = new(), SubscriptionQuota = quota };
        var mixed = request with
        {
            Candidates = [Snapshot(alpha), candidate],
            Spending = new() { SubscriptionInference = true },
            Comparison = comparison with
            {
                Version = "synthetic-mixed-v1",
                Observations = comparison.Observations.AddRange(fixtures.Select(x =>
                    Observe(subscription, x, x.Id != "sum")))
            }
        };

        var preferred = EvidenceRouter.Evaluate(registry, mixed with
        { Preferences = new("macos-reference") { SubscriptionFirst = true } });
        var scored = EvidenceRouter.Evaluate(registry, mixed);
        var stale = EvidenceRouter.Evaluate(registry, mixed with
        { Candidates = [Snapshot(alpha), candidate with { SubscriptionQuota = quota with { ObservedAt = now.AddMinutes(-2) } }] });
        Expect(preferred.ProposedRoute == subscription && preferred.Rationale == RoutingRationale.SubscriptionPreference);
        Expect(scored.ProposedRoute == alpha && stale.ProposedRoute == alpha);
        Expect(stale.Assessments.Single(x => x.Route == subscription).BudgetReason == BudgetReasonCode.QuotaStale);
    }),
    ("Record budget deferral and incomparable reviews without guessing", () =>
    {
        var decision = EvidenceRouter.Evaluate(registry, request with
        {
            Candidates = [Snapshot(alpha), Snapshot(beta) with { LocalComputeSlotsAvailable = 0 }],
            Comparison = comparison with
            {
                Observations = [Observe(alpha, fixtures[0], true),
                    Observe(alpha, fixtures[1], true) with { ReviewedAt = now.AddDays(-31) }]
            }
        });
        Expect(decision.ProposedRoute is null && decision.Rationale == RoutingRationale.InsufficientComparableEvidence);
        Expect(decision.Assessments.Single(x => x.Route == alpha).Coverage == RouteEvidenceCoverage.Sparse);
        Expect(decision.Assessments.Single(x => x.Route == beta).BudgetReason == BudgetReasonCode.LocalCapacityInsufficient);
    }),
    ("Synthetic author and reviewer pass independently and hold for review", () =>
    {
        foreach (var fixture in fixtures)
        {
            var result = coordinator.Evaluate(Workflow(fixture));
            Expect(result.Disposition == EngineeringDisposition.AwaitingReview);
            Expect(result.Checks.Length == 2 && result.Checks.All(x => x.Outcome == EngineeringVerificationOutcome.Passed));
            Expect(result.FixtureVersion == "fixture-v1" && result.VerifierVersion == "exact-v1");
        }
    }),
    ("Claimed success cannot replace artifact verification", () =>
    {
        var workflow = Workflow(fixtures[0]);
        var result = coordinator.Evaluate(workflow with
        {
            Submissions = workflow.Submissions.SetItem(0, workflow.Submissions[0] with
            { Artifact = "incorrect", ClaimsSuccess = true })
        });
        Expect(result.Reason == EngineeringReason.VerificationFailed && result.Checks.Length == 1);
    }),
    ("Reviewer disagreement escalates and repeat identity skips verification", () =>
    {
        var workflow = Workflow(fixtures[0]);
        var review = workflow.Submissions[1];
        var failed = coordinator.Evaluate(workflow with
        { Submissions = workflow.Submissions.SetItem(1, review with { Artifact = "incorrect" }) });
        Expect(failed.Disposition == EngineeringDisposition.Escalated && failed.Checks.Length == 2);
        var same = coordinator.Evaluate(workflow with
        { Submissions = workflow.Submissions.SetItem(1, review with { Participant = "author" }) });
        Expect(same.Reason == EngineeringReason.InvalidWorkflow && same.Checks.IsEmpty);
    }),
    ("Deadline interrupts at the independent verification boundary", () =>
    {
        var clock = new FixtureClock();
        var bounded = new SyntheticEngineeringCoordinator(new ExpiringVerifier(clock), clock);
        var receipt = bounded.Evaluate(Workflow(fixtures[0]));
        Expect(receipt.Reason == EngineeringReason.DeadlineExceeded && receipt.Checks.IsEmpty);
    }),
    ("Cancellation and aggregate budget stop the workflow", () =>
    {
        var workflow = Workflow(fixtures[0]);
        var cancelled = coordinator.Evaluate(workflow, new CancellationToken(canceled: true));
        var limited = coordinator.Evaluate(workflow with
        { Budget = workflow.Budget with { MaximumArtifactCharacters = 10 } });
        var steps = coordinator.Evaluate(workflow with
        { Budget = workflow.Budget with { MaximumSubmissions = 1 } });
        Expect(cancelled.Reason == EngineeringReason.CallerCancelled && cancelled.Checks.IsEmpty);
        Expect(limited.Reason == EngineeringReason.ArtifactBudgetExceeded && limited.Checks.IsEmpty);
        Expect(steps.Reason == EngineeringReason.SubmissionBudgetExceeded && steps.Checks.IsEmpty);
    })
};

var failures = 0;
foreach (var (name, run) in tests)
{
    try
    {
        run();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception error)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {name}: {error.Message}");
    }
}

Console.WriteLine($"Passed: {tests.Length - failures}; Failed: {failures}; Skipped: 0");
return failures == 0 ? 0 : 1;

void Register(RouteIdentity route, ExecutionFunding funding = ExecutionFunding.Local,
    CapabilitySupport preventiveControls = CapabilitySupport.Supported)
{
    var capabilities = new ProviderCapabilities(route.ProviderId,
        ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, CapabilitySupport.Supported),
        CapabilitySupport.Unsupported,
        funding == ExecutionFunding.Subscription ? CapabilitySupport.Supported : CapabilitySupport.Unsupported,
        CapabilitySupport.Unsupported, CapabilitySupport.Unsupported, CapabilitySupport.Unsupported, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
        ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty
            .Add(ToolIsolationGuarantee.BlocksExternalDataDisclosure, preventiveControls)
            .Add(ToolIsolationGuarantee.BlocksExternalSideEffects, preventiveControls))
        { Funding = funding, PreventsAdditionalUsageCredits = CapabilitySupport.Supported };
    registry.Register(capabilities, enabled: true, _ =>
    {
        acquisitionCalls++;
        throw new InvalidOperationException("Routing attempted provider acquisition.");
    });
}

RouteSnapshot Snapshot(RouteIdentity route) => new(route, "snapshot-v1", now, true, true, true, true,
    new() { LocalComputeSlots = 1 }) { LocalComputeSlotsAvailable = 1 };

ReviewedRouteObservation Observe(RouteIdentity route, Fixture fixture, bool pass, string review = "review-v1") =>
    new(route, fixture.Id, $"{review}/{fixture.Id}", now, pass, TimeSpan.FromSeconds(1), 100);

static EngineeringWorkflow Workflow(Fixture fixture) => new(fixture.Id, "fixture-v1", fixture.Task,
    new(2, 128, TimeSpan.FromSeconds(10)),
    [new("author", EngineeringRole.Author, fixture.AuthorOutput, false),
     new("reviewer", EngineeringRole.Reviewer, fixture.ReviewerOutput, false)]);

static void Expect(bool condition)
{
    if (!condition)
        throw new InvalidOperationException("Synthetic acceptance assertion failed.");
}

sealed record Fixture(string Id, SyntheticEngineeringTask Task, string AuthorOutput, string ReviewerOutput);

sealed class FixtureVerifier(IEnumerable<Fixture> fixtures) : IEngineeringArtifactVerifier
{
    private readonly Dictionary<string, Fixture> byId = fixtures.ToDictionary(x => x.Id, StringComparer.Ordinal);
    public string Version => "exact-v1";

    public EngineeringVerificationOutcome Verify(EngineeringVerificationInput input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (input.FixtureVersion != "fixture-v1" || !byId.TryGetValue(input.FixtureId, out var fixture) ||
            input.Task != fixture.Task)
            return EngineeringVerificationOutcome.Unavailable;

        var matches = input.Role switch
        {
            EngineeringRole.Author => input.Artifact == fixture.AuthorOutput && input.ReviewedAuthorArtifact is null,
            EngineeringRole.Reviewer => input.Artifact == fixture.ReviewerOutput &&
                input.ReviewedAuthorArtifact == fixture.AuthorOutput,
            _ => false
        };
        return matches ? EngineeringVerificationOutcome.Passed : EngineeringVerificationOutcome.Failed;
    }
}

sealed class FixtureClock : TimeProvider
{
    public long Timestamp { get; set; }
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Timestamp;
}

sealed class ExpiringVerifier(FixtureClock clock) : IEngineeringArtifactVerifier
{
    public string Version => "expiry-v1";

    public EngineeringVerificationOutcome Verify(EngineeringVerificationInput input, CancellationToken cancellationToken)
    {
        clock.Timestamp += TimeSpan.FromSeconds(11).Ticks;
        return EngineeringVerificationOutcome.Passed;
    }
}
