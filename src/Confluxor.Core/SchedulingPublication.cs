using System.Collections.Immutable;
using Confluxor.Core.Workflows;

namespace Confluxor.Core.Scheduling;

public sealed partial class SchedulingTransaction
{
    private readonly ImmutableDictionary<Guid, string> currentRemoteDraftEvidence;
    private readonly Dictionary<string, DraftPublicationIntent> draftIntents;

    private readonly List<DraftPublicationEvent> draftEvents;
    private readonly List<DraftContinuationEvent> draftContinuations;

    internal (DraftPublicationIntent Intent, PublishedDraft? Receipt)? FindClaimForReconciliation(
        Guid workspace, Guid task, Guid reviewer, Guid run, string digest)
    {
        if (!draftIntents.TryGetValue(digest, out var intent) || intent.Manifest.Workspace != workspace ||
            intent.Manifest.Task != task || intent.Manifest.Run != run || intent.Manifest.Reviewer != reviewer ||
            !draftEvents.Any(e => e.Digest == digest && e.Receipt is null)) return null;
        var checkpoint = clarifications.LastOrDefault(item => item.JobId == run);
        if (checkpoint?.Kind != ClarificationEventKind.Dispatched || checkpoint.Inputs.Authority.Requester != reviewer ||
            !MembershipAllows(checkpoint.Inputs, admittedSource: checkpoint.Inputs.EngineeringIntent?.Intent.Policy.BuildPolicy is not null) ||
            (checkpoint.Inputs.EngineeringIntent is not null
                ? PublicationEvidence(workspace, task, reviewer, run, intent.Manifest.TaskRevision, intent.Manifest.PolicyDigest)
                    != intent.Manifest.AcceptedEvidence
                : ResolveBacklogAuthority(workspace, task, reviewer) is null)) return null;
        var observed = draftEvents.SingleOrDefault(e => e.Digest == digest && e.Receipt is not null);
        return (intent, observed?.Receipt);
    }

    internal bool ClaimDraftCreate(string digest, bool continuable)
    {
        if (!draftIntents.TryGetValue(digest, out var intent) || draftEvents.Any(e => e.Digest == digest)) return false;
        var m = intent.Manifest;
        if (PublicationEvidence(m.Workspace, m.Task, m.Reviewer, m.Run, m.TaskRevision, m.PolicyDigest) != m.AcceptedEvidence)
            return false;
        draftEvents.Add(new(digest, null));
        if (continuable) draftContinuations.Add(new(digest, DraftContinuationStage.BranchIntent));
        return true;
    }

    internal SchedulingStatus AdvanceDraft(Guid run, string digest, DraftContinuationStage stage)
    {
        if (!draftIntents.TryGetValue(digest, out var intent) || intent.Manifest.Run != run ||
            !draftEvents.Any(e => e.Digest == digest && e.Receipt is null) ||
            draftEvents.Any(e => e.Digest == digest && e.Receipt is not null))
            return SchedulingStatus.Conflict;
        var stages = draftContinuations.Where(e => e.Digest == digest).Select(e => e.Stage).ToHashSet();
        if (!stages.Contains(DraftContinuationStage.BranchIntent) || stages.Contains(DraftContinuationStage.DraftIntent))
            return SchedulingStatus.Conflict; // Legacy claims and uncertain draft attempts remain lookup-only.
        var manifest = intent.Manifest;
        if (stage == DraftContinuationStage.DraftIntent &&
            (PublicationEvidence(manifest.Workspace, manifest.Task, manifest.Reviewer, run,
                manifest.TaskRevision, manifest.PolicyDigest) != manifest.AcceptedEvidence ||
             !stages.Contains(DraftContinuationStage.BranchReconciled)))
            return SchedulingStatus.Conflict;
        if (stage is not (DraftContinuationStage.BranchAcknowledged or DraftContinuationStage.BranchReconciled or
            DraftContinuationStage.DraftIntent)) return SchedulingStatus.Conflict;
        if (stages.Contains(stage)) return SchedulingStatus.AlreadyApplied;
        draftContinuations.Add(new(digest, stage));
        return SchedulingStatus.Applied;
    }

    internal bool RecordDraftReceipt(Guid run, string digest, PublishedDraft receipt) =>
        draftIntents.TryGetValue(digest, out var intent) && intent.Manifest.Run == run && RecordDraftReceipt(digest, receipt);

    internal bool RecordDraftReceipt(string digest, PublishedDraft receipt)
    {
        if (receipt.Id <= 0 || receipt.Number <= 0 || receipt.Status is not ("draft" or "ready" or "closed") ||
            !Uri.TryCreate(receipt.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0 ||
            !draftEvents.Any(e => e.Digest == digest && e.Receipt is null)) return false;
        var prior = draftEvents.SingleOrDefault(e => e.Digest == digest && e.Receipt is not null)?.Receipt;
        if (prior is not null) return prior.Id == receipt.Id && prior.Number == receipt.Number && prior.Url == receipt.Url;
        draftEvents.Add(new(digest, receipt));
        return true;
    }

    internal string? PublicationEvidence(Guid workspace, Guid task, Guid principal, Guid run, string revision,
        string policyDigest)
    {
        var checkpoint = clarifications.LastOrDefault(item => item.JobId == run);
        if (!jobs.TryGetValue(run, out var job) || !job.Governed || job.State != ScheduledState.Completed ||
            job.Work.WorkVersion != revision || checkpoint?.Kind != ClarificationEventKind.Dispatched ||
            checkpoint.Inputs.Definition?.Mode != WorkflowMode.Build || checkpoint.Inputs.EngineeringPolicyDigest != policyDigest ||
            checkpoint.Inputs.Authority.Requester != principal ||
            !MembershipAllows(checkpoint.Inputs, admittedSource: checkpoint.Inputs.EngineeringIntent?.Intent.Policy.BuildPolicy is not null) ||
            !checkpoint.Inputs.Evaluate(WorkflowBoundary.PreparePublication, now).Covered) return null;
        if (checkpoint.Inputs.EngineeringIntent is { Intent: var intent })
            return intent is { Mode: WorkflowMode.Build, Policy.SourceKind: "remote-git" } &&
                intent.Workspace == workspace && intent.Task == task && intent.Principal == principal && intent.Run == run &&
                intent.TaskRevision == revision &&
                (intent.Imported
                    ? checkpoint.Inputs.StageGraph is not null &&
                      (intent.Policy.BuildPolicy is not null ? ResolveAdmittedBuildAuthority(intent) :
                          ResolveBacklogAuthority(workspace, task, principal, intent))?.Scope == checkpoint.Inputs.Authority.Scope
                    : checkpoint.Inputs.Authority.Scope == intent.DirectAuthority().Scope)
                ? currentRemoteDraftEvidence.GetValueOrDefault(run) : null;
        if (ResolveBacklogAuthority(workspace, task, principal)?.Scope != checkpoint.Inputs.Authority.Scope)
            return null;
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
