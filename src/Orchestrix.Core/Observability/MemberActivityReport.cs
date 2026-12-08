using System.Collections.Immutable;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Core.Observability;

public sealed record MemberModeActivity(WorkflowMode Mode, int DistinctRequested, int DistinctProduced,
    int DistinctCompleted, int DispatchIntents, int ConfirmedAttempts, int Retries, int UnknownAttemptCount,
    int FailedOutcomes, int KnownOutcomes, int ClarifiedRequests, decimal? FailureRate,
    decimal? ClarificationRate, decimal? MeanSecondsToOutcome);

public sealed record MemberActivityReport(DateTimeOffset FromUtc, DateTimeOffset ToUtc, string Currency,
    DateTimeOffset BalanceAsOfUtc, MemberCreditBalance? Balance, ImmutableArray<MemberModeActivity> Modes,
    int SubscriptionAttempts, int UnratedAttempts, int SettledUsdAttempts, decimal ProviderSettledUsd,
    int? DraftsPublished);

/// <summary>Projects the durable B ledger and I execution evidence with current workspace authority.</summary>
public sealed class MemberActivityReports(IAtomicSchedulingStorage storage, IOrchestrationPersistence? executions = null)
{
    public async Task<MemberActivityReport?> ReadAsync(Guid workspace, Guid actor, Guid? member,
        DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken token = default)
    {
        if (fromUtc.Offset != TimeSpan.Zero || toUtc.Offset != TimeSpan.Zero || toUtc <= fromUtc)
            throw new ArgumentException("A half-open UTC reporting period is required.");
        var snapshot = await storage.ReadAsync(token).ConfigureAwait(false);
        var asOf = DateTimeOffset.UtcNow;
        var tx = new SchedulingTransaction(snapshot, asOf.AddTicks(-(asOf.Ticks % TimeSpan.TicksPerMicrosecond)));
        if (!Allowed(tx)) return null;

        var histories = snapshot.Clarifications.ToLookup(e => e.JobId);
        var jobs = snapshot.Jobs.Select(job => (Job: job, Events: histories[job.Work.Id].ToArray()))
            .Where(row => row.Events.FirstOrDefault()?.Inputs is { } input &&
                Guid.TryParse(input.Authority.Scope.Workspace, out var scope) && scope == workspace &&
                (member is null || member.Value == input.Authority.Requester) && input.Definition is not null)
            .OrderBy(row => row.Events.FirstOrDefault(e => e.Kind == ClarificationEventKind.Dispatched)?.RecordedAt)
            .ThenBy(row => row.Job.Work.Id);
        var accounts = snapshot.Accounts.ToDictionary(a => a.Definition.Id);
        var rows = snapshot.Reservations.ToLookup(r => r.JobId);
        var settlements = snapshot.Settlements.ToLookup(s => s.Evidence.JobId);
        var previouslyAttempted = new HashSet<(string? Project, string Task, WorkflowMode Mode)>();
        var activity = new List<Activity>();
        foreach (var row in jobs)
        {
            var job = row.Job;
            var mode = row.Events[0].Inputs.Definition!.Mode;
            var item = (job.Work.ProjectId, job.Work.TaskId, mode);
            var inPeriod = job.EnqueuedAt >= fromUtc && job.EnqueuedAt < toUtc;
            var localBuild = mode == WorkflowMode.Build && job.Work.Funding == ExecutionFunding.Local &&
                row.Events[0].Inputs.EngineeringPolicyDigest is not null;
            var execution = !localBuild && job.DispatchId is { } dispatch && executions is not null
                ? await executions.GetExecutionAsync(dispatch, token).ConfigureAwait(false) : null;
            if (execution is not null && (execution.TaskId != job.Work.TaskId ||
                execution.ProjectId != job.Work.ProjectId || execution.ProviderId != job.Work.ProviderId))
                throw new InvalidOperationException("Execution does not match workspace work.");
            var completion = execution?.Completion;
            var observed = rows[job.Work.Id].Where(r => r.Epoch == job.Lease?.Epoch).ToArray();
            var invoked = completion?.Consumption.Attempts ?? observed
                .FirstOrDefault(r => accounts[r.AccountId].Definition.Resource.Kind == ResourceKind.Attempts)?.Actual;
            var retry = invoked == 1 && !previouslyAttempted.Add(item);
            if (!inPeriod) continue;
            var costs = observed.Where(r => accounts[r.AccountId].Definition.Resource is { Currency: "USD" } key &&
                key.Kind == SchedulingTransaction.ProviderCostKind(job.Work.Funding)).Select(r => r.Actual).Distinct().ToArray();
            if (costs.Length > 1) throw new InvalidOperationException("Provider cost evidence disagrees.");
            var outcome = completion?.Outcome;
            var build = localBuild ? BuildOutcome(job, settlements[job.Work.Id]) : null;
            // Generated inference stages remain visible as attempts. They are not separate engineering tasks.
            var taskRequest = !job.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal);
            var produced = build is not null || completion?.ProviderStatus == ExecutionStatus.Succeeded;
            var completed = build?.Passed ?? outcome == CoordinatedExecutionOutcome.Succeeded;
            var finished = build?.At ?? execution?.FinishedAt;
            var known = build is not null || outcome.HasValue;
            activity.Add(new(item, job.Work.Funding, job.DispatchId is not null, invoked, retry,
                taskRequest, produced, completed, known,
                row.Events.Any(e => e.Kind is ClarificationEventKind.Opened or ClarificationEventKind.FollowUp),
                finished is { } finish && known && finish >= job.EnqueuedAt
                    ? (finish - job.EnqueuedAt).Ticks / (decimal)TimeSpan.TicksPerSecond : null,
                costs.SingleOrDefault()));
        }

