using Confluxor.Core.Observability;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;

namespace Confluxor.Worker.Management;

internal static class OperationalMeasurements
{
    internal static async Task<OperationalSample> ReadAsync(IOrchestrationPersistence history, SchedulingSnapshot snapshot,
        Guid workspace, OperationalRule rule, DateTimeOffset now, CancellationToken token)
    {
        var from = now.AddSeconds(-rule.WindowSeconds);
        if (rule.Baseline is { } baseline)
        {
            if (baseline.ReferenceEnd > from) from = baseline.ReferenceEnd;
            if (from >= now || now >= baseline.ValidUntil) return new(null, 0, now);
            var report = await OperationalIntelligence.ProjectAsync(snapshot, history, workspace, from, now, baseline.Task, null, token);
            return Compare(snapshot, report, baseline, rule.Metric, now);
        }
        var scoped = snapshot.Clarifications.Where(c => c.Kind == ClarificationEventKind.Registered &&
            c.Inputs.MembershipRevision.HasValue && c.Inputs.Authority.Scope.Workspace == workspace.ToString("D") && c.Inputs.EngineeringPolicyDigest is not null)
            .Select(c => c.JobId).ToHashSet();
        var jobs = snapshot.Jobs.Where(j => scoped.Contains(j.Work.Id)).ToArray();
        // Outstanding safety conditions include old admissions. Window controls sample freshness.
        if (rule.Metric == OperationalMetric.QueueAgeSeconds)
        {
            var pending = jobs.Where(j => j.State is ScheduledState.Queued or ScheduledState.Deferred && j.EligibleAt <= now).ToArray();
            return new(pending.Length == 0 ? 0 : (now - pending.Min(j => j.EligibleAt)!.Value).Ticks / (decimal)TimeSpan.TicksPerSecond, 1, now);
        }
        if (rule.Metric == OperationalMetric.ReconciliationBacklog)
            return new(jobs.Count(j => j.State == ScheduledState.ReconciliationRequired), 1, now);
        if (rule.Metric == OperationalMetric.HeldUsd)
        {
            var holds = snapshot.Accounts.Where(a => a.Definition.WorkspaceFundingOwner == workspace && a.Definition.Resource.Currency == "USD").ToArray();
            return new(holds.Length == 0 ? null : holds.Sum(a => a.Reserved), holds.Length == 0 ? 0 : 1, now);
        }
        if (rule.Metric == OperationalMetric.Timeouts)
        {
            var timeouts = await OperationalIntelligence.ProjectAsync(snapshot, history, workspace, from, now, null, null, token);
            var observation = timeouts.Quality.Metrics.FirstOrDefault(m => m.Metric == "provider-timeout-rate");
            return new(observation?.Numerator, observation?.Denominator ?? 0, now);
        }
        var projection = OperationalIntelligence.Project(snapshot, workspace, from, now);
        return rule.Metric switch
        {
            OperationalMetric.SettledUsd => new(projection.Finance.UnknownCharges == 0 ? projection.Finance.KnownSettledUsd : null, 1, now),
            OperationalMetric.SettlementDiscrepancies => new(projection.Finance.Discrepancies, 1, now),
            OperationalMetric.FailureRate => Rate("failed"),
            OperationalMetric.VerificationPassRate => Rate("required-checks-pass"),
            OperationalMetric.FirstPassRate => Rate("first-pass-verified"),
            OperationalMetric.ClarificationRate => Rate("clarification"),
            _ => new(null, 0, now)
        };
        OperationalSample Rate(string metric)
        {
            var row = projection.Quality.Metrics.FirstOrDefault(m => m.Metric == metric);
            return new(row?.Value, row?.Denominator ?? 0, now);
        }
    }

