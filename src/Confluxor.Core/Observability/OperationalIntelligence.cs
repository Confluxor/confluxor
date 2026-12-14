using System.Collections.Immutable;
using Confluxor.Core.Context;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Core.Observability;

public sealed record OperationalLimit(string FundingResource, string? Currency, decimal Ceiling, decimal Consumed,
    decimal Held, decimal Available);
public sealed record OperationalEffect(Guid Task, Guid Run, Guid Job, Guid? Dispatch, Guid? Settlement,
    string Role, string Provider, string? Model, string? ModelRevision, string Funding, string State,
    string Reason, decimal? InvocationMaximumUsd, decimal ReservedUsd, decimal HeldUsd, decimal? ActualUsd,
    decimal ReleasedUsd, bool Discrepancy, decimal? Credits, decimal? InputTokens, decimal? OutputTokens,
    decimal? CachedInput, decimal? CacheWrite, decimal? ReasoningOutput, decimal? DurationMs, int Claims,
    string? ProviderOutcome, string? ExecutionMode, decimal? LocalSlots, bool Metered, DateTimeOffset? SettledAt)
{
    public string? QualifiedRuntimeVersion { get; init; }
    public decimal? ReconciliationElapsedMs { get; init; }
    public OperationalEstimate? Estimate { get; init; }
    public string? RepositoryScope { get; init; }
    public string? RepositoryBaseScope { get; init; }
}
public sealed record OperationalCost(string Dimension, string Value, int Effects, decimal KnownUsd, int Unknown,
    decimal ReservedUsd, decimal HeldUsd);
public sealed record OperationalRatio(string Metric, decimal? Numerator, int Denominator, int Eligible, int Unknown,
    decimal? Value, string Basis);
public sealed record OperationalFinance(string Currency, ImmutableArray<OperationalLimit> Limits, decimal ReservedUsd,
    decimal HeldUsd, decimal KnownSettledUsd, int UnknownCharges, decimal UnknownExposureUsd,
    int ReconciliationBacklog, int Discrepancies, decimal ReleasedUsd, ImmutableArray<OperationalCost> Attribution,
    ImmutableArray<OperationalRatio> Efficiency)
{
    public ImmutableArray<OperationalFinancialDay> Trends { get; init; } = [];
    public ImmutableArray<OperationalConsumption> Consumption { get; init; } = [];
    public decimal? FailedRunUsd { get; init; }
    public decimal? RevisionUsd { get; init; }
    public decimal? ReviewUsd { get; init; }
    public decimal? RetryUsd { get; init; }
    public int UnattributableRetriedJobs { get; init; }
    public decimal? MaximumMinusActualUsd { get; init; }
    public OperationalEstimateSummary? SpendingEstimate { get; init; }
    public int MeasuredReconciliations { get; init; }
    public decimal? ReconciliationP50Ms { get; init; }
    public decimal? ReconciliationP95Ms { get; init; }
}
public sealed record OperationalQuality(bool Suppressed, ImmutableArray<OperationalRatio> Metrics)
{
    public ImmutableArray<OperationalQualityDay> Trends { get; init; } = [];
    public int? InfoFindings { get; init; }
    public int? WarningFindings { get; init; }
    public int? ErrorFindings { get; init; }
}
public sealed record OperationalFinancialDay(DateOnly AdmissionDayUtc, int DispatchIntents, decimal KnownSettledUsd,
    int UnknownCharges, decimal? InputTokens, decimal? OutputTokens, int InputCoverage, int OutputCoverage);
public sealed record OperationalQualityDay(DateOnly AdmissionDayUtc, bool Suppressed, int? AdmittedBuilds, int? Verified,
    int? FailedVerification, int? UnknownVerification, int? FirstPassVerified, int? Revised, int? Clarified);
public sealed record OperationalConsumption(string Funding, int DispatchIntents, decimal? InputTokens, decimal? OutputTokens,
    decimal? CachedInput, decimal? CacheWriteInput, decimal? ReasoningOutput, decimal? AdditionalCredits, decimal? LocalSlots,
    int InputCoverage, int OutputCoverage);
public sealed record OperationalComparison(string Cohort, string Provider, string Model, string ModelRevision,
    int Attempts, int Unknown, decimal? MeanUsd, decimal? MeanOutputTokens, decimal? P50Ms, decimal? P95Ms,
    int Verified, int FailedVerification);
