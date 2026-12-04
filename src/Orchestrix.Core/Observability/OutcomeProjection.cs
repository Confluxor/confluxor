using System.Collections.Immutable;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Core.Observability;

/// <summary>Pure, rebuildable v1 metrics. Callers must authorize the input slice and output disclosure.
/// This projection never modifies execution, accounting, grants or outcome evidence.</summary>
public static class OutcomeProjection
{
    public const int MaximumSignals = 100_000;
    public const int MaximumMembershipIntervals = 10_000;

    public static bool Validate(OutcomeSignal signal)
    {
        if (signal.Version != 1 || signal.Workspace == Guid.Empty || signal.Task == Guid.Empty || signal.EventId == Guid.Empty ||
            !Id(signal.Source) || !Utc(signal.OccurredAt) || !Utc(signal.ObservedAt) || signal.OccurredAt > signal.ObservedAt ||
            signal.Run == Guid.Empty || signal.Actor == Guid.Empty || signal.Evidence == Guid.Empty || signal.Supersedes == Guid.Empty ||
            signal.Supersedes == signal.EventId || !Enum.IsDefined(signal.Kind)) return false;
        var count = (signal.Admission is null ? 0 : 1) + (signal.Attempt is null ? 0 : 1) + (signal.Review is null ? 0 : 1) +
            (signal.Intake is null ? 0 : 1) + (signal.Clarification is null ? 0 : 1) + (signal.FollowUp is null ? 0 : 1);
        if (count != 1) return false;
        return signal.Kind switch
        {
            OutcomeSignalKind.Admission => signal.Admission is { } a && signal.Supersedes is null &&
                a.Requester != Guid.Empty && a.OwnerAtIntake != Guid.Empty && Enum.IsDefined(a.Mode) &&
                Enum.IsDefined(a.WorkType) && Enum.IsDefined(a.Risk) && Id(a.Revision) && Template(a.Template),
            OutcomeSignalKind.Attempt => signal.Attempt is { } a && a.Attempt != Guid.Empty &&
                Nonnegative(a.InputTokens, a.OutputTokens, a.CachedInputTokens, a.ReasoningOutputTokens) &&
                (a.Regime is null || Id(a.Regime)) && Enum.IsDefined(a.Semantics) &&
                !(a.Semantics == OutcomeTokenSemantics.CacheIncludedInInput && a.InputTokens.HasValue && a.CachedInputTokens > a.InputTokens) &&
                !(a.OutputTokens.HasValue && a.ReasoningOutputTokens > a.OutputTokens),
            OutcomeSignalKind.Review => signal.Review is { } r && Enum.IsDefined(r.Disposition) && (r.ReviewedMode is null || Enum.IsDefined(r.ReviewedMode.Value)) && r.Submission is > 0 and <= 10000 &&
                (!(r.Disposition is OutcomeDisposition.Accepted or OutcomeDisposition.Rejected || r.MaterialRework) ||
                    r.HumanConfirmed && signal.Actor.HasValue && signal.Evidence.HasValue),
            OutcomeSignalKind.Intake => signal.Intake is { } i && Id(i.Revision) && Enum.IsDefined(i.Readiness) &&
                (i.RubricVersion is null || Id(i.RubricVersion)) && Template(i.Template) &&
                (i.WorkType is null || Enum.IsDefined(i.WorkType.Value)) && (i.Risk is null || Enum.IsDefined(i.Risk.Value)) &&
                (i.Readiness != OutcomeReadiness.Ready || !i.MissingExpectedBehavior && !i.MissingReproducer) &&
                (i.Readiness == OutcomeReadiness.Unknown || i.RubricVersion is not null && signal.Evidence.HasValue),
            OutcomeSignalKind.Clarification => signal.Clarification is { } c && Enum.IsDefined(c.Cause) && Utc(c.StartedAt) &&
                c.StartedAt <= signal.ObservedAt && (c.ResolvedAt is null || Utc(c.ResolvedAt.Value) && c.ResolvedAt >= c.StartedAt && c.ResolvedAt <= signal.ObservedAt) &&
                (c.Cause is not (OutcomeCause.InitialInputGap or OutcomeCause.ConfirmedPolicyViolation) ||
                    c.HumanConfirmed && signal.Actor.HasValue && signal.Evidence.HasValue),
            OutcomeSignalKind.FollowUp => signal.FollowUp is { } f &&
                (f.CompleteThrough is null || Utc(f.CompleteThrough.Value) && f.CompleteThrough <= signal.ObservedAt && signal.Evidence.HasValue) &&
                (f.ConfirmedLinkedRegression != true || f.HumanConfirmed && signal.Actor.HasValue && signal.Evidence.HasValue) &&
                (!f.MissingReproducingTest || f.HumanConfirmed && signal.Evidence.HasValue),
            _ => false
        };
    }

