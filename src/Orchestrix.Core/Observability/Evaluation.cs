using System.Collections.Immutable;

namespace Orchestrix.Core.Observability;

public sealed record AccountingSummary(ResourceDimension Resource, decimal KnownActual, int UnknownActual,
    decimal ComparableReserved, decimal ComparableActual, int ComparableCount)
{
    public decimal? ReconciliationDifference => ComparableCount == 0 ? null : ComparableActual - ComparableReserved;
}

public sealed record LatencySummary(int Samples, decimal? P50Ticks, decimal? P95Ticks);
public sealed record QualitySummary(int Accepted, int Rejected, int Unknown);
public sealed record ModelCohort(int? Provider, int? Model, int? ModelVersion, int? TaskClass, EvaluationCohort Evaluation);
public sealed record DriftBaseline(Guid Id, ModelCohort Cohort, ImmutableDictionary<Guid, bool> FixtureAcceptances,
    int MinimumSamples, decimal MaximumDrop);
public enum DriftStatus { InsufficientData, WithinThreshold, Regression }
public sealed record DriftResult(Guid Baseline, int Samples, int Accepted, decimal? Drop, DriftStatus Status);

public enum AlertTransition { InsufficientData, Healthy, Opened, Active, Recovered }
public enum AlertComparison { AtOrAbove, AtOrBelow }
public sealed record AlertRule(Guid Id, Signal Signal, TimeSpan Window, decimal Threshold,
    AlertComparison Comparison = AlertComparison.AtOrAbove);
public sealed record AlertState(Guid Rule, TelemetryTask Task, DateTimeOffset EvaluatedAt, bool Active);
public sealed record AlertEvaluation(AlertState State, AlertTransition Transition);

public static class TelemetryEvaluation
{
    // Read one authorized task slice. Sum one final observation per logical resource slot.
    public static ImmutableArray<AccountingSummary> Accounting(TelemetrySlice slice)
    {
        var reserved = Latest(slice, Signal.Reserved)
            .ToDictionary(e => (e.Correlation.Task, e.Source, e.Slot, e.Resource, e.Revision), e => e.Value);
        return Latest(slice, Signal.Actual).GroupBy(e => e.Resource!).Select(group =>
        {
            var paired = group.Where(e => e.Value.HasValue &&
                reserved.GetValueOrDefault((e.Correlation.Task, e.Source, e.Slot, e.Resource, e.Revision)).HasValue).ToArray();
            return new AccountingSummary(group.Key, group.Sum(e => e.Value ?? 0),
                group.Count(e => !e.Value.HasValue),
                paired.Sum(e => reserved[(e.Correlation.Task, e.Source, e.Slot, e.Resource, e.Revision)]!.Value),
                paired.Sum(e => e.Value!.Value), paired.Length);
        }).ToImmutableArray();
    }

    public static LatencySummary Latency(TelemetrySlice slice, Signal signal)
    {
        if (signal is not (Signal.QueueWaitTicks or Signal.ExecutionDurationTicks))
            throw new ArgumentOutOfRangeException(nameof(signal));
        var samples = Latest(slice, signal).Where(e => e.Value.HasValue).Select(e => e.Value!.Value).Order().ToArray();
        return samples.Length == 0 ? new(0, null, null) : new(samples.Length,
            samples[(int)Math.Ceiling(samples.Length * 0.50m) - 1],
            samples[(int)Math.Ceiling(samples.Length * 0.95m) - 1]);
    }

    public static QualitySummary Quality(TelemetrySlice slice, ModelCohort cohort)
    {
        var decisions = Latest(slice, Signal.QualityDecision, cohort).ToArray();
        return new(decisions.Count(e => e.Value == 1), decisions.Count(e => e.Value == 0),
            decisions.Count(e => e.Value is null));
    }

    public static DriftResult Drift(TelemetrySlice slice, DriftBaseline baseline)
    {
        if (baseline.Id == Guid.Empty || baseline.FixtureAcceptances.ContainsKey(Guid.Empty) ||
            baseline.MinimumSamples < 1 || baseline.FixtureAcceptances.Count < baseline.MinimumSamples ||
            baseline.MaximumDrop is < 0 or > 1 ||
            baseline.Cohort is not { Provider: > 0, Model: > 0, ModelVersion: > 0, TaskClass: > 0 })
            throw new ArgumentException("Invalid drift baseline.", nameof(baseline));

        var observations = Latest(slice, Signal.ReviewedFixture, baseline.Cohort)
            .Where(e => e.Slot == 0 && baseline.FixtureAcceptances.ContainsKey(e.Source) && e.Value.HasValue)
            .GroupBy(e => e.Source).Where(group => group.Count() == 1).Select(group => group.Single()).ToArray();
        var accepted = observations.Count(e => e.Value == 1);
        if (observations.Length < baseline.MinimumSamples)
            return new(baseline.Id, observations.Length, accepted, null, DriftStatus.InsufficientData);
        var baselineAccepted = observations.Count(e => baseline.FixtureAcceptances[e.Source]);
        var drop = (decimal)(baselineAccepted - accepted) / observations.Length;
        return new(baseline.Id, observations.Length, accepted, drop,
            drop > baseline.MaximumDrop ? DriftStatus.Regression : DriftStatus.WithinThreshold);
    }

    public static AlertEvaluation Alert(TelemetrySlice slice, TelemetryTask task, AlertRule rule,
        DateTimeOffset now, AlertState? previous = null)
    {
        if (rule.Id == Guid.Empty || rule.Window <= TimeSpan.Zero || rule.Window > TimeSpan.FromDays(365) ||
            rule.Threshold < 0 || !Enum.IsDefined(rule.Comparison) ||
            rule.Signal is not (Signal.QueueDepth or Signal.QueueWaitTicks or Signal.WorkingSetBytes or
                Signal.ProcessCpuTicks or Signal.Dropped or Signal.Ready or Signal.ExecutionDurationTicks) ||
            (previous is not null && (previous.Rule != rule.Id || previous.Task != task || previous.EvaluatedAt > now)))
            throw new ArgumentException("Invalid alert rule or state.", nameof(rule));

        var newest = slice.Events.Where(e => e.Correlation.Task == task && e.Signal == rule.Signal &&
                e.OccurredAt <= now && now - e.OccurredAt < rule.Window)
            .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Revision).ThenBy(e => e.Source)
            .FirstOrDefault();
        var active = previous?.Active ?? false;
        if (newest?.Value is not { } value)
            return new(new(rule.Id, task, now, active), AlertTransition.InsufficientData);

        var breached = rule.Comparison == AlertComparison.AtOrAbove
            ? value >= rule.Threshold
            : value <= rule.Threshold;
        return new(new(rule.Id, task, now, breached), (active, breached) switch
        {
            (false, true) => AlertTransition.Opened,
            (true, true) => AlertTransition.Active,
            (true, false) => AlertTransition.Recovered,
            _ => AlertTransition.Healthy
        });
    }

    private static IEnumerable<TelemetryEvent> Latest(TelemetrySlice slice, Signal signal, ModelCohort? cohort = null) =>
        slice.Events.Where(e => e.Signal == signal && (cohort is null ||
                (e.Correlation.Provider == cohort.Provider && e.Correlation.Model == cohort.Model &&
                 e.Correlation.ModelVersion == cohort.ModelVersion && e.Correlation.TaskClass == cohort.TaskClass &&
                 e.Cohort == cohort.Evaluation)))
            .GroupBy(e => (e.Correlation.Task, e.Source, e.Slot))
            .Select(g => g.MaxBy(e => e.Revision)!);
}
