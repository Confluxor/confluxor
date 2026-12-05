using System.Security.Cryptography;
using System.Text;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Core.Observability;

public sealed record OperationalEstimate(int Version, int PriorDispatches, int PriorKnownCharges, decimal? EstimatedUsd);
public sealed record OperationalEstimateSummary(int Version, int EligiblePaidDispatches, int ComparableDispatches,
    int EstimatedDispatches, int PairedSettlements, decimal? EstimatedUsd, decimal? CoveredEstimatedUsd,
    decimal? PairedEstimatedUsd, decimal? PairedActualUsd, decimal? ActualMinusEstimatedUsd);

public static partial class OperationalIntelligence
{
    private const int EstimateVersion = 1;
    private const int MinimumPriceSamples = 3;
    private const int MaximumPriceSamples = 32;
    private static readonly TimeSpan EstimateLookback = TimeSpan.FromDays(30);

    private sealed record PriceCohort(Guid Requester, Guid Task, string TaskRevision, string Role, string Provider,
        string Model, string ModelRevision, string QualifiedRuntime, string PriceVersion, ExecutionFunding Funding,
        string RepositoryRevision, string InputDigest, ExecutionContextBudget Limits, decimal MaximumUsd);
    private sealed record HistoricalCharge(PriceCohort Cohort, Guid Job, DateTimeOffset Dispatched,
        DateTimeOffset? Observed, decimal? ActualUsd);

    private static Dictionary<Guid, OperationalEstimate> EstimateDispatches(List<Work> work, Work[] inWindow,
        ILookup<Guid, ClarificationEvent> checkpoints, Guid workspace)
    {
        var targets = inWindow.Where(w => w.Job.DispatchId.HasValue && Commercial(w.Job.Work.Funding))
            .Select(w => w.Job.Work.Id).ToHashSet();
        var estimates = new Dictionary<Guid, OperationalEstimate>();
        if (targets.Count == 0) return estimates;

        var parents = work.Where(w => w.Run == w.Job.Work.Id).ToDictionary(w => w.Run);
        var history = new List<HistoricalCharge>();
        foreach (var row in work)
        {
            var job = row.Job;
            if (!Commercial(job.Work.Funding) || job.DispatchId is null || !job.Governed ||
                job.Work.ProjectId != workspace.ToString("D") || job.Work.TaskId != row.Task.ToString("D") ||
                !parents.TryGetValue(row.Run, out var parent) || row.Task != parent.Task || row.Requester != parent.Requester ||
                job.Work.WorkVersion != parent.Job.Work.WorkVersion) continue;

            // The last registered checkpoint can be newer than the decision. Only the immutable
            // dispatch checkpoint identifies the features available at the prediction cutoff.
            var dispatches = checkpoints[job.Work.Id].Where(c => c.Kind == ClarificationEventKind.Dispatched).Take(2).ToArray();
            if (dispatches.Length != 1) continue;
            var dispatch = dispatches[0];
            if (dispatch.Inputs.ContextReceipt is not { } context ||
                dispatch.Inputs.UsageQuote is not { Enforceable: true } quote || string.IsNullOrWhiteSpace(quote.PriceVersion) ||
                quote.ValidFrom > dispatch.RecordedAt || quote.ExpiresAt <= dispatch.RecordedAt ||
                string.IsNullOrWhiteSpace(context.Model) || string.IsNullOrWhiteSpace(context.ModelRevision) ||
                !Digest(context.QualifiedRuntimeVersion) || !Digest(context.RepositoryRevision, git: true)) continue;
            var input = context.ComparableAuthorInputSha256 ?? context.PromptSha256;
            if (!Digest(input)) continue;

            var costKind = job.Work.Funding == ExecutionFunding.PrepaidMonetaryCredit ? ResourceKind.PrepaidDebit : ResourceKind.MonetarySpend;
            var usd = new ResourceKey(costKind, "USD");
            if (!job.Work.Resources.Any(r => r.Resource == usd && r.Amount == quote.MaximumUsd)) continue;
            var observations = row.Receipts.Where(s => s.Evidence.TerminalConfirmed && s.RecordedAt >= dispatch.RecordedAt)
                .SelectMany(s => s.Evidence.Observations.Where(o => o.Resource == usd && o.Amount.HasValue)
                    .Select(o => (s.RecordedAt, Amount: o.Amount!.Value))).OrderBy(o => o.RecordedAt).ToArray();
            var cohort = new PriceCohort(row.Requester, row.Task, job.Work.WorkVersion, row.Role, job.Work.ProviderId,
                context.Model, context.ModelRevision, context.QualifiedRuntimeVersion!, quote.PriceVersion,
                job.Work.Funding, context.RepositoryRevision, input, context.Budget, quote.MaximumUsd);
            // Exact duplicate confirmations count once. A contradictory amount disqualifies this source.
            var known = observations.Length > 0 && observations.All(o => o.Amount == observations[0].Amount);
            history.Add(new(cohort, job.Work.Id, dispatch.RecordedAt, known ? observations[0].RecordedAt : null,
                known ? observations[0].Amount : null));
        }

        foreach (var cohort in history.GroupBy(h => h.Cohort))
        {
            var previous = new Queue<HistoricalCharge>(MaximumPriceSamples);
            foreach (var batch in cohort.OrderBy(h => h.Dispatched).ThenBy(h => h.Job).GroupBy(h => h.Dispatched))
            {
                while (previous.TryPeek(out var earliest) && batch.Key - earliest.Dispatched > EstimateLookback)
                    previous.Dequeue();
                var known = previous.Where(h => h.Observed < batch.Key).ToArray();
                var estimate = new OperationalEstimate(EstimateVersion, previous.Count, known.Length,
                    known.Length >= MinimumPriceSamples && known.Length == previous.Count ? known.Average(h => h.ActualUsd) : null);
                foreach (var item in batch)
                    if (targets.Contains(item.Job)) estimates.Add(item.Job, estimate);
                // Concurrent decisions cannot train one another. The stable job tie-break determines the trailing 32.
                foreach (var item in batch)
                {
                    if (previous.Count == MaximumPriceSamples) previous.Dequeue();
                    previous.Enqueue(item);
                }
            }
        }
        return estimates;
    }

