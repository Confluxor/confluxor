using System.Collections.Immutable;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Worker.Management;

/// <summary>Rebuilds only trusted facts from the existing scheduler/execution ledgers.</summary>
internal static class OutcomeReportingReceipts
{
    public static async Task<ImmutableArray<OutcomeSignal>> ReadAsync(Guid workspace, SchedulingSnapshot snapshot,
        IOrchestrationPersistence persistence, ReportingWorkspace policy, DateTimeOffset now, CancellationToken token)
    {
        var result = ImmutableArray.CreateBuilder<OutcomeSignal>();
        var rows = snapshot.Clarifications.Where(e => e.Kind == ClarificationEventKind.Registered &&
            e.Inputs.Authority.Scope.Workspace == workspace.ToString("D")).OrderBy(e => e.RecordedAt).ToArray();
        if (rows.Length > 10000) throw new InvalidOperationException("Reporting history bound exceeded.");
        var rehearsals = snapshot.Jobs.Where(job => job.Work.ProviderId == "offline-rehearsal" &&
            job.Work.WorkReference.StartsWith("v02", StringComparison.Ordinal)).Select(job => job.Work.Id).ToHashSet();
        foreach (var row in rows)
        {
            if (!Guid.TryParse(row.Inputs.Authority.Scope.Task, out var task) || row.Inputs.Definition is null) continue;
            result.Add(new(workspace, "scheduler", row.Id, 1, row.RecordedAt, row.RecordedAt, task,
                OutcomeSignalKind.Admission, Admission: new(row.Inputs.Authority.Requester, row.Inputs.Authority.Owner,
                    row.Inputs.Definition.Mode, row.Inputs.Authority.Scope.Revision,
                    HumanInitiated: policy.Humans.Any(h => h.Principal == row.Inputs.Authority.Requester && h.Human),
                    Synthetic: rehearsals.Contains(row.JobId) || !policy.SyntheticRuns.IsDefault && policy.SyntheticRuns.Contains(row.JobId))));
        }
        // All execution records in task scope, including historical retries; never only the latest dispatch id.
        var tasks = result.Select(e => e.Task).Distinct().ToArray();
        if (tasks.Length > 1000) throw new InvalidOperationException("Reporting task bound exceeded.");
        var count = 0;
        foreach (var task in tasks)
        {
            HistoryCursor? cursor = null;
            do
            {
                var page = await persistence.ReadExecutionHistoryAsync(task.ToString("D"), workspace.ToString("D"), new(200, cursor), token);
                foreach (var execution in page.Items)
                {
                    if (++count > 20000) throw new InvalidOperationException("Reporting attempt bound exceeded.");
                    // A persisted start plus interruption is uncertain even when a recovery record carries zero attempts.
                    // Only confirmed terminal non-invocation can be excluded from expected metering coverage.
                    if (execution.Attempt is not { } attempt || execution.Completion is
                        { State: PersistedExecutionState.Completed or PersistedExecutionState.Failed or
                            PersistedExecutionState.Cancelled or PersistedExecutionState.TimedOut, Consumption.Attempts: 0 }) continue;
                    var usage = execution.Completion?.Consumption.Tokens;
                    var observed = execution.FinishedAt ?? attempt.StartedAt;
                    result.Add(new(workspace, "execution", execution.ExecutionId, 1, attempt.StartedAt, observed, task,
                        OutcomeSignalKind.Attempt, Attempt: new(attempt.AttemptId, usage?.InputTokens, usage?.OutputTokens,
                            policy.Metering.IsDefault ? null : policy.Metering.FirstOrDefault(m => m.Attempt == attempt.AttemptId)?.Regime, OutcomeTokenSemantics.CacheIncludedInInput, usage?.CachedInputTokens, usage?.ReasoningOutputTokens)));
                }
                cursor = page.Next;
            } while (cursor is not null);
        }
        // A pause is not a proven owner decision or input gap; structured human annotations may classify it.
        foreach (var opened in snapshot.Clarifications.Where(e => e.Kind == ClarificationEventKind.Opened &&
                     e.Inputs.Authority.Scope.Workspace == workspace.ToString("D")))
        {
            if (result.Count >= 20000) throw new InvalidOperationException("Reporting signal bound exceeded.");
            if (!Guid.TryParse(opened.Inputs.Authority.Scope.Task, out var task)) continue;
            var answer = snapshot.Clarifications.Where(e => e.JobId == opened.JobId && e.Version > opened.Version &&
                e.Kind == ClarificationEventKind.Answered).OrderBy(e => e.Version).FirstOrDefault();
            result.Add(new(workspace, "clarification", opened.Id, 1, opened.RecordedAt,
                answer?.RecordedAt ?? opened.RecordedAt, task, OutcomeSignalKind.Clarification,
                Clarification: new(OutcomeCause.Unknown, opened.RecordedAt, answer?.RecordedAt)));
        }
        return result.ToImmutable();
    }

    public static ImmutableArray<OutcomeMembership> Memberships(SchedulingSnapshot snapshot, ReportingWorkspace policy)
    {
        var results = ImmutableArray.CreateBuilder<OutcomeMembership>();
        foreach (var group in snapshot.MembershipEvents.Where(e => e.Membership.Workspace == policy.Workspace)
                     .GroupBy(e => e.Membership.Principal))
        {
            var events = group.OrderBy(e => e.Membership.Revision).ToArray();
            bool? human = policy.Humans.FirstOrDefault(h => h.Principal == group.Key)?.Human;
            for (var i=0; i<events.Length; i++)
            {
                if (i+1<events.Length && events[i+1].RecordedAt <= events[i].RecordedAt) continue;
                results.Add(new(policy.Workspace, group.Key, events[i].RecordedAt,
                    i+1<events.Length ? events[i+1].RecordedAt : null,
                    events[i].Membership.Status == MembershipStatus.Active, human));
            }
        }
        return results.ToImmutable();
    }
}