public sealed record OperationalIntelligenceReport(int Version, DateTimeOffset WindowStart, DateTimeOffset WindowEnd,
    OperationalFinance Finance, OperationalQuality Quality, ImmutableArray<OperationalComparison> Comparisons,
    ImmutableArray<OperationalEffect> Effects);

/// <summary>Read projection. Callers authorize the workspace and task before acquiring the snapshot.</summary>
public static partial class OperationalIntelligence
{
    private sealed record Work(Guid Task, Guid Run, Guid Requester, string Role, ScheduledJob Job, ScheduledStepInputs Inputs,
        bool Question, bool Answered, RecordedSettlement[] Receipts);
    private sealed record Entry(Work Work, OperationalEffect Effect);
    private sealed record Build(Work Parent, bool Generated, bool? Verified, bool Revised, bool Reviewed,
        bool Question, bool Answered, bool Failed, bool Published);

    public static OperationalIntelligenceReport Project(SchedulingSnapshot snapshot, Guid workspace,
        DateTimeOffset from, DateTimeOffset until, Guid? task = null, Guid? requester = null,
        IReadOnlyDictionary<Guid, ExecutionRecord>? executions = null, IReadOnlyList<OperationalReviewEvidence>? reviews = null,
        IReadOnlyDictionary<Guid, bool>? intentVerification = null)
    {
        if (workspace == Guid.Empty || task == Guid.Empty || requester == Guid.Empty || until <= from ||
            until - from > TimeSpan.FromDays(93) || from.Offset != TimeSpan.Zero || until.Offset != TimeSpan.Zero)
            throw new ArgumentException("Invalid operational report scope or window.");

        var checks = snapshot.Clarifications.Where(c => c.Inputs.MembershipRevision.HasValue && c.Inputs.Authority.Scope.Workspace == workspace.ToString("D") &&
            (task is null || c.Inputs.Authority.Scope.Task == task.Value.ToString("D")) &&
            (requester is null || c.Inputs.Authority.Requester == requester)).ToLookup(c => c.JobId);
        var receipts = snapshot.Settlements.ToLookup(s => s.Evidence.JobId);
        var accountIndex = snapshot.Accounts.ToDictionary(a => a.Definition.Id);
        var reservations = snapshot.Reservations.ToLookup(r => r.JobId);
        var work = new List<Work>();
        foreach (var job in snapshot.Jobs)
        {
            var checkpoints = checks[job.Work.Id];
            var admission = checkpoints.FirstOrDefault(c => c.Kind == ClarificationEventKind.Registered);
            if (admission?.Inputs.EngineeringPolicyDigest is null ||
                !Guid.TryParse(admission.Inputs.Authority.Scope.Task, out var sourceTask)) continue;
            var checkpoint = checkpoints.MaxBy(c => c.Version)!.Inputs;
            var role = checkpoint.Definition?.Mode.ToString() ?? "Unknown";
            var run = job.Work.Id;
            if (job.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal))
            {
                var parts = job.Work.WorkReference.Split(':');
                if (parts.Length != 5 || !Guid.TryParseExact(parts[1], "N", out run) ||
                    !EngineeringStageGraph.Roles(true).Contains(parts[3])) continue;
                role = parts[3];
            }

            work.Add(new(sourceTask, run, checkpoint.Authority.Requester, role, job, checkpoint,
                checkpoints.Any(c => c.Kind == ClarificationEventKind.Opened),
                checkpoints.Any(c => c.Kind == ClarificationEventKind.Answered),
                receipts[job.Work.Id].OrderBy(s => s.RecordedAt).ThenBy(s => s.Evidence.Id).ToArray()));
        }