        // Recheck current membership after external history reads. The aggregates use the original ledger snapshot.
        if (executions is not null)
        {
            var latest = new SchedulingTransaction(await storage.ReadAsync(token).ConfigureAwait(false),
                asOf.AddTicks(-(asOf.Ticks % TimeSpan.TicksPerMicrosecond)));
            if (!Allowed(latest)) return null;
        }
        var modes = activity.GroupBy(a => a.Item.Mode).OrderBy(g => g.Key).Select(g =>
        {
            var known = g.Count(a => a.KnownOutcome);
            var failed = g.Count(a => a.KnownOutcome && !a.Completed);
            var clarified = g.Count(a => a.Clarified);
            var tasks = g.Where(a => a.TaskRequest);
            return new MemberModeActivity(g.Key, tasks.Select(a => a.Item).Distinct().Count(),
                tasks.Where(a => a.Produced).Select(a => a.Item).Distinct().Count(),
                tasks.Where(a => a.Completed).Select(a => a.Item).Distinct().Count(),
                g.Count(a => a.Dispatched), g.Count(a => a.Invoked == 1), g.Count(a => a.Retry),
                g.Count(a => a.Dispatched && a.Invoked is null), failed, known, clarified,
                known == 0 ? null : failed / (decimal)known, clarified / (decimal)g.Count(),
                g.Average(a => a.Seconds));
        }).ToImmutableArray();
        var balance = member is { } principal ? tx.GetMemberCredit(workspace, principal) :
            Rollup(snapshot.MemberCreditEvents.Where(e => e.Workspace == workspace).Select(e => e.Member)
                .Distinct().Select(id => tx.GetMemberCredit(workspace, id)!));
        return new(fromUtc, toUtc, "USD", asOf, balance, modes,
            activity.Count(a => a.Invoked == 1 && a.Funding == ExecutionFunding.Subscription),
            activity.Count(a => a.Invoked == 1 && a.Funding != ExecutionFunding.Subscription && a.Cost is null),
            activity.Count(a => a.Invoked == 1 && a.Cost.HasValue), activity.Sum(a => a.Cost ?? 0), DraftsPublished: null);

        bool Allowed(SchedulingTransaction state) => member is { } target
            ? state.CanReadMemberActivity(workspace, actor, target)
            : state.IsWorkspaceAdministrator(workspace, actor);
    }

    private static (bool Passed, DateTimeOffset At)? BuildOutcome(ScheduledJob job,
        IEnumerable<RecordedSettlement> settlements)
    {
        if (job is not { Governed: true, State: ScheduledState.Completed, TerminalConfirmed: true,
                Work.Funding: ExecutionFunding.Local }) return null;
        const string accepted = "t04-candidate:";
        const string failed = "v02-verification-failed:";
        // The local Build publishes the candidate reference in its terminal scheduler transaction.
        // It has no coordinator completion for its synthetic local-check dispatch.
        foreach (var receipt in settlements.Where(s => s.Evidence.TerminalConfirmed &&
                     s.RecordedAt >= job.EnqueuedAt).OrderByDescending(s => s.RecordedAt))
        {
            var reference = receipt.Evidence.EvidenceReference;
            if (job.Reason == SchedulingReason.None && IsArtifact(reference, accepted))
                return (true, receipt.RecordedAt);
            if (job.Reason == SchedulingReason.WorkUnavailable && IsArtifact(reference, failed))
                return (false, receipt.RecordedAt);
        }
        return null;

        static bool IsArtifact(string reference, string prefix) =>
            reference.StartsWith(prefix, StringComparison.Ordinal) &&
            reference.Length == prefix.Length + 64 && reference[prefix.Length..].All(char.IsAsciiHexDigit);
    }

    private static MemberCreditBalance Rollup(IEnumerable<MemberCreditBalance> balances) =>
        balances.Aggregate(new MemberCreditBalance(0, 0, 0, 0, 0, null), (sum, b) =>
            new(sum.AvailableUsd + b.AvailableUsd, sum.ReservedUsd + b.ReservedUsd,
                sum.SettledUsd + b.SettledUsd, sum.RevokedUsd + b.RevokedUsd,
                sum.UnresolvedUsd + b.UnresolvedUsd, null));

    private sealed record Activity((string? Project, string Task, WorkflowMode Mode) Item, ExecutionFunding Funding,
        bool Dispatched, decimal? Invoked, bool Retry, bool TaskRequest, bool Produced, bool Completed, bool KnownOutcome,
        bool Clarified, decimal? Seconds, decimal? Cost);
}