    private static bool Commercial(ExecutionFunding funding) =>
        funding is ExecutionFunding.MeteredMonetary or ExecutionFunding.PrepaidMonetaryCredit;

    private static bool Digest(string? value, bool git = false) =>
        value is not null && (value.Length == 64 || git && value.Length == 40) && value.All(char.IsAsciiHexDigit);

    private static OperationalEstimateSummary SummarizeEstimates(OperationalEffect[] paid)
    {
        var eligible = paid.Where(e => e.Dispatch.HasValue).ToArray();
        var covered = eligible.Where(e => e.Estimate?.EstimatedUsd.HasValue == true).ToArray();
        var paired = covered.Where(e => e.ActualUsd.HasValue).ToArray();
        decimal? subtotal = covered.Length > 0 ? covered.Sum(e => e.Estimate!.EstimatedUsd!.Value) : null;
        decimal? pairedExpected = paired.Length > 0 ? paired.Sum(e => e.Estimate!.EstimatedUsd!.Value) : null;
        decimal? pairedActual = paired.Length > 0 ? paired.Sum(e => e.ActualUsd!.Value) : null;
        return new(EstimateVersion, eligible.Length, eligible.Count(e => e.Estimate is not null), covered.Length,
            paired.Length, covered.Length == eligible.Length ? subtotal : null, subtotal, pairedExpected,
            pairedActual, pairedActual - pairedExpected);
    }

    private sealed record RepositoryScope(string Repository, string Base);

    private static Dictionary<Guid, RepositoryScope> RepositoryScopes(SchedulingSnapshot snapshot, Guid workspace,
        Dictionary<Guid, Work> parents)
    {
        var scopes = new Dictionary<Guid, RepositoryScope>();
        // An imported ticket container can differ from the repository that was actually reviewed.
        // Exact approved manifests carry an independently verified repository identity and pinned Git base.
        foreach (var run in snapshot.DraftIntents.Select(i => i.Manifest).Where(m => m.Workspace == workspace &&
            parents.TryGetValue(m.Run, out var parent) && parent.Task == m.Task &&
            parent.Job.Work.WorkVersion == m.TaskRevision && Digest(m.Git.BaseCommit, git: true)).GroupBy(m => m.Run))
        {
            var bindings = run.Select(m => m.Git).Select(g => (g.RepositoryKey, g.RepositoryId, g.Repository, g.BaseCommit)).Distinct().Take(2).ToArray();
            if (bindings.Length != 1) continue;
            var git = bindings[0];
            if (string.IsNullOrWhiteSpace(git.RepositoryKey) || string.IsNullOrWhiteSpace(git.RepositoryId) ||
                string.IsNullOrWhiteSpace(git.Repository)) continue;
            var repo = Alias(workspace, git.RepositoryKey, git.RepositoryId, git.Repository);
            scopes.Add(run.Key, new(repo, Alias(workspace, repo, git.BaseCommit)));
        }
        return scopes;
    }

    private static string Alias(Guid workspace, params string[] parts)
    {
        using var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(bytes, Encoding.UTF8, true))
        {
            writer.Write("operational-repository-scope-v1");
            writer.Write(workspace.ToByteArray());
            foreach (var part in parts) writer.Write(part);
        }
        return Convert.ToHexString(SHA256.HashData(bytes.ToArray()));
    }
}