    internal static OperationalSample Compare(SchedulingSnapshot snapshot, OperationalIntelligenceReport report,
        OperationalBaseline b, OperationalMetric metric, DateTimeOffset now)
    {
        var inputs = snapshot.Clarifications.Where(c => c.Kind == ClarificationEventKind.Dispatched && c.Inputs.Authority.Scope.Task == b.Task.ToString("D"))
            .ToLookup(c => c.JobId);
        var authors = report.Effects.Where(e => e.Role == "author" && e.Dispatch.HasValue).ToArray();
        var comparable = authors.Where(e => e.Funding == b.Funding && inputs[e.Job].Any(c => c.Inputs.ContextReceipt is { } context &&
            context.ComparableAuthorInputSha256 == b.InputDigest && context.Budget.ReservedOutputTokens == b.OutputLimit)).ToArray();
        if (authors.Length > 0 && comparable.Length == 0) return new(null, 0, now, "IncomparableCohort");
        var model = comparable.Where(e => e.Provider == b.Provider && e.Model == b.Model).ToArray();
        if (model.Any(e => e.ModelRevision != b.ModelRevision || e.QualifiedRuntimeVersion != b.QualifiedRuntimeVersion)) return new(null, model.Length, now, "ChangedModelIdentity");
        if (metric == OperationalMetric.RoutingShare)
            return new(comparable.Length == 0 ? null : (decimal)model.Length / comparable.Length, comparable.Length, now);
        var values = new List<decimal>();
        foreach (var e in model)
        {
            var run = report.Effects.Where(x => x.Run == e.Run).ToArray();
            bool? passed = run.FirstOrDefault(x => x.Role == "Build") is { } parent ?
                Verification(snapshot, parent.Job) : null;
            var receipt = inputs[e.Job].FirstOrDefault()?.Inputs.ContextReceipt;
            decimal? value = metric switch
            {
                OperationalMetric.VerificationPassRate => passed.HasValue ? passed.Value ? 1 : 0 : null,
                OperationalMetric.FirstPassRate => passed.HasValue ? passed.Value && !run.Any(x => Confluxor.Core.Workflows.BuildStageRole.IsAuthorRevision(x.Role) && x.Dispatch.HasValue) ? 1 : 0 : null,
                OperationalMetric.MeanCostUsd => e.ActualUsd,
                OperationalMetric.MeanOutputTokens => e.OutputTokens,
                OperationalMetric.MeanLatencyMs => e.DurationMs,
                OperationalMetric.OutputTokensPerSecond => e.DurationMs > 0 ? 1000 * e.OutputTokens / e.DurationMs : null,
                OperationalMetric.ContextBudgetBytes => receipt?.Budget.MaximumInputBytes,
                OperationalMetric.ProviderFailureRate => e.ProviderOutcome is null ? null : e.ProviderOutcome == "Succeeded" ? 0 : 1,
                _ => null
            };
            if (value.HasValue) values.Add(value.Value);
        }
        // A complete matched cohort includes failures and unknowns. Do not qualify a favorable subset.
        return new(values.Count > 0 && values.Count == model.Length ? values.Average() : null, values.Count, now);
    }

    internal static OperationalSample Host(RuntimeHistory history, OperationalRule rule, DateTimeOffset now)
    {
        var eligible = history.Samples.Where(s => s.ObservedAt <= now && s.ObservedAt > now.AddSeconds(-rule.WindowSeconds)).OrderBy(s => s.ObservedAt).ToArray();
        if (eligible.Length == 0) return new(null, 0, now);
        var last = eligible[^1];
        decimal? current = rule.Metric switch
        {
            OperationalMetric.WorkingSetBytes => last.ResidentBytes,
            OperationalMetric.StorageFreeBytes => last.VolumeBytes - last.VolumeUsedBytes,
            OperationalMetric.ProcessCpuCores => (decimal?)last.ProcessCpuCores,
            OperationalMetric.WorkerUnavailable => last.WorkerCapacity > 0 ? last.ReadyWorkers == 0 ? 1 : 0 : null,
            OperationalMetric.DatabaseUnavailable => last.DatabaseHealth.ToLowerInvariant() switch { "healthy" => 0, "unavailable" => 1, _ => null },
            OperationalMetric.UnavailableProviders => last.Providers.Length > 0 && last.Providers.All(p => p.Health is "healthy" or "degraded" or "unavailable")
                ? last.Providers.Count(p => p.Health == "unavailable") : null,
            OperationalMetric.TelemetryLoss => Delta(s => s.ExpiredUndelivered + s.TraceEvictions + s.DroppedTraceExports),
            OperationalMetric.ExportFailures => Delta(s => s.ExportFailures),
            OperationalMetric.SampleFailures => Delta(s => s.SampleFailures),
            // Service liveness across a full process outage needs an external observer.
            OperationalMetric.ServiceUnavailable => last.ManagementReady is {} ready ? ready ? 0 : 1 : null,
            _ => null
        };
        return new(current, current.HasValue ? eligible.Length : 0, last.ObservedAt);
        decimal? Delta(Func<RuntimeObservation, long> read)
        {
            var first = eligible.FirstOrDefault(s => s.ProcessInstance == last.ProcessInstance);
            return first == null || first == last || read(last) < read(first) ? null : read(last) - read(first);
        }
    }

    private static bool? Verification(SchedulingSnapshot snapshot, Guid job)
    {
        foreach (var item in snapshot.Settlements.Where(s => s.Evidence.JobId == job && s.Evidence.TerminalConfirmed))
        {
            if (item.Evidence.EvidenceReference.StartsWith("t04-candidate:", StringComparison.Ordinal)) return true;
            if (item.Evidence.EvidenceReference.StartsWith("v02-verification-failed:", StringComparison.Ordinal)) return false;
        }
        return null;
    }
}
