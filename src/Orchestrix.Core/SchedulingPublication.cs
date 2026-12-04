using Orchestrix.Core.Workflows;

namespace Orchestrix.Core.Scheduling;

public sealed partial class SchedulingTransaction
{
    private readonly Dictionary<string, DraftPublicationIntent> draftIntents;

    internal string? PublicationEvidence(Guid workspace, Guid task, Guid principal, Guid run, string revision,
        string policyDigest)
    {
        var checkpoint = clarifications.LastOrDefault(item => item.JobId == run);
        if (!jobs.TryGetValue(run, out var job) || !job.Governed || job.State != ScheduledState.Completed ||
            job.Work.WorkVersion != revision || checkpoint?.Kind != ClarificationEventKind.Dispatched ||
            checkpoint.Inputs.Definition?.Mode != WorkflowMode.Build || checkpoint.Inputs.EngineeringPolicyDigest != policyDigest ||
            checkpoint.Inputs.Authority.Requester != principal || !MembershipAllows(checkpoint.Inputs) ||
            ResolveBacklogAuthority(workspace, task, principal)?.Scope != checkpoint.Inputs.Authority.Scope ||
            !checkpoint.Inputs.Evaluate(WorkflowBoundary.PreparePublication, now).Covered) return null;
        return settlements.Values.SingleOrDefault(s => s.Evidence.JobId == run && s.Evidence.TerminalConfirmed &&
            s.Evidence.EvidenceReference.StartsWith("t04-candidate:", StringComparison.Ordinal))?.Evidence.EvidenceReference;
    }

    internal SchedulingResult RecordDraftIntent(DraftReviewManifest manifest, string digest)
    {
        if (manifest.Seal() != digest || PublicationEvidence(manifest.Workspace, manifest.Task, manifest.Reviewer,
                manifest.Run, manifest.TaskRevision, manifest.PolicyDigest) != manifest.AcceptedEvidence)
            return new(SchedulingStatus.Conflict);
        if (draftIntents.ContainsKey(digest)) return new(SchedulingStatus.AlreadyApplied);
        draftIntents.Add(digest, new(manifest, digest, now));
        return new(SchedulingStatus.Applied);
    }
}
