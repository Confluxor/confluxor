using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Core.Observability;

/// <summary>
/// Trusted composition binds source identities before projecting pre-authorized evidence. No source strings
/// (including model labels, task IDs, settlement references or responses) enter the journal.
/// </summary>
public static class EvidenceProjection
{
    public static IEnumerable<TelemetryEvent> Execution(TelemetryCorrelation correlation,
        ScheduledJob job, ExecutionRecord execution, IEnumerable<PersistedStageEvidence> stages)
    {
        if (correlation.Job != job.Work.Id || correlation.Execution != execution.ExecutionId ||
            correlation.Attempt != execution.Attempt?.AttemptId || job.DispatchId != execution.ExecutionId ||
            job.Work.TaskId != execution.TaskId || job.Work.ProjectId != execution.ProjectId ||
            job.Work.ProviderId != execution.ProviderId)
            throw new ArgumentException("Execution correlation does not match the job.", nameof(correlation));

        yield return new(correlation, Signal.Claims, job.Work.Id, 0, job.Version, job.EnqueuedAt, job.Claims);
        if (execution.Attempt is { } attempt && attempt.StartedAt >= job.EnqueuedAt)
            yield return new(correlation, Signal.QueueWaitTicks, execution.ExecutionId, 0, 1, attempt.StartedAt,
                (attempt.StartedAt - job.EnqueuedAt).Ticks);
        foreach (var stage in stages)
        {
            if (stage.ExecutionId != execution.ExecutionId)
                throw new ArgumentException("Stage belongs to a different execution.", nameof(stages));
            // The sequence is stable across pages. Encode stage and outcome as two closed enum slots.
            yield return new(correlation, Signal.ExecutionStage, execution.ExecutionId,
                checked(stage.Sequence * 2), 1, stage.Evidence.Timestamp, (int)stage.Evidence.Stage);
            yield return new(correlation, Signal.ExecutionStage, execution.ExecutionId,
                checked(stage.Sequence * 2 + 1), 1, stage.Evidence.Timestamp, (int)stage.Evidence.Outcome);
        }

        if (execution.FinishedAt is { } finished && execution.Completion is { } completion)
        {
            if (completion.CoordinationDuration is { } duration)
                yield return new(correlation, Signal.ExecutionDurationTicks, execution.ExecutionId, 0, 1, finished,
                    duration.Ticks);
            yield return new(correlation, Signal.ProviderSucceeded, execution.ExecutionId, 0, 1, finished,
                completion.ProviderStatus is { } status ? status == ExecutionStatus.Succeeded ? 1 : 0 : null);
            yield return new(correlation, Signal.CoordinatorAccepted, execution.ExecutionId, 0, 1, finished,
                completion.Outcome is { } outcome ? outcome == CoordinatedExecutionOutcome.Succeeded ? 1 : 0 : null);
        }
    }

    // All three amounts refer to one logical slot; unknown actuals remain explicit. Reuse the slot
    // on reconciliation, advance its revision, and use one account or per-attempt source per view.
    public static IEnumerable<TelemetryEvent> Accounting(TelemetryCorrelation correlation, Guid source, long slot,
        long revision, DateTimeOffset observedAt, ResourceDimension resource, decimal? estimate,
        decimal? reserved, decimal? actual)
    {
        yield return new(correlation, Signal.Estimate, source, slot, revision, observedAt, estimate, resource);
        yield return new(correlation, Signal.Reserved, source, slot, revision, observedAt, reserved, resource);
        yield return new(correlation, Signal.Actual, source, slot, revision, observedAt, actual, resource);
    }

    public static IEnumerable<TelemetryEvent> Capacity(TelemetryCorrelation correlation, CapacityAccount account,
        long revision, DateTimeOffset observedAt, ResourceDimension resource)
    {
        if (resource.Kind != account.Definition.Resource.Kind || resource.StartsAt != account.Definition.StartsAt ||
            resource.EndsAt != account.Definition.EndsAt)
            throw new ArgumentException("Capacity resource does not match its definition.", nameof(resource));

        yield return new(correlation, Signal.CapacityLimit, account.Definition.Id, 0, revision,
            observedAt, account.Definition.Limit, resource);
        yield return new(correlation, Signal.CapacityConsumed, account.Definition.Id, 0, revision,
            observedAt, account.Consumed, resource);
        yield return new(correlation, Signal.CapacityReserved, account.Definition.Id, 0, revision,
            observedAt, account.Reserved, resource);
    }

    public static IEnumerable<TelemetryEvent> Reservation(TelemetryCorrelation correlation,
        ResourceReservation reservation, CapacityAccount account, long slot, long revision, DateTimeOffset observedAt,
        ResourceDimension resource, decimal? estimate)
    {
        if (correlation.Job != reservation.JobId || reservation.AccountId != account.Definition.Id ||
            resource.Kind != account.Definition.Resource.Kind ||
            resource.StartsAt != account.Definition.StartsAt || resource.EndsAt != account.Definition.EndsAt)
            throw new ArgumentException("Reservation correlation does not match its account.", nameof(reservation));

        // Choose one authoritative account per resource when reporting spend; B can meter the same
        // attempt against multiple constraints. Assign a stable slot for the account and claim epoch.
        return Accounting(correlation, reservation.JobId, slot, revision, observedAt,
            resource, estimate, reservation.Reserved, reservation.Actual);
    }

    public static IEnumerable<TelemetryEvent> Quota(TelemetryCorrelation correlation, ProviderQuotaObservation observation)
    {
        if (observation.ExecutionId != correlation.Execution || correlation.Provider is null)
            throw new ArgumentException("Quota correlation does not match the execution.", nameof(observation));

        for (int bucket = 0; bucket < observation.Evidence.Buckets.Length; bucket++)
        {
            var item = observation.Evidence.Buckets[bucket];
            foreach (var (window, slot) in new[] { (item.Primary, 2L * bucket), (item.Secondary, 2L * bucket + 1) })
            {
                if (window is null) continue;
                yield return new(correlation, Signal.QuotaUsedPercent, observation.ObservationId, slot, 1,
                    observation.RecordedAt, window.UsedPercent);
                yield return new(correlation, Signal.QuotaWindowMinutes, observation.ObservationId, slot, 1,
                    observation.RecordedAt, window.WindowDurationMinutes);
            }
        }
    }

    public static TelemetryEvent QualityDecision(TelemetryCorrelation correlation, EvaluationCohort cohort,
        Guid decision, long revision, DateTimeOffset decidedAt, bool? accepted) =>
        new(correlation, Signal.QualityDecision, decision, 0, revision, decidedAt,
            accepted is { } value ? value ? 1 : 0 : null, Cohort: cohort);

    // One stable fixture ID per comparable reviewed observation, assigned by the evaluation catalogue.
    public static TelemetryEvent ReviewedFixture(TelemetryCorrelation correlation, EvaluationCohort cohort,
        Guid fixture, long revision, ReviewedRouteObservation observation) =>
        new(correlation, Signal.ReviewedFixture, fixture, 0, revision, observation.ReviewedAt,
            observation.VerifiedPass ? 1 : 0, Cohort: cohort);
}