    public static OutcomeReport Build(OutcomeQuery query, IEnumerable<OutcomeSignal> input,
        IEnumerable<OutcomeMembership> membership)
    {
        var policy = query.Policy ?? new();
        if (query.Workspace == Guid.Empty || query.Subject == Guid.Empty || !Utc(query.FromUtc) || !Utc(query.ToUtc) || !Utc(query.AsOfUtc) ||
            query.ToUtc <= query.FromUtc || query.FromUtc.DayOfWeek != DayOfWeek.Monday || query.FromUtc.TimeOfDay != TimeSpan.Zero || query.ToUtc - query.FromUtc != TimeSpan.FromDays(7) || query.AsOfUtc < query.FromUtc ||
            policy.Version != 1 || policy.MinimumPeople < 1 || policy.MinimumTasks < 1 || policy.MinimumAffectedTasks < 1 ||
            policy.FollowUpDays is < 1 or > 365 || policy.EligibleHours is < 1 or > 168)
            throw new ArgumentException("Invalid versioned weekly report query.");
        var boundedInput = input.Take(MaximumSignals + 1).ToArray();
        if (boundedInput.Length > MaximumSignals) throw new ArgumentException("Reporting signal bound exceeded.");
        var observations = boundedInput.Where(e => e.Workspace == query.Workspace && e.ObservedAt <= query.AsOfUtc && e.OccurredAt <= query.AsOfUtc).ToArray();
        if (observations.Any(e => !Validate(e))) throw new ArgumentException("Invalid structured reporting evidence.");
        var signals = Resolve(observations);
        if (query.Subject is { } reportSubject)
        {
            var allowedTasks = signals.Where(e => e.Admission is not null).GroupBy(e => e.Task)
                .Where(group => group.OrderBy(e => e.OccurredAt).ThenBy(e => e.EventId).First().Admission!.Requester == reportSubject)
                .Select(group => group.Key).ToHashSet();
            signals = signals.Where(e => allowedTasks.Contains(e.Task)).ToArray();
            observations = observations.Where(e => allowedTasks.Contains(e.Task)).ToArray();
        }
        var boundedMembers = membership.Take(MaximumMembershipIntervals + 1).ToArray();
        if (boundedMembers.Length > MaximumMembershipIntervals) throw new ArgumentException("Reporting membership bound exceeded.");
        var members = boundedMembers.Where(m => m.Workspace == query.Workspace && (query.Subject is null || m.Principal == query.Subject)).ToArray();
        if (members.Any(m => m.Principal == Guid.Empty || !Utc(m.FromUtc) || m.ToUtc is { } to && (!Utc(to) || to <= m.FromUtc)))
            throw new ArgumentException("Invalid membership interval.");
        foreach (var intervals in members.GroupBy(m => m.Principal))
        {
            var ends = new Dictionary<(bool Eligible, bool? Human), DateTimeOffset>();
            foreach (var interval in intervals.OrderBy(m => m.FromUtc))
            {
                var key = (interval.Eligible, interval.Human);
                if (ends.Any(pair => pair.Key != key && pair.Value > interval.FromUtc))
                    throw new InvalidOperationException("Conflicting membership intervals.");
                var end = interval.ToUtc ?? DateTimeOffset.MaxValue;
                if (!ends.TryGetValue(key, out var previous) || end > previous) ends[key] = end;
            }
        }
        var from = query.FromUtc; var to = query.ToUtc; var prior = from.AddDays(-7);
        var eligible = Eligible(from, to);
        var previousEligible = Eligible(prior, from);
        var admissions = signals.Where(e => e.Admission is not null).ToArray();
        var active = Active(from, to, eligible);
        var priorActive = Active(prior, from, previousEligible).Intersect(eligible).ToHashSet();
        if (query.Subject is { } subject)
        {
            eligible.IntersectWith([subject]); active.IntersectWith([subject]); priorActive.IntersectWith([subject]);
        }
        var repeat = active.Intersect(priorActive).Count();
        var unknownHumans = members.Where(m => m.Human is null && m.Eligible && m.FromUtc < to && (m.ToUtc ?? query.AsOfUtc) > from &&
            (query.Subject is null || m.Principal == query.Subject)).Select(m => m.Principal).Distinct().Count();
        var adoption = new OutcomeAdoption(eligible.Count, active.Count, priorActive.Count, repeat, unknownHumans,
            Ratio(active.Count, eligible.Count), Ratio(repeat, priorActive.Count));

        var rows = new List<Row>();
        foreach (var group in signals.GroupBy(e => e.Task))
        {
            var history = group.OrderBy(e => e.OccurredAt).ThenBy(e => e.EventId).ToArray();
            var first = history.FirstOrDefault(e => e.Admission is not null);
            if (first is not null && history.Where(e => e.Admission is not null && e.OccurredAt == first.OccurredAt)
                .Select(e => e.Admission).Distinct().Count() > 1)
                throw new InvalidOperationException("Ambiguous first admission.");
            if (first?.Admission is not { Synthetic: false } admission || first.OccurredAt < from || first.OccurredAt >= to ||
                query.Subject is { } owner && admission.Requester != owner) continue;
            var reviews = history.Where(e => e.Review is not null).OrderBy(e => e.Review!.Submission).ThenBy(e => e.OccurredAt).ThenBy(e => e.EventId).ToArray();
            var disposition = reviews.LastOrDefault()?.Review?.Disposition ?? OutcomeDisposition.Open;
            var acceptedAt = disposition == OutcomeDisposition.Accepted ? reviews.Last().OccurredAt : (DateTimeOffset?)null;
            var humanReviews = reviews.Where(e => e.Review!.HumanConfirmed && e.Review.Disposition is OutcomeDisposition.Accepted or OutcomeDisposition.Rejected).ToArray();
            var firstReview = humanReviews.FirstOrDefault(e => e.Review!.Submission == 1);
            var intake = history.FirstOrDefault(e => e.Intake?.Revision == admission.Revision)?.Intake;
            var readiness = intake?.Readiness ?? OutcomeReadiness.Unknown;
            var template = intake?.Template ?? admission.Template ?? new(OutcomeTemplateKind.Unknown);
            var attempts = history.Where(e => e.Attempt is not null).GroupBy(e => e.Attempt!.Attempt).Select(g =>
            {
                if (g.Select(e => e.Attempt).Distinct().Count() != 1) throw new InvalidOperationException("Conflicting attempt receipts.");
                return g.First().Attempt!;
            }).ToArray();
            var known = attempts.Count(Known);
            var tokens = attempts.Aggregate(0L, (total, attempt) => checked(total + Tokens(attempt)));
            var causes = history.Where(e => e.Clarification is not null).Select(e => e.Clarification!).ToArray();
            var acceptedRun = disposition == OutcomeDisposition.Accepted && reviews.LastOrDefault()?.Review?.ReviewedMode == WorkflowMode.Build
                ? reviews.Last().Run : null;
            var boundHistory = history.Where(e => e.FollowUp is null || acceptedRun.HasValue && e.Run == acceptedRun).ToArray();
            var followUps = boundHistory.Where(e => e.FollowUp is not null).Select(e => e.FollowUp!).ToArray();
            var observedFollowUp = followUps.Where(f => f.ConfirmedLinkedRegression.HasValue && f.CompleteThrough.HasValue).ToArray();
            var positiveLinks = followUps.Where(f => f.ConfirmedLinkedRegression == true).ToArray();
            OutcomeFollowUp? followUp = followUps.Length == 0 ? null : new(
                observedFollowUp.Length == 0 ? null : observedFollowUp.Max(f => f.CompleteThrough),
                positiveLinks.Length > 0 ? true : observedFollowUp.Any(f => f.ConfirmedLinkedRegression == false) ? false : null,
                positiveLinks.Any(f => f.HumanConfirmed), positiveLinks.Any(f => f.MissingReproducingTest));
            var view = new OutcomeTask(group.Key, admission.Requester, admission.OwnerAtIntake, admission.Mode,
                history.Where(e => e.Admission is not null).Select(e => e.Admission!.Mode).Distinct().ToImmutableArray(),
                admission.Revision, intake?.WorkType ?? admission.WorkType, intake?.Risk ?? admission.Risk, first.OccurredAt,
                disposition, acceptedAt, attempts.Length, known, tokens, readiness, template,
                history.Where(e => e.Evidence.HasValue).Select(e => e.Evidence!.Value).Distinct().Order().ToImmutableArray(), reviews.LastOrDefault()?.Review?.ReviewedMode);
            rows.Add(new(view, attempts, intake, causes, followUp, humanReviews.Length > 0,
                firstReview?.Review is { Disposition: OutcomeDisposition.Accepted, MaterialRework: false }, humanReviews.Any(e => e.Review!.MaterialRework), firstReview is not null, boundHistory,
                admission.HumanInitiated && admission.Requester is { } attributed && members.Any(m => m.Principal == attributed && m.Eligible &&
                    m.Human == true && m.FromUtc <= first.OccurredAt && (m.ToUtc is null || m.ToUtc > first.OccurredAt))));
        }
        rows = rows.OrderBy(row => row.Task.AdmittedAt).ThenBy(row => row.Task.Task).ToList();
        var admitted = rows.Count; var accepted = rows.Count(r => r.Task.Disposition == OutcomeDisposition.Accepted);
        var reviewed = rows.Count(r => r.Reviewed); var firstReviews = rows.Count(r => r.FirstReviewed); var firstPass = rows.Count(r => r.FirstPass);
        var outcomes = new OutcomeTotals(admitted, accepted, rows.Count(r => r.Task.Disposition == OutcomeDisposition.Rejected),
            rows.Count(r => r.Task.Disposition == OutcomeDisposition.Cancelled), rows.Count(r => r.Task.Disposition == OutcomeDisposition.Open),
            reviewed, firstPass, rows.Count(r => r.Rework), rows.Count(r => r.Task.Requester is null), Ratio(accepted, admitted), Ratio(firstPass, firstReviews), firstReviews, reviewed - firstReviews);
        var allAttempts = rows.SelectMany(r => r.Attempts).ToArray();
        var regimes = allAttempts.Where(a => a.Regime is not null).Select(a => a.Regime!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToImmutableArray();
        var expected = allAttempts.Length; var knownAttempts = rows.Sum(r => r.Task.KnownAttempts);
        var knownTokens = rows.Aggregate(0L, (sum, row) => checked(sum + row.Task.KnownTokens));
        var meteringState = expected == 0 ? "unmetered" : knownAttempts != expected ? "incomplete" : regimes.Length != 1 ? "incompatible-regimes" :
            rows.Any(r => r.Task.WorkType == OutcomeWorkType.Unknown || r.Task.Risk == OutcomeRisk.Unknown) ? "unknown-cohort" :
            rows.Select(r => (r.Task.WorkType, r.Task.FirstMode, r.Task.Risk)).Distinct().Count() != 1 ? "incompatible-cohorts" :
            accepted == 0 ? "no-accepted-outcomes" : "complete";
        var metering = new OutcomeMetering(knownAttempts, expected, knownTokens,
            rows.Where(r => r.Task.Disposition != OutcomeDisposition.Accepted).Aggregate(0L, (sum, r) => checked(sum + r.Task.KnownTokens)),
            meteringState == "complete" ? knownTokens / (decimal)accepted : null, meteringState, regimes,
            allAttempts.Aggregate(0L, (sum, a) => checked(sum + (a.CachedInputTokens ?? 0))),
            allAttempts.Aggregate(0L, (sum, a) => checked(sum + (a.ReasoningOutputTokens ?? 0))));
        var waits = rows.SelectMany(r => r.Causes).Where(c => c.ResolvedAt is not null).Select(c => (decimal)(c.ResolvedAt!.Value - c.StartedAt).TotalSeconds).Order().ToArray();
        var unresolved = rows.SelectMany(r => r.Causes).Where(c => c.ResolvedAt is null).ToArray();
        var readinessSummary = new OutcomeReadinessSummary(rows.Count(r => r.Task.Readiness != OutcomeReadiness.Unknown),
            rows.Count(r => r.Task.Readiness == OutcomeReadiness.Ready), rows.Count(r => r.Task.Readiness == OutcomeReadiness.MissingRequiredInput),
            rows.Count(r => r.Task.Readiness == OutcomeReadiness.Unknown), rows.Count(r => r.Causes.Any(c => c.Cause == OutcomeCause.InitialInputGap)),
            rows.Count(r => r.Causes.Any(c => c.Cause == OutcomeCause.OwnerDecision)), rows.Count(r => r.Causes.Any(c => c.Cause == OutcomeCause.InfrastructureRetry)),
            rows.Count(r => r.Causes.Any(c => c.Cause is not (OutcomeCause.InitialInputGap or OutcomeCause.OwnerDecision or OutcomeCause.InfrastructureRetry))),
            waits.Length == 0 ? null : (waits[(waits.Length - 1) / 2] + waits[waits.Length / 2]) / 2,
            unresolved.Length, unresolved.Length == 0 ? null : unresolved.Max(c => (decimal)(query.AsOfUtc - c.StartedAt).TotalSeconds));
        var buildAccepted = rows.Where(r => r.Task.ReviewedMode == WorkflowMode.Build && r.Task.AcceptedAt.HasValue).ToArray();
        var immature = buildAccepted.Count(r => r.Task.AcceptedAt!.Value.AddDays(policy.FollowUpDays) > query.AsOfUtc);
        var mature = buildAccepted.Where(r => r.Task.AcceptedAt!.Value.AddDays(policy.FollowUpDays) <= query.AsOfUtc &&
            r.FollowUp?.CompleteThrough >= r.Task.AcceptedAt.Value.AddDays(policy.FollowUpDays) && r.FollowUp.ConfirmedLinkedRegression.HasValue).ToArray();
        var regressed = mature.Count(r => r.FollowUp!.ConfirmedLinkedRegression == true);
        var regressions = new OutcomeRegressionSummary(mature.Length, regressed, immature,
            buildAccepted.Length - immature - mature.Length, Ratio(regressed, mature.Length));
        var templates = rows.GroupBy(r => r.Task.Template).OrderBy(g => g.Key.Kind).ThenBy(g => g.Key.Id, StringComparer.Ordinal).ThenBy(g => g.Key.Version, StringComparer.Ordinal)
            .Select(g => new OutcomeTemplateSummary(g.Key.Kind, g.Key.Id, g.Key.Version, g.Key.ParentId, g.Key.ParentVersion, g.Count())).ToImmutableArray();
        var coverage = observations.Length == 0 ? "unknown" : knownAttempts != expected || readinessSummary.Unknown > 0 ||
            regressions.UnknownFollowUp > 0 || unknownHumans > 0 ? "partial" : "complete";
        return new(1, query.Workspace, from, to, query.AsOfUtc,
            observations.Length == 0 ? null : observations.GroupBy(e => e.Source).Min(g => g.Max(e => e.ObservedAt)),
            query.AsOfUtc < to.AddDays(policy.FollowUpDays) || outcomes.Open > 0, coverage, policy, adoption, outcomes,
            metering, readinessSummary, regressions, templates, Suggestions(rows, query, policy), rows.Select(r => r.Task).ToImmutableArray());

        HashSet<Guid> Eligible(DateTimeOffset start, DateTimeOffset end) => members.Where(m => m.Eligible && m.Human == true)
            .GroupBy(m => m.Principal).Where(g => EligibleTicks(g, start, end < query.AsOfUtc ? end : query.AsOfUtc) >= TimeSpan.FromHours(policy.EligibleHours).Ticks)
            .Select(g => g.Key).ToHashSet();
        HashSet<Guid> Active(DateTimeOffset start, DateTimeOffset end, HashSet<Guid> eligibleSet) => admissions
            .Where(e => e.OccurredAt >= start && e.OccurredAt < end && e.Admission is { HumanInitiated: true, Synthetic: false, Requester: { } actor } &&
                eligibleSet.Contains(actor) && members.Any(m => m.Principal == actor && m.Eligible && m.Human == true &&
                    m.FromUtc <= e.OccurredAt && (m.ToUtc is null || m.ToUtc > e.OccurredAt)))
            .Select(e => e.Admission!.Requester!.Value).ToHashSet();
    }

    private static OutcomeSignal[] Resolve(OutcomeSignal[] observations)
    {
        var byId = new Dictionary<(string Source, Guid Id), OutcomeSignal>();
        foreach (var signal in observations)
        {
            if (!byId.TryAdd((signal.Source, signal.EventId), signal) && byId[(signal.Source, signal.EventId)] != signal)
                throw new InvalidOperationException("Conflicting event replay.");
        }
        var superseded = new HashSet<(string Source, Guid Id)>();
        foreach (var signal in byId.Values.Where(s => s.Supersedes.HasValue))
        {
            var key = (signal.Source, signal.Supersedes!.Value);
            if (!byId.TryGetValue(key, out var prior) || prior.Task != signal.Task || prior.Kind != signal.Kind ||
                prior.ObservedAt > signal.ObservedAt ||
                prior.Kind is OutcomeSignalKind.Review or OutcomeSignalKind.FollowUp && prior.Run != signal.Run ||
                prior.Attempt is { } attempt && signal.Attempt?.Attempt != attempt.Attempt ||
                prior.Review is { } review && signal.Review?.Submission != review.Submission ||
                prior.Intake is { } intake && signal.Intake?.Revision != intake.Revision || !superseded.Add(key))
                throw new InvalidOperationException("Invalid or ambiguous correction.");
            var seen = new HashSet<Guid> { signal.EventId };
            for (var cursor = prior; cursor.Supersedes is { } next; cursor = byId[(cursor.Source, next)])
                if (!seen.Add(cursor.EventId) || !byId.ContainsKey((cursor.Source, next))) throw new InvalidOperationException("Invalid correction chain.");
        }
        return byId.Where(pair => !superseded.Contains(pair.Key)).Select(pair => pair.Value).ToArray();
    }

    private static long EligibleTicks(IEnumerable<OutcomeMembership> intervals, DateTimeOffset from, DateTimeOffset to)
    {
        var spans = intervals.Select(m => (Start: m.FromUtc > from ? m.FromUtc : from, End: m.ToUtc is { } end && end < to ? end : to))
            .Where(s => s.End > s.Start).OrderBy(s => s.Start).ToArray();
        long total = 0; DateTimeOffset? last = null;
        foreach (var span in spans)
        {
            var start = last is { } previous && previous > span.Start ? previous : span.Start;
            if (span.End > start) total = checked(total + (span.End - start).Ticks);
            if (last is null || span.End > last) last = span.End;
        }
        return total;
    }
    private static bool Known(OutcomeAttempt a) => a.InputTokens.HasValue && a.OutputTokens.HasValue && a.Regime is not null && !a.Estimated &&
        a.Semantics != OutcomeTokenSemantics.Unknown && (a.Semantics != OutcomeTokenSemantics.CacheSeparateFromInput || a.CachedInputTokens.HasValue);
    private static long Tokens(OutcomeAttempt a) => checked((a.InputTokens ?? 0) + (a.OutputTokens ?? 0) +
        (a.Semantics == OutcomeTokenSemantics.CacheSeparateFromInput ? a.CachedInputTokens ?? 0 : 0));
    private static decimal? Ratio(int numerator, int denominator) => denominator == 0 ? null : numerator / (decimal)denominator;
    private static bool Utc(DateTimeOffset value) => value.Offset == TimeSpan.Zero;
    private static bool Nonnegative(params long?[] values) => values.All(value => value is null or >= 0);
    private static bool Id(string? value) => value is { Length: > 0 and <= 128 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':' or '/');
    private static bool Template(OutcomeTemplate? template) => template is null || Enum.IsDefined(template.Kind) && (template.Kind switch
    {
        OutcomeTemplateKind.Unknown or OutcomeTemplateKind.None => template.Id is null && template.Version is null && template.ParentId is null && template.ParentVersion is null,
        OutcomeTemplateKind.Catalog => Id(template.Id) && Id(template.Version) && template.ParentId is null && template.ParentVersion is null,
        OutcomeTemplateKind.Fork => Id(template.Id) && Id(template.Version) && Id(template.ParentId) && Id(template.ParentVersion),
        _ => false
    });
    private sealed record Row(OutcomeTask Task, OutcomeAttempt[] Attempts, OutcomeIntake? Intake,
        OutcomeClarification[] Causes, OutcomeFollowUp? FollowUp, bool Reviewed, bool FirstPass, bool Rework, bool FirstReviewed, OutcomeSignal[] History, bool AttributedHuman);

    private static ImmutableArray<OutcomeSuggestion> Suggestions(List<Row> rows, OutcomeQuery query, OutcomePolicy policy)
    {
        var suggestions = new List<OutcomeSuggestion>();
        foreach (var cohort in rows.GroupBy(r => (r.Task.WorkType, r.Task.FirstMode, r.Task.Risk,
                     Regime: r.Attempts.Select(a => a.Regime).Distinct().Count() == 1 ? r.Attempts.FirstOrDefault()?.Regime : null)))
        {
            var compared = cohort.ToArray();
            if (cohort.Key.WorkType == OutcomeWorkType.Unknown || cohort.Key.Risk == OutcomeRisk.Unknown || cohort.Key.Regime is null ||
                compared.Length < policy.MinimumTasks || compared.Any(r => !r.AttributedHuman || r.Attempts.Any(a => !Known(a))) ||
                query.Subject is null && compared.Select(r => r.Task.Requester).Where(id => id.HasValue).Distinct().Count() < policy.MinimumPeople) continue;
            Add("reproduce-first-v1", compared.Where(r => r.FollowUp is { HumanConfirmed: true, ConfirmedLinkedRegression: true, MissingReproducingTest: true }),
                "Confirmed linked regressions lacked a reproducing check.", "Record a failing reproducing test before changing the implementation, then verify the exact acceptance condition.",
                "Review linkage supports this action; it does not establish a defect in the original ticket or causation.", "Track mature linked regressions and first-review acceptance in the next comparable cohort.", 3);
            Add("initial-bug-evidence-v1", compared.Where(r => r.Task.WorkType == OutcomeWorkType.Bug &&
                r.Intake is { Readiness: OutcomeReadiness.MissingRequiredInput } intake && (intake.MissingExpectedBehavior || intake.MissingReproducer)),
                "Assessed initial bug revisions lacked expected behavior or a reproducer.", "Record the missing expected behavior and reproducer; use TasksTemplates/01-bug-fix.md or a reviewed local variant when available.",
                "This identifies observed intake gaps, not their author or an individual's performance.", "Compare initial input-gap counts in the next comparable bug cohort.", 2);
            Add("workflow-evidence-v1", compared.Where(r => r.Causes.Any(c => c.Cause == OutcomeCause.RepeatedResolvedQuestion || c.Cause == OutcomeCause.ConfirmedPolicyViolation && c.HumanConfirmed)),
                "Resolved questions repeated or a reviewed evidence-boundary violation occurred.", "Ask the workflow owner to inspect revision propagation and mandatory evidence checks; retain the pause/ask gate.",
                "Infrastructure and policy propagation can cause these events; requester behavior is not inferred.", "Track repeated questions on the same revision and confirmed policy violations separately.", 3);
            void Add(string rule, IEnumerable<Row> affected, string observation, string action, string limitation, string followUp, int strength)
            {
                IEnumerable<Guid> Evidence(Row row) => row.History.Where(e => e.Evidence.HasValue && (rule switch
                {
                    "reproduce-first-v1" => e.FollowUp is { HumanConfirmed: true, ConfirmedLinkedRegression: true, MissingReproducingTest: true },
                    "initial-bug-evidence-v1" => e.Intake is { Readiness: OutcomeReadiness.MissingRequiredInput } intake &&
                        intake.Revision == row.Task.InitialRevision && (intake.MissingExpectedBehavior || intake.MissingReproducer),
                    _ => e.Clarification is { } cause && (cause.Cause == OutcomeCause.RepeatedResolvedQuestion ||
                        cause.Cause == OutcomeCause.ConfirmedPolicyViolation && cause.HumanConfirmed)
                })).Select(e => e.Evidence!.Value);
                var selected = affected.Where(r => Evidence(r).Any()).ToArray();
                if (selected.Length < policy.MinimumAffectedTasks) return;
                suggestions.Add(new(rule, selected.Length, compared.Length, observation, action, limitation, followUp,
                    selected.Select(r => r.Task.Task).Distinct().Order().ToImmutableArray(),
                    selected.SelectMany(Evidence).Distinct().Order().ToImmutableArray(), strength,
                    cohort.Key.WorkType, cohort.Key.FirstMode, cohort.Key.Risk, cohort.Key.Regime));
            }
        }
        return suggestions.OrderByDescending(s => s.AffectedTasks).ThenByDescending(s => s.EvidenceStrength)
            .ThenBy(s => s.RuleId, StringComparer.Ordinal).ThenBy(s => s.Tasks.FirstOrDefault()).Take(5).ToImmutableArray();
    }
}