        var parents = work.Where(w => w.Run == w.Job.Work.Id && w.Job.EnqueuedAt >= from && w.Job.EnqueuedAt < until)
            .ToDictionary(w => w.Run);
        var scoped = work.Where(w => parents.TryGetValue(w.Run, out var parent) &&
            parent.Task == w.Task && parent.Requester == w.Requester && parent.Job.Work.WorkVersion == w.Job.Work.WorkVersion).ToArray();
        if (scoped.Length > 4096) throw new InvalidOperationException("Narrow the operational report window.");
        var estimates = EstimateDispatches(work, scoped, checks, workspace);
        var repositories = RepositoryScopes(snapshot, workspace, parents);
        var entries = scoped.Select(w =>
        {
            var job = w.Job;
            var runtime = job.DispatchId is { } dispatch ? executions?.GetValueOrDefault(dispatch) : null;
            if (runtime?.TaskId != job.Work.TaskId || runtime?.ProjectId != job.Work.ProjectId ||
                runtime?.ProviderId != job.Work.ProviderId) runtime = null;
            var completion = runtime?.Completion;
            var paid = job.Work.Funding is ExecutionFunding.MeteredMonetary or ExecutionFunding.PrepaidMonetaryCredit;
            var kind = job.Work.Funding == ExecutionFunding.PrepaidMonetaryCredit ? ResourceKind.PrepaidDebit : ResourceKind.MonetarySpend;
            var resource = new ResourceKey(kind, "USD");
            // One constraint per epoch. The workspace account is common to all V03 commercial team effects.
            // Earlier ledgers can have only the provider or global account. Never add parallel constraints.
            var holds = reservations[job.Work.Id].Select(r => (Row: r, Account: accountIndex[r.AccountId].Definition))
                .Where(r => paid && r.Account.Resource == resource).GroupBy(r => r.Row.Epoch)
                .Select(g => g.OrderByDescending(r => r.Account.WorkspaceFundingOwner == workspace)
                    .ThenByDescending(r => r.Account.Scope == CapacityScope.Provider).ThenBy(r => r.Account.Id).First().Row).ToArray();
            var terminal = w.Receipts.LastOrDefault(s => s.Evidence.TerminalConfirmed);
            decimal? Observation(ResourceKind k, string? currency = null) => w.Receipts
                .Where(s => s.Evidence.TerminalConfirmed).SelectMany(s => s.Evidence.Observations)
                .LastOrDefault(o => o.Resource == new ResourceKey(k, currency) && o.Amount.HasValue)?.Amount;
            var cost = paid ? Observation(kind, "USD") : (decimal?)null;
            var reserved = holds.Sum(r => r.Reserved);
            var held = holds.Sum(r => r.Held);
            var discrepancy = paid && cost.HasValue && (holds.All(r => !r.Actual.HasValue) ||
                cost != holds.Sum(r => r.Actual ?? 0) || cost > reserved);
            var usage = completion?.Consumption.Tokens;
            var context = w.Inputs.ContextReceipt;
            // Both receipts use the same scheduler transaction clock. Omit inverted timestamps and cases
            // entered via lease recovery where no earlier unresolved settlement observation exists.
            var firstUnresolved = w.Receipts.FirstOrDefault(s => !s.Evidence.TerminalConfirmed ||
                s.Evidence.Observations.Any(o => !o.Amount.HasValue));
            decimal? reconciliationMs = job.State == ScheduledState.Completed && firstUnresolved != null &&
                terminal != null && firstUnresolved.Evidence.Id != terminal.Evidence.Id && firstUnresolved.RecordedAt <= terminal.RecordedAt
                ? (terminal.RecordedAt - firstUnresolved.RecordedAt).Ticks / (decimal)TimeSpan.TicksPerMillisecond : null;
            return new Entry(w, new(w.Task, w.Run, job.Work.Id, job.DispatchId, terminal?.Evidence.Id, w.Role,
                job.Work.ProviderId, context?.Model, context?.ModelRevision, job.Work.Funding.ToString(),
                job.State.ToString(), job.Reason.ToString(), paid ? job.Work.Resources.FirstOrDefault(r => r.Resource == resource)?.Amount : null,
                reserved, held, cost, holds.Sum(r => Math.Max(0, r.Reserved - r.Held - (r.Actual ?? 0))),
                discrepancy, Observation(ResourceKind.UsageCredits), usage?.InputTokens ?? Observation(ResourceKind.InputTokens),
                usage?.OutputTokens ?? Observation(ResourceKind.OutputTokens), usage?.CachedInputTokens, usage?.CacheWriteInputTokens,
                usage?.ReasoningOutputTokens, completion?.CoordinationDuration?.Ticks / (decimal)TimeSpan.TicksPerMillisecond,
                job.Claims, completion?.ProviderStatus?.ToString(), runtime?.Mode.ToString(), completion?.Consumption.LocalComputeSlots,
                paid, terminal?.RecordedAt)
            {
                QualifiedRuntimeVersion = context?.QualifiedRuntimeVersion, ReconciliationElapsedMs = reconciliationMs,
                Estimate = estimates.GetValueOrDefault(job.Work.Id),
                RepositoryScope = repositories.GetValueOrDefault(w.Run)?.Repository,
                RepositoryBaseScope = repositories.GetValueOrDefault(w.Run)?.Base
            });
        }).ToArray();

