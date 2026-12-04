using System.Collections.Immutable;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Core.Observability;

// IDs are assigned by trusted composition. Resolve display names in a separate scoped catalogue.
public readonly record struct TelemetryTask(Guid Scope, Guid Task);
public sealed record TelemetryCorrelation(TelemetryTask Task, Guid? Job = null, Guid? Execution = null,
    Guid? Attempt = null, int? Provider = null, int? Model = null, int? ModelVersion = null, int? TaskClass = null);

public enum Signal
{
    QueueObservedQueued, QueueObservedCompleted, QueueDepth, QueueWaitTicks, ExecutionStage, ProviderSucceeded,
    CoordinatorAccepted, Claims, Estimate, Reserved, Actual, CapacityLimit, CapacityConsumed, CapacityReserved,
    QualityDecision, ReviewedFixture, WorkingSetBytes, ProcessCpuTicks, Ready, Dropped, QuotaUsedPercent, QuotaWindowMinutes, ExecutionDurationTicks
}

public sealed record ResourceDimension(ResourceKind Kind, int? Currency = null, int? QuotaWindow = null,
    DateTimeOffset? StartsAt = null, DateTimeOffset? EndsAt = null);

public sealed record EvaluationCohort(int Dataset, int Gate, int ReviewPolicy);
public sealed record TelemetryEvent(TelemetryCorrelation Correlation, Signal Signal, Guid Source,
    long Slot, long Revision, DateTimeOffset OccurredAt, decimal? Value,
    ResourceDimension? Resource = null, EvaluationCohort? Cohort = null);

public enum RecordResult { Recorded, Replay, Conflict, OutsideRetention, Full }

public sealed record TelemetrySlice(int SchemaVersion, ImmutableArray<TelemetryEvent> Events);

/// <summary>Bounded process-local evidence. Callers must authenticate before selecting a task grant.</summary>
public sealed class TelemetryJournal
{
    private readonly TimeProvider clock;
    private readonly TimeSpan retention;
    private readonly int capacity;
    private readonly object gate = new();
    private readonly Dictionary<(TelemetryTask, Signal, Guid, long, long), TelemetryEvent> events = [];
    private long rejectedAtCapacity;
    private DateTimeOffset watermark = DateTimeOffset.MinValue;

