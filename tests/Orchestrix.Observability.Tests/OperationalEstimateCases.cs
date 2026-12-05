using System.Collections.Immutable;
using System.Text.Json;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Observability;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

internal static class OperationalEstimateCases
{
    internal static void Run()
    {
        var workspace = Guid.NewGuid();
        var task = Guid.NewGuid();
        var requester = Guid.NewGuid();
        var usd = new ResourceKey(ResourceKind.MonetarySpend, "USD");
        var clock = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        var jobs = new List<ScheduledJob>();
        var events = new List<ClarificationEvent>();
        var receipts = new List<RecordedSettlement>();
        var amounts = new[] { 0.10m, 0.20m, 0.30m, 0.27m };
        for (var n = 0; n < amounts.Length; n++)
        {
            var date = clock.AddDays(n - 3);
            var id = Guid.NewGuid();
            var work = new ScheduledWork(id, "provider", task.ToString(), workspace.ToString(), "v02:Analyze",
                "revision", ExecutionFunding.MeteredMonetary, [new(usd, 1)], date);
            var job = new ScheduledJob(work, ScheduledState.Completed, date, null, 1, 4,
                DispatchId: Guid.NewGuid(), TerminalConfirmed: true, Governed: true);
            jobs.Add(job);
            var inputs = new ScheduledStepInputs(new(1, "revision", "stage", WorkflowMode.Analyze, [], []),
                new(new(workspace.ToString(), task.ToString(), "revision"), requester, null, []), "fixture", [])
            { EngineeringPolicyDigest = "policy", MembershipRevision = 1, UsageQuote = new("prices-v1", date.AddDays(-1), date.AddDays(1), 1, true) };
            var context = new ExecutionContextReceipt(1, new string('A', 40), "policy", "model", "receiver", "Analyze",
                new(1024, 512, 128, 16), [], new string('B', 64)) { ModelRevision = "revision-2", QualifiedRuntimeVersion = new string('C', 64) };
            events.Add(new(Guid.NewGuid(), id, 1, ClarificationEventKind.Registered, date, requester, inputs, []));
            events.Add(new(Guid.NewGuid(), id, 2, ClarificationEventKind.Dispatched, date.AddSeconds(1), null,
                inputs with { ContextReceipt = context }, []));
            receipts.Add(new(new(Guid.NewGuid(), id, true, [new(usd, amounts[n])], "execution:" + job.DispatchId!.Value.ToString("N")), date.AddSeconds(3)));
        }
        var current = jobs[^1].Work.Id;
        var binding = new GitReviewBinding("private-fixture-alias", "private-fixture-id", "private-fixture/path", "main", new string('A', 40), new string('B', 40));
        var manifest = new DraftReviewManifest(workspace, task, current, requester, "revision", binding, "diff", "report", "policy", "accepted", ["required"]);
        var state = new SchedulingSnapshot([], [.. jobs], [], [.. receipts]) { Clarifications = [.. events], DraftIntents = [new(manifest, manifest.Seal(), clock.AddSeconds(5))] };
        var report = Read(state);
        Check(report.Finance.SpendingEstimate is { Version: 1, EligiblePaidDispatches: 1, ComparableDispatches: 1,
            EstimatedDispatches: 1, EstimatedUsd: 0.20m, CoveredEstimatedUsd: 0.20m, PairedSettlements: 1,
            PairedEstimatedUsd: 0.20m, PairedActualUsd: 0.27m, ActualMinusEstimatedUsd: 0.07m });
        Check(report.Effects.Single().Estimate is { PriorDispatches: 3, PriorKnownCharges: 3, EstimatedUsd: 0.20m });
        Check(report.Finance.MaximumMinusActualUsd == 0.73m);
        var broad = Read(state, -3);
        Check(broad.Finance.SpendingEstimate is { EligiblePaidDispatches: 4, EstimatedDispatches: 1, EstimatedUsd: null,
            CoveredEstimatedUsd: 0.20m, PairedSettlements: 1, ActualMinusEstimatedUsd: 0.07m });
        var repo = report.Finance.Attribution.Single(c => c.Dimension == "repository");
        Check(repo.Value.Length == 64 && repo.KnownUsd == .27m &&
            report.Finance.Attribution.Single(c => c.Dimension == "repository-base").Value != repo.Value);
        Check(!JsonSerializer.Serialize(report).Contains("private-fixture", StringComparison.Ordinal));
        Check(Read(state with { DraftIntents = [] }).Finance.Attribution.Single(c => c.Dimension == "repository").Value == "unbound");
        var missing = Read(state with { Settlements = [.. receipts.Skip(1)] });
        Check(missing.Effects.Single().Estimate is { PriorDispatches: 3, PriorKnownCharges: 2, EstimatedUsd: null });
        Check(missing.Finance.SpendingEstimate is { PairedSettlements: 0, ActualMinusEstimatedUsd: null });
        var future = receipts[0] with { RecordedAt = clock.AddSeconds(1) };
        Check(Read(state with { Settlements = [future, .. receipts.Skip(1)] }).Effects.Single().Estimate is { PriorKnownCharges: 2, EstimatedUsd: null });
        var unknownTarget = Read(state with { Settlements = [.. receipts.Take(3)] });
        Check(unknownTarget.Finance.SpendingEstimate is { EstimatedUsd: 0.20m, PairedSettlements: 0, PairedActualUsd: null, ActualMinusEstimatedUsd: null });
        var altered = events.Select(c => c.JobId == jobs[0].Work.Id && c.Kind == ClarificationEventKind.Dispatched
            ? c with { Inputs = c.Inputs with { UsageQuote = c.Inputs.UsageQuote! with { PriceVersion = "new" } } } : c).ToImmutableArray();
        Check(Read(state with { Clarifications = altered }).Effects.Single().Estimate is { PriorDispatches: 2, EstimatedUsd: null });
        var repeat = receipts[0] with { Evidence = receipts[0].Evidence with { Id = Guid.NewGuid() } };
        Check(Read(state with { Settlements = [.. receipts, repeat] }).Finance.SpendingEstimate!.EstimatedUsd == .20m);
        var overlap = events.Select(c => c.JobId == jobs[0].Work.Id && c.Kind == ClarificationEventKind.Dispatched
            ? c with { RecordedAt = clock.AddSeconds(1) } : c).ToImmutableArray();
        Check(Read(state with { Clarifications = overlap }).Effects.Single().Estimate is { PriorDispatches: 2, EstimatedUsd: null });

        OperationalIntelligenceReport Read(SchedulingSnapshot snapshot, int days = 0) =>
            OperationalIntelligence.Project(snapshot, workspace, clock.AddDays(days), clock.AddDays(1), task, requester);
        static void Check(bool ok) { if (!ok) throw new InvalidOperationException("Dispatch-cutoff USD forecast evidence failed."); }
    }
}