        var byRun = entries.ToLookup(e => e.Work.Run);
        var reviewRows = (reviews ?? []).Where(r => r.Workspace == workspace && r.Valid &&
            parents.TryGetValue(r.Run, out var parent) && r.Task == parent.Task &&
            byRun[r.Run].Any(e => e.Work.Role is "review" or "review-revision" && e.Effect.Dispatch == r.Dispatch))
            .DistinctBy(r => r.Dispatch).ToArray();
        var builds = parents.Values.Where(w => w.Role == nameof(WorkflowMode.Build)).Select(w =>
        {
            var children = byRun[w.Run];
            var generated = children.Any(e => e.Work.Role == "author");
            bool? verified = !generated ? null : w.Receipts.Any(s => s.Evidence.TerminalConfirmed &&
                s.Evidence.EvidenceReference.StartsWith("v02-verification-failed:", StringComparison.Ordinal)) ? false :
                w.Receipts.Any(s => s.Evidence.TerminalConfirmed &&
                s.Evidence.EvidenceReference.StartsWith("t04-candidate:", StringComparison.Ordinal)) ? true : null;
            var directFailure = false;
            if (intentVerification is not null && intentVerification.TryGetValue(w.Run, out var protectedResult))
            {
                verified = protectedResult;
                directFailure = !protectedResult;
            }
            var publication = snapshot.DraftIntents.Any(i => i.Manifest.Workspace == workspace && i.Manifest.Task == w.Task &&
                i.Manifest.Run == w.Run && snapshot.DraftEvents.Any(e => e.Digest == i.Digest && e.Receipt is not null));
            return new Build(w, generated, verified, children.Any(e => e.Work.Role == "author-revision" && e.Effect.Dispatch.HasValue),
                verified.HasValue, children.Any(e => e.Work.Question), children.Any(e => e.Work.Answered),
                directFailure || w.Job.State == ScheduledState.Rejected || w.Job.State == ScheduledState.Completed && w.Job.Reason != SchedulingReason.None, publication);
        }).ToArray();
        var effects = entries.Select(e => e.Effect).ToArray();
        var limits = requester is null && task is null ? snapshot.Accounts.Where(a => a.Definition.WorkspaceFundingOwner == workspace)
            .Select(a => new OperationalLimit(a.Definition.Resource.Kind.ToString(), a.Definition.Resource.Currency,
                a.EffectiveLimit, a.Consumed, a.Reserved, Math.Max(0, a.EffectiveLimit - a.Consumed - a.Reserved))).ToImmutableArray() : [];
        var paidEffects = effects.Where(e => e.Metered).ToArray();
        var unknown = paidEffects.Count(e => !e.ActualUsd.HasValue && (e.Dispatch.HasValue || e.HeldUsd > 0));
        var known = paidEffects.Sum(e => e.ActualUsd ?? 0);
        var attribution = new List<OperationalCost>();
        Group("provider", e => e.Provider);
        Group("model", e => e.Model ?? "unknown");
        Group("repository", e => e.RepositoryScope ?? "unbound");
        Group("repository-base", e => e.RepositoryBaseScope ?? "unbound");
        Group("model-revision", e => e.ModelRevision ?? "unknown");
        Group("role", e => e.Role);
        Group("funding", e => e.Funding);
        Group("admission-day-utc", e => parents[e.Run].Job.EnqueuedAt.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        void Group(string dimension, Func<OperationalEffect, string> key)
        {
            attribution.AddRange(paidEffects.GroupBy(key).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new OperationalCost(dimension, g.Key, g.Count(), g.Sum(e => e.ActualUsd ?? 0),
                    g.Count(e => e.ActualUsd is null && (e.Dispatch.HasValue || e.HeldUsd > 0)), g.Sum(e => e.ReservedUsd), g.Sum(e => e.HeldUsd))));
        }
        var invoked = entries.Where(e => e.Effect.Dispatch.HasValue && e.Work.Role != "Build").ToArray();
        OperationalRatio Spend(string metric, int denominator, string basis) =>
            Ratio(metric, unknown == 0 ? known : null, denominator, parents.Count, unknown, basis);
        var approvedRuns = snapshot.DraftIntents.Where(i => i.Manifest.Workspace == workspace && parents.TryGetValue(i.Manifest.Run, out var parent)
            && i.Manifest.Task == parent.Task && i.Manifest.TaskRevision == parent.Job.Work.WorkVersion && i.Manifest.RequiredChecks.Length > 0)
            .Select(i => i.Manifest.Run).Distinct().Count();
        var failedIds = builds.Where(b => b.Failed).Select(b => b.Parent.Run).ToHashSet();
        decimal? CompleteCost(IEnumerable<OperationalEffect> rows)
        {
            var commercial = rows.Where(e => e.Metered && (e.Dispatch.HasValue || e.HeldUsd > 0)).ToArray();
            return commercial.Any(e => e.ActualUsd is null) ? null : commercial.Sum(e => e.ActualUsd);
        }
        decimal? CoveredSum(IEnumerable<decimal?> measurements)
        {
            var amounts = measurements.ToArray();
            return amounts.Length == 0 || amounts.Any(a => a is null) ? null : amounts.Sum();
        }
        var reconciliationTimes = effects.Where(e => e.ReconciliationElapsedMs.HasValue)
            .Select(e => e.ReconciliationElapsedMs!.Value).Order().ToArray();
        var finance = new OperationalFinance("USD", limits, paidEffects.Sum(e => e.ReservedUsd), paidEffects.Sum(e => e.HeldUsd),
            known, unknown, paidEffects.Where(e => e.State == nameof(ScheduledState.ReconciliationRequired)).Sum(e => e.HeldUsd),
            effects.Count(e => e.State == nameof(ScheduledState.ReconciliationRequired)), paidEffects.Count(e => e.Discrepancy),
            paidEffects.Sum(e => e.ReleasedUsd), attribution.ToImmutableArray(),
            [Spend("usd-per-dispatched-workflow",invoked.Select(e => e.Work.Run).Distinct().Count(),"All known commercial charges in admission cohort / distinct runs with provider dispatch intent"),
             Spend("usd-per-verified-candidate",builds.Count(b => b.Verified == true),"All cohort charges including failed and open work / generated candidates passing mandatory checks"),
             Spend("usd-per-approved-draft",approvedRuns,"All cohort charges including unsuccessful work / runs explicitly approved for exact draft publication"),
             Spend("usd-per-provider-dispatch",invoked.Length,"All cohort charges / materialized provider dispatch intents")])
        {
            SpendingEstimate = SummarizeEstimates(paidEffects),
            MeasuredReconciliations = reconciliationTimes.Length,
            ReconciliationP50Ms = Quantile(reconciliationTimes,.5m),
            ReconciliationP95Ms = Quantile(reconciliationTimes,.95m),
            Trends = entries.GroupBy(e => DateOnly.FromDateTime(parents[e.Work.Run].Job.EnqueuedAt.UtcDateTime)).OrderBy(g => g.Key)
                .Select(g =>
                {
                    var dispatched = g.Where(e => e.Effect.Dispatch.HasValue && e.Work.Role != "Build").Select(e => e.Effect).ToArray();
                    return new OperationalFinancialDay(g.Key, dispatched.Length, g.Sum(e => e.Effect.ActualUsd ?? 0),
                        g.Count(e => e.Effect.Metered && e.Effect.ActualUsd is null && (e.Effect.Dispatch.HasValue || e.Effect.HeldUsd > 0)),
                        CoveredSum(dispatched.Select(e => e.InputTokens)), CoveredSum(dispatched.Select(e => e.OutputTokens)),
                        dispatched.Count(e => e.InputTokens.HasValue), dispatched.Count(e => e.OutputTokens.HasValue));
                }).ToImmutableArray(),
            FailedRunUsd = CompleteCost(effects.Where(e => failedIds.Contains(e.Run))),
            RevisionUsd = CompleteCost(effects.Where(e => e.Role.EndsWith("-revision", StringComparison.Ordinal))),
            ReviewUsd = CompleteCost(effects.Where(e => e.Role is "review" or "review-revision")),
            RetryUsd = entries.Any(e => e.Effect.Claims > 1 && e.Effect.Metered && e.Effect.Dispatch.HasValue) ? null : CompleteCost(entries.Where(e => e.Work.Inputs.FallbackFrom.HasValue).Select(e => e.Effect)),
            UnattributableRetriedJobs = effects.Count(e => e.Claims > 1 && e.Metered && e.Dispatch.HasValue),
            MaximumMinusActualUsd = CoveredSum(paidEffects.Where(e => e.Dispatch.HasValue).Select(e => e.InvocationMaximumUsd - e.ActualUsd)),
            Consumption = invoked.GroupBy(e => e.Effect.Funding).Select(g => new OperationalConsumption(g.Key, g.Count(),
                CoveredSum(g.Select(e => e.Effect.InputTokens)), CoveredSum(g.Select(e => e.Effect.OutputTokens)),
                CoveredSum(g.Select(e => e.Effect.CachedInput)), CoveredSum(g.Select(e => e.Effect.CacheWrite)),
                CoveredSum(g.Select(e => e.Effect.ReasoningOutput)), CoveredSum(g.Select(e => e.Effect.Credits)),
                CoveredSum(g.Select(e => e.Effect.LocalSlots)), g.Count(e => e.Effect.InputTokens.HasValue),
                g.Count(e => e.Effect.OutputTokens.HasValue))).ToImmutableArray()
        };
        bool suppressed = task is null && (parents.Values.Select(w => w.Task).Distinct().Count() < 5 ||
            parents.Values.Select(w => w.Requester).Distinct().Count() < 3);
        OperationalRatio Rate(string metric, int n, int d, int missing, string basis) => Ratio(metric, n, d, builds.Length, missing, basis);
        var verifications = builds.Count(b => b.Verified.HasValue);
        var decisions = reviewRows.Count(r => r.Disposition != "invalid");
        var reviewAttempts = effects.Count(e => e.Role is "review" or "review-revision" && e.Dispatch.HasValue);
        OperationalRatio Review(string metric, string disposition) => Ratio(metric, reviewRows.Count(r => r.Disposition == disposition),
            decisions, reviewAttempts, reviewAttempts - decisions, "Parsed independent decisions of the selected disposition / all parsed decisions; invalid and absent replies counted as unknown");
        var quality = new OperationalQuality(suppressed, suppressed ? [] :
            [Ratio("provider-response-success",invoked.Count(e=>e.Effect.ProviderOutcome=="Succeeded"),
                invoked.Count(e=>e.Effect.ProviderOutcome!=null),invoked.Length,invoked.Count(e=>e.Effect.ProviderOutcome==null),
                "Succeeded provider status / provider dispatches with a persisted status"),
             Ratio("provider-timeout-rate",invoked.Count(e=>e.Effect.ProviderOutcome=="TimedOut"),
                invoked.Count(e=>e.Effect.ProviderOutcome!=null),invoked.Length,invoked.Count(e=>e.Effect.ProviderOutcome==null),
                "TimedOut provider status / provider dispatches with a persisted status"),
             Review("review-acceptance","accept"),Review("review-rejection","reject"),Review("review-requested-revision","revise"),
             Ratio("invalid-review-reply",reviewRows.Count(r=>r.Disposition=="invalid"),reviewRows.Length,reviewAttempts,reviewAttempts-reviewRows.Length,
             "Explicit invalid parsed replies / recorded review replies"),
             Rate("candidate-evidence",verifications,builds.Length,builds.Length-verifications,"Build runs with committed candidate check receipts / all admitted Build runs"),
             Rate("required-checks-pass",builds.Count(b=>b.Verified==true),verifications,builds.Length-verifications,"All required checks passed / candidates with committed verification"),
             Rate("first-pass-verified",builds.Count(b=>b.Generated && b.Verified==true && !b.Revised),builds.Length,builds.Length-verifications,"First proposal independently reviewed and verified / all admitted Build runs"),
             Rate("revision-dispatch",builds.Count(b=>b.Revised),builds.Length,0,"Runs with an actual revision dispatch / all admitted Build runs"),
             Rate("clarification",builds.Count(b=>b.Question),builds.Length,0,"Runs with a durable opened question / all admitted Build runs"),
             Rate("answered-clarification",builds.Count(b=>b.Answered),builds.Length,0,"Runs with a durable answer / all admitted Build runs"),
             Rate("failed",builds.Count(b=>b.Failed),builds.Length,0,"Runs explicitly rejected or terminal with a failure reason / all admitted Build runs"),
             Rate("cancelled",builds.Count(b=>b.Parent.Job.State==ScheduledState.Cancelled),builds.Length,0,"Cancelled parent / all admitted Build runs"),
             Rate("unobserved-verification",builds.Length-verifications,builds.Length,0,"No qualifying verification receipt / all admitted Build runs"),
             Rate("draft-publication",builds.Count(b=>b.Published),builds.Length,0,"Runs with a confirmed draft publication receipt / all admitted Build runs")])
        {
            Trends = suppressed ? [] : builds.GroupBy(b => DateOnly.FromDateTime(b.Parent.Job.EnqueuedAt.UtcDateTime)).OrderBy(g => g.Key)
                .Select(g => task is null && (g.Select(b => b.Parent.Requester).Distinct().Count() < 3 || g.Select(b => b.Parent.Task).Distinct().Count() < 5)
                    ? new OperationalQualityDay(g.Key, true, null, null, null, null, null, null, null)
                    : new OperationalQualityDay(g.Key, false, g.Count(), g.Count(b => b.Verified == true), g.Count(b => b.Verified == false),
                        g.Count(b => b.Verified is null), g.Count(b => b.Generated && b.Verified == true && !b.Revised), g.Count(b => b.Revised), g.Count(b => b.Question))).ToImmutableArray(),
            InfoFindings = suppressed || reviewRows.Length == 0 ? null : reviewRows.Sum(r => r.Info),
            WarningFindings = suppressed || reviewRows.Length == 0 ? null : reviewRows.Sum(r => r.Warnings),
            ErrorFindings = suppressed || reviewRows.Length == 0 ? null : reviewRows.Sum(r => r.Errors)
        };
        return new(1, from, until, finance, quality, suppressed ? [] : Compare(entries, builds), task.HasValue ? effects.ToImmutableArray() : []);
    }

    public static async Task<OperationalIntelligenceReport> ProjectAsync(SchedulingSnapshot snapshot,
        IOrchestrationPersistence history, Guid workspace, DateTimeOffset from, DateTimeOffset until, Guid? task,
        Guid? requester, CancellationToken token,
        Func<EngineeringIntentExecution, Guid, CancellationToken, Task<EngineeringCandidate?>>? protectedReview = null)
    {
        var scope = snapshot.Clarifications.Where(e => e.Kind == ClarificationEventKind.Registered &&
            e.Inputs.MembershipRevision.HasValue && e.Inputs.EngineeringPolicyDigest is not null && e.Inputs.Authority.Scope.Workspace == workspace.ToString("D") &&
            (!task.HasValue || e.Inputs.Authority.Scope.Task == task.Value.ToString("D")) &&
            (!requester.HasValue || e.Inputs.Authority.Requester == requester)).Select(e => e.JobId).ToHashSet();
        var jobs = snapshot.Jobs.Where(j => scope.Contains(j.Work.Id)).ToArray();
        var parents = jobs.Where(j => j.EnqueuedAt >= from && j.EnqueuedAt < until &&
            !j.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal)).Select(j => j.Work.Id).ToHashSet();
        var tasks = jobs.Where(j => parents.Contains(j.Work.Id)).Select(j => (j.Work.TaskId, j.Work.ProjectId)).Distinct().ToArray();
        if (tasks.Length > 256) throw new InvalidOperationException("Narrow the operational report window.");
        var executions = new Dictionary<Guid, ExecutionRecord>();
        var dispatches = jobs.Where(j => j.DispatchId.HasValue).ToDictionary(j => j.DispatchId!.Value);
        var pages = 0;
        foreach (var (taskId, projectId) in tasks)
        {
            HistoryCursor? cursor = null;
            do
            {
                if (++pages > 256) throw new InvalidOperationException("Narrow the operational report window.");
                var page = await history.ReadExecutionHistoryAsync(taskId, projectId, new(200, cursor), token);
                foreach (var row in page.Items)
                    if (dispatches.TryGetValue(row.ExecutionId, out var job) && row.TaskId == job.Work.TaskId &&
                        row.ProjectId == job.Work.ProjectId && row.ProviderId == job.Work.ProviderId)
                        executions[row.ExecutionId] = row;
                cursor = page.Items.Any(row => row.CreatedAt < from) ? null : page.Next;
            } while (cursor is not null);
        }
        var reviews = history is IOperationalReviewStore decisions
            ? await decisions.ReadReviewsAsync(workspace, parents.ToArray(), token) : ImmutableArray<OperationalReviewEvidence>.Empty;
        var verification = new Dictionary<Guid, bool>();
        if (protectedReview is not null)
        {
            var checkpoints = snapshot.Clarifications.ToLookup(row => row.JobId);
            var settlements = snapshot.Settlements.ToLookup(row => row.Evidence.JobId);
            foreach (var job in jobs.Where(job => parents.Contains(job.Work.Id)))
            {
                var events = checkpoints[job.Work.Id];
                if (job.DispatchId is { } dispatch && IntentBuildActivity.CompletedAuthor(job, executions.GetValueOrDefault(dispatch)) &&
                    events.FirstOrDefault(row => row.Kind == ClarificationEventKind.Registered)?.Inputs is { } registered &&
                    await IntentBuildActivity.ReadVerificationAsync(job, registered,
                        events.LastOrDefault(row => row.Kind == ClarificationEventKind.Dispatched),
                        settlements[job.Work.Id], protectedReview, token) is { } passed)
                    verification.Add(job.Work.Id, passed);
            }
        }
        return Project(snapshot, workspace, from, until, task, requester, executions, reviews, verification);
    }

    private static OperationalRatio Ratio(string metric, decimal? n, int d, int eligible, int unknown, string basis) =>
        new(metric, n, d, eligible, unknown, d > 0 ? n / d : null, basis);

    private static ImmutableArray<OperationalComparison> Compare(Entry[] entries, Build[] builds)
    {
        var outcomes = builds.ToDictionary(b => b.Parent.Run);
        var result = ImmutableArray.CreateBuilder<OperationalComparison>();
        var eligible = entries.Where(e => e.Work.Role == "author" && e.Effect.Dispatch.HasValue &&
            e.Work.Inputs.ContextReceipt is { ComparableAuthorInputSha256.Length: 64, QualifiedRuntimeVersion.Length: > 0 } &&
            e.Effect.Model is not null && e.Effect.ModelRevision is not null && outcomes.ContainsKey(e.Work.Run));
        foreach (var cohort in eligible.GroupBy(e => new
        {
            e.Work.Task,
            e.Work.Job.Work.WorkVersion,
            e.Work.Inputs.ContextReceipt!.RepositoryRevision,
            e.Work.Inputs.ContextReceipt.ComparableAuthorInputSha256,
            Limit = e.Work.Job.Work.Resources.FirstOrDefault(r => r.Resource.Kind == ResourceKind.OutputTokens)?.Amount
        }))
        {
            if (cohort.Key.Limit is null || cohort.Select(e => (e.Effect.Provider, e.Effect.ModelRevision)).Distinct().Count() < 2) continue;
            foreach (var model in cohort.GroupBy(e => (e.Effect.Provider, e.Effect.Model, e.Effect.ModelRevision, e.Effect.QualifiedRuntimeVersion)))
            {
                var rows = model.ToArray();
                var latency = rows.Where(e => e.Effect.DurationMs.HasValue).Select(e => e.Effect.DurationMs!.Value).Order().ToArray();
                var known = rows.Where(e => outcomes[e.Work.Run].Verified.HasValue).ToArray();
                result.Add(new(cohort.Key.ComparableAuthorInputSha256!, model.Key.Provider, model.Key.Model!, model.Key.ModelRevision!,
                    rows.Length, rows.Length - known.Length, rows.All(e => e.Effect.ActualUsd.HasValue) ? rows.Average(e => e.Effect.ActualUsd) : null,
                    rows.All(e => e.Effect.OutputTokens.HasValue) ? rows.Average(e => e.Effect.OutputTokens) : null,
                    Quantile(latency, .50m), Quantile(latency, .95m), known.Count(e => outcomes[e.Work.Run].Verified == true),
                    known.Count(e => outcomes[e.Work.Run].Verified == false)));
            }
        }
        return result.ToImmutable();
    }

    private static decimal? Quantile(decimal[] sorted, decimal fraction) =>
        sorted.Length == 0 ? null : sorted[(int)Math.Ceiling(sorted.Length * fraction) - 1];
}
