using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Core.Observability;

internal static class IntentBuildActivity
{
    internal static bool CompletedAuthor(ScheduledJob job, ExecutionRecord? execution) =>
        job.DispatchId is { } dispatch && execution is
            { State: PersistedExecutionState.Completed, Attempt: { } attempt,
                Completion: { Outcome: CoordinatedExecutionOutcome.Succeeded, Consumption.Attempts: 1 } } &&
        execution.ExecutionId == dispatch && attempt.ExecutionId == dispatch &&
        execution.TaskId == job.Work.TaskId && execution.ProjectId == job.Work.ProjectId &&
        execution.ProviderId == job.Work.ProviderId;

    internal static async Task<bool?> ReadVerificationAsync(ScheduledJob job, ScheduledStepInputs registered,
        ClarificationEvent? dispatched, IEnumerable<RecordedSettlement> settlements,
        Func<EngineeringIntentExecution, Guid, CancellationToken, Task<EngineeringCandidate?>>? readReview,
        CancellationToken token)
    {
        if (readReview is null || job is not { Governed: true, State: ScheduledState.Completed,
                Reason: SchedulingReason.None, TerminalConfirmed: true, DispatchId: { } dispatch, Work.Funding: ExecutionFunding.Local } ||
            registered is not { Definition.Mode: WorkflowMode.Build, StageGraph: null, EngineeringIntent: { } binding,
                MembershipRevision: > 0 } ||
            dispatched is not { Inputs.StageGraph: null } || dispatched.Inputs.EngineeringIntent != binding ||
            dispatched.JobId != job.Work.Id ||
            binding.Intent.Run != job.Work.Id || binding.Intent.Principal != registered.Authority.Requester ||
            binding.Intent.Mode != WorkflowMode.Build || binding.Intent.TaskRevision != job.Work.WorkVersion ||
            registered.Authority.Scope != binding.Intent.DirectAuthority().Scope ||
            !Guid.TryParse(job.Work.TaskId, out var task) || task != binding.Intent.Task ||
            !Guid.TryParse(job.Work.ProjectId, out var project) || project != binding.Intent.Project ||
            binding.Source is not { Valid: true } || binding.Source.Workspace != binding.Intent.Workspace ||
            binding.Source.Run != binding.Intent.Run || binding.Source.Repository != binding.Intent.Policy.Repository ||
            binding.Source.SourcePolicy != binding.Intent.Policy.SourcePolicy)
            return null;

        var reference = $"execution:{dispatch:N}";
        var terminal = settlements.Where(row => row.Evidence.JobId == job.Work.Id && row.Evidence.TerminalConfirmed &&
            row.RecordedAt >= job.EnqueuedAt).Select(row => row.Evidence.EvidenceReference).Distinct().ToArray();
        if (terminal.Length != 1 || terminal[0] != reference ||
            await readReview(binding, dispatch, token).ConfigureAwait(false) is not { } candidate ||
            candidate.Run != job.Work.Id || candidate.AuthorDispatch != dispatch ||
            candidate.TaskRevision != job.Work.WorkVersion || candidate.BaseRevisions.Count != 1 ||
            !candidate.BaseRevisions.TryGetValue(binding.Source.Repository.ToString("D"), out var revision) ||
            revision != binding.Source.Digest || candidate.Checks.IsDefaultOrEmpty ||
            candidate.Checks.Select(check => check.Name).Distinct(StringComparer.Ordinal).Count() != candidate.Checks.Length ||
            candidate.Checks.Any(check => check.Outcome == EngineeringCheckOutcome.Incomplete))
            return null;

        return candidate.Checks.All(check => check.Outcome == EngineeringCheckOutcome.Passed);
    }
}