    public TelemetryJournal(TimeProvider clock, TimeSpan retention, int capacity)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (retention <= TimeSpan.Zero || retention > TimeSpan.FromDays(365))
            throw new ArgumentOutOfRangeException(nameof(retention));
        if (capacity is < 1 or > 100_000)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        this.clock = clock;
        this.retention = retention;
        this.capacity = capacity;
    }

    public RecordResult Record(TelemetryEvent entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Validate(entry);
        lock (gate)
        {
            var cutoff = Prune();
            if (entry.OccurredAt <= cutoff || entry.OccurredAt > watermark)
                return RecordResult.OutsideRetention;
            var key = (entry.Correlation.Task, entry.Signal, entry.Source, entry.Slot, entry.Revision);
            if (events.TryGetValue(key, out var prior))
                return entry == prior ? RecordResult.Replay : RecordResult.Conflict;
            foreach (var priorRevision in events.Values.Where(e => e.Correlation.Task == entry.Correlation.Task &&
                e.Signal == entry.Signal && e.Source == entry.Source && e.Slot == entry.Slot))
            {
                if (entry.Correlation != priorRevision.Correlation || entry.Resource != priorRevision.Resource ||
                    entry.Cohort != priorRevision.Cohort ||
                    (entry.Revision > priorRevision.Revision && entry.OccurredAt < priorRevision.OccurredAt) ||
                    (entry.Revision < priorRevision.Revision && entry.OccurredAt > priorRevision.OccurredAt))
                    return RecordResult.Conflict;
            }
            if (events.Count == capacity)
            {
                if (rejectedAtCapacity < long.MaxValue) rejectedAtCapacity++;
                return RecordResult.Full;
            }
            events.Add(key, entry);
            return RecordResult.Recorded;
        }
    }

    // The grant is supplied by trusted composition after it resolves the caller's authority.
    // A null result has identical semantics for absent and out-of-scope data.
    public TelemetrySlice? Read(TelemetryTask? readGrant, TelemetryTask requested)
    {
        if (readGrant is null || readGrant.Value != requested || requested.Scope == Guid.Empty ||
            requested.Task == Guid.Empty)
            return null;
        lock (gate)
        {
            Prune();
            return new(1, events.Values.Where(e => e.Correlation.Task == requested)
                .OrderBy(e => e.OccurredAt).ThenBy(e => e.Source).ThenBy(e => e.Signal)
                .ThenBy(e => e.Slot).ThenBy(e => e.Revision).ToImmutableArray());
        }
    }

    // Service-wide loss is for trusted operator composition only.
    public long RejectedAtCapacity { get { lock (gate) return rejectedAtCapacity; } }

    public void Expire()
    {
        lock (gate) Prune();
    }

    private DateTimeOffset Prune()
    {
        var now = clock.GetUtcNow();
        if (now > watermark) watermark = now;
        var cutoff = new DateTimeOffset(Math.Max(0, watermark.UtcTicks - retention.Ticks), TimeSpan.Zero);
        foreach (var key in events.Where(e => e.Value.OccurredAt <= cutoff).Select(e => e.Key).ToArray())
            events.Remove(key);
        return cutoff;
    }

    private static void Validate(TelemetryEvent e)
    {
        var c = e.Correlation;
        var r = e.Resource;
        bool resourceSignal = e.Signal is Signal.Estimate or Signal.Reserved or Signal.Actual or
            Signal.CapacityLimit or Signal.CapacityConsumed or Signal.CapacityReserved;
        bool qualitySignal = e.Signal is Signal.QualityDecision or Signal.ReviewedFixture;
        bool binary = qualitySignal || e.Signal is Signal.Ready or Signal.ProviderSucceeded or Signal.CoordinatorAccepted;
        if (c.Task.Scope == Guid.Empty || c.Task.Task == Guid.Empty || e.Source == Guid.Empty ||
            c.Job == Guid.Empty || c.Execution == Guid.Empty || c.Attempt == Guid.Empty ||
            (c.Attempt.HasValue && !c.Execution.HasValue) || c.Provider is <= 0 || c.Model is <= 0 ||
            c.ModelVersion is <= 0 || c.TaskClass is <= 0 || (c.Model.HasValue && !c.Provider.HasValue) ||
            (c.ModelVersion.HasValue && !c.Model.HasValue) || e.Slot < 0 || e.Revision < 1 ||
            !Enum.IsDefined(e.Signal) || e.Value is < 0 or > 100_000_000_000_000_000_000m ||
            (binary && e.Value is not (null or 0 or 1)) ||
            (e.Signal == Signal.QuotaUsedPercent && e.Value > 100) ||
            (resourceSignal != (r is not null)) || (qualitySignal != (e.Cohort is not null)) ||
            e.Cohort is { Dataset: <= 0 } or { Gate: <= 0 } or { ReviewPolicy: <= 0 } ||
            (r is not null && (!Enum.IsDefined(r.Kind) ||
                ((r.Kind is ResourceKind.MonetarySpend or ResourceKind.PrepaidDebit) != (r.Currency is > 0)) ||
                (r.Currency.HasValue && r.Currency <= 0) ||
                (r.QuotaWindow.HasValue && (r.QuotaWindow <= 0 || r.Kind != ResourceKind.SubscriptionPercent)) ||
                (r.Kind == ResourceKind.SubscriptionPercent && !r.QuotaWindow.HasValue) ||
                ((r.StartsAt is null) != (r.EndsAt is null)) ||
                (r.StartsAt.HasValue && r.EndsAt <= r.StartsAt))))
            throw new ArgumentException("Invalid telemetry event.", nameof(e));
    }
}
