using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Confluxor.Core.Observability;
using Confluxor.Core.Scheduling;

namespace Confluxor.Core.Workflows;

public sealed partial class EngineeringWorkflowService
{
    // A run may continue one that itself continued another. The bound only stops a damaged lineage from recursing.
    private const int MaximumContinuedRuns = 16;

    /// <summary>The last reviewed candidate of a rejected run, with the review whose findings are still open.</summary>
    private sealed record PredecessorCandidate(EngineeringBuildJob Candidate, string DiffDigest, string Review,
        ImmutableArray<UnappliedBuildEdit> Unapplied, BuildReviewHistory History);

    /// <summary>
    /// Rebuilds the last reviewed candidate of the rejected run that this one supersedes. Nothing is dispatched and no
    /// stage of that run is adopted: the candidate is only the text that this run's own author starts from. Every stored
    /// answer must match its accepted digest and exact receipt, and every round must reproduce the diff that its recorded
    /// review names, against this run's own source. Null when any of that fails or the last review did not ask for changes.
    /// </summary>
    private async Task<PredecessorCandidate?> ReadPredecessorCandidateAsync(EngineeringIntentExecution successor,
        GeneratedBuildPolicy policy, CancellationToken token, int depth = 0)
    {
        if (depth >= MaximumContinuedRuns || successor.Intent.Supersedes is not { } run ||
            storage is not IBuildStageOutputStore stages || storage is not IOperationalReviewStore observations ||
            await scheduler.ReadCheckpointAsync(run, 0, token) is not
                { Job: { State: ScheduledState.Rejected } parent, Current: { } checkpoint } || parent.Work.Id != run ||
            checkpoint.Inputs.EngineeringIntent is not { } binding ||
            binding.Intent is not { Imported: true, Mode: WorkflowMode.Build, Policy.BuildPolicy: { } sealedPolicy } intent ||
            intent.Run != run || intent.Workspace != successor.Intent.Workspace || intent.Task != successor.Intent.Task ||
            intent.Principal != successor.Intent.Principal || binding.Source.Repository != successor.Source.Repository ||
            binding.Source.SourcePolicy != successor.Source.SourcePolicy) return null;

        var recorded = (await observations.ReadReviewsAsync(intent.Workspace, [run], token))
            .ToDictionary(review => review.Dispatch);
        PredecessorCandidate? latest = null;
        if (sealedPolicy.ContinuePredecessor &&
            (latest = await ReadPredecessorCandidateAsync(binding, policy, token, depth + 1)) is null) return null;
        var sentBack = new HashSet<string>(StringComparer.Ordinal);
        if (latest is not null) sentBack.Add(latest.DiffDigest);

        var reviewed = false;
        for (var round = 0; round <= sealedPolicy.MaximumRevisionRounds; round++)
        {
            var (authorRole, reviewRole) = round == 0 ? ("author", "review")
                : (BuildStageRole.AuthorRevision(round), BuildStageRole.ReviewRevision(round));
            var author = await stages.ReadBuildStageOutputAsync(binding, round == 0 ? BuildStage.Author : BuildStage.AuthorRevision, round, token);
            var review = await stages.ReadBuildStageOutputAsync(binding, round == 0 ? BuildStage.Review : BuildStage.ReviewRevision, round, token);
            // The run may have ended at a later stage, whose answer was never reviewed.
            if (author is null || review is null) break;
            if (await ReadAnswerAsync(author, authorRole) is not { } answer ||
                await ReadAnswerAsync(review, reviewRole) is not { } decisionText) return null;

            RevisedBuildCandidate? revised;
            if (latest is null) revised = policy.Apply(answer) is { } first ? new(first, []) : null;
            else if (!checkpoint.Inputs.StatesResponseLimit(authorRole))
                revised = policy.Apply(answer) is { } complete ? new(complete, []) : null;
            else if (checkpoint.Inputs.CompactRevisions) revised = policy.ApplyCompactRevision(answer, latest.Candidate);
            else revised = policy.ApplyRevision(answer, latest.Candidate) is { } replaced ? new(replaced, []) : null;
            if (revised is null) return null;

            var (changed, diff) = EngineeringBuild.EncodeDiff(policy.Baseline.BaseFiles, revised.Candidate.CandidateFiles);
            var digest = Sha(diff.Span);
            if (!recorded.TryGetValue(review.Dispatch, out var observed) || observed.Run != run || observed.Task != intent.Task ||
                !string.Equals(observed.CandidateDigest, digest, StringComparison.OrdinalIgnoreCase)) return null;
            // An answer about an unchanged candidate that did not itself ask for changes keeps the earlier review open.
            var decision = SourceProposalReview.ParseWorkspace(decisionText, policy, digest, changed);
            var open = latest is not null && sentBack.Contains(digest) && decision?.Disposition != "revise"
                ? latest.Review : decisionText;
            latest = new(revised.Candidate, digest, open, revised.Unapplied,
                (latest?.History ?? BuildReviewHistory.Empty).Add(decision?.Findings));
            sentBack.Add(digest);
            reviewed = observed.Disposition == "revise";
        }
        return reviewed ? latest : null;

        async Task<string?> ReadAnswerAsync(BuildStageOutput output, string role)
        {
            var evidence = await scheduler.ReadEngineeringRunAsync(output.Job, token);
            if (evidence.Job is not { State: ScheduledState.Completed, TerminalConfirmed: true, Reason: SchedulingReason.None } job ||
                job.DispatchId != output.Dispatch || !evidence.HasExactReceipt || evidence.HasConflictingReceipt ||
                evidence.Current?.Inputs.BuildAttempt != output.Attempt ||
                !SchedulingTransaction.TryGeneratedStage(job.Work.WorkReference, out var stageRun, out _, out var stageRole) ||
                stageRun != run || stageRole != role ||
                await ReadPersistedOutputAsync(evidence, output.Dispatch, token) is not { } response ||
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(response))) != output.Digest) return null;
            return policy.RebindResponse(response, BuildStageRole.IsAuthor(role) ? binding.Source.Digest : null);
        }
    }
}
