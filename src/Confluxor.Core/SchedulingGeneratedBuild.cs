using System.Collections.Immutable;
using Confluxor.Core.Workflows;

namespace Confluxor.Core.Scheduling;

public sealed partial class SchedulingTransaction
{
    private readonly ImmutableHashSet<Guid> acceptedBuildStageJobs;
    internal SchedulingResult ResumeEligibleGeneratedBuild(ScheduledJob expected)
    {
        if (!jobs.TryGetValue(expected.Work.Id, out var job) || expected.Version != job.Version ||
            job.State != ScheduledState.Deferred || job.Reason is not (SchedulingReason.CapacityExhausted or SchedulingReason.MissingCapacity) ||
            job.EligibleAt is null || job.EligibleAt > now || !job.Governed || !MembershipAllows(job) ||
            clarifications.LastOrDefault(e => e.JobId == job.Work.Id)?.Inputs.Definition?.Mode != WorkflowMode.Build)
            return new(SchedulingStatus.Deferred, SchedulingReason.NotEligible);
        if (job.Reason == SchedulingReason.MissingCapacity && MissingPeriod(ApplicableAccounts(job, RegisteredInputs(job))))
            return new(SchedulingStatus.Deferred, SchedulingReason.MissingCapacity);
        // No hold or dispatch exists in this state. Re-enter the normal admission checks and reserve afresh.
        return Save(job with { State = ScheduledState.Queued, Version = job.Version + 1 }, SchedulingStatus.Applied);
    }

    internal SchedulingResult RejectGeneratedBuild(ScheduledJob expected, bool admittedSource = false)
    {
        if (!jobs.TryGetValue(expected.Work.Id, out var job) || job.Version != expected.Version ||
            job.State != ScheduledState.Queued || !job.Governed || !MembershipAllows(job, admittedSource))
            return new(SchedulingStatus.Conflict, SchedulingReason.StaleLease);
        return Save(job with { State = ScheduledState.Rejected, EligibleAt = null, Reason = SchedulingReason.WorkUnavailable,
            Version = job.Version + 1 }, SchedulingStatus.Applied);
    }

    internal SchedulingResult RejectInvalidBuildOutput(SchedulingMutation.RejectBuildOutput rejection)
    {
        var denied = new SchedulingResult(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        if (rejection.Binding.Intent.Policy.BuildPolicy is null ||
            rejection.Reason is not (BuildReasonCode.ArtifactIntegrityError or BuildReasonCode.ReviewRejected) ||
            clarifications.LastOrDefault(entry => entry.JobId == rejection.Job.Work.Id) is not { } parent ||
            parent.Id != rejection.Checkpoint || parent.Inputs.EngineeringIntent != rejection.Binding ||
            !jobs.TryGetValue(rejection.StageJob, out var child) ||
            !TryGeneratedStage(child.Work.WorkReference, out _, out _, out var role) ||
            clarifications.LastOrDefault(entry => entry.JobId == rejection.StageJob) is not
                { Inputs.BuildAttempt: { } attempt } current || attempt.Stage != rejection.Stage)
            return denied;
        var evidence = EngineeringRunEvidence.FromRecords(child, current,
            settlements.Values.Where(row => row.Evidence.JobId == rejection.StageJob));
        return evidence.HasExactReceipt && evidence.ConfirmsGeneratedStage(rejection.Job, parent, role, rejection.StageDispatch)
            ? RejectGeneratedBuild(rejection.Job, admittedSource: true) with { BuildReason = rejection.Reason } : denied;
    }

    internal SchedulingResult CompleteGeneratedVerification(ScheduledJob expected, Guid checkpointId, string artifact,
        Guid author, Guid reviewer, bool passed, bool revised = false, Guid? coauthor = null,
        EngineeringIntentExecution? intent = null, int revisionRound = 0, BuildVerificationFailure? revisionRequest = null)
    {
        const string prefix = "t04-candidate:";
        if (!MayRunBuildChecks(expected) || !artifact.StartsWith(prefix, StringComparison.Ordinal) ||
            artifact.Length != prefix.Length + 64 || !artifact[prefix.Length..].All(char.IsAsciiHexDigit))
            return new(SchedulingStatus.Denied, SchedulingReason.StaleLease);
        if (revisionRound != 0 && (!revised || revisionRound is < 2 or > BuildStageRole.MaximumRevisionRounds))
            return new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable);
        var round = Math.Max(1, revisionRound);
        var authorRole = revised ? BuildStageRole.AuthorRevision(round) : "author";
        var reviewRole = revised ? BuildStageRole.ReviewRevision(round) : "review";
        var checkpoint = clarifications.LastOrDefault(c => c.JobId == expected.Work.Id);
        if (checkpoint?.Id != checkpointId || checkpoint.Inputs.EngineeringIntent != intent ||
            intent is not null && checkpoint.Inputs.StageGraph is null || author == reviewer ||
            (checkpoint.Inputs.StageGraph?.ParallelAuthors == true) != coauthor.HasValue ||
            (coauthor is { } second && (second == author || second == reviewer ||
                !GeneratedStageSettled(expected, checkpoint, "coauthor", second))) ||
            (revised && !GeneratedStagePrerequisitesSettled(expected, checkpoint, reviewRole)) ||
            !GeneratedStageSettled(expected, checkpoint, authorRole, author) ||
            !GeneratedStageSettled(expected, checkpoint, reviewRole, reviewer))
            return new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable);
        if (revisionRequest is not null) return ReturnForRevision();
        if (passed) return AcceptBuildCandidate(expected, artifact, verifiedStages: true);
        var failed = AcceptBuildCandidate(expected, "v02-verification-failed:" + artifact[prefix.Length..], verifiedStages: true);
        if (failed is not { Status: SchedulingStatus.Applied, Job: { State: ScheduledState.Completed } job }) return failed;
        // Completed is the existing ledger state for terminal confirmed zero-use local
        // checks. Keep its failure reason and immutable failed artifact in the same commit.
        return Save(job with { Reason = SchedulingReason.WorkUnavailable, Version = job.Version + 1 }, SchedulingStatus.Denied);

        // The candidate failed its checks with a sealed round left. No candidate or terminal evidence is recorded; the
        // local slot is released and the run queues for its next author revision.
        SchedulingResult ReturnForRevision()
        {
            if (passed || !revisionRequest.Valid || revisionRequest.Ordinal != (revised ? round : 0) ||
                revisionRequest.AuthorDispatch != author || revisionRequest.ReviewDispatch != reviewer || coauthor.HasValue ||
                intent?.Intent.Policy.BuildPolicy is not { } policy || revisionRequest.Ordinal >= policy.MaximumRevisionRounds ||
                !jobs.TryGetValue(expected.Work.Id, out var current) || current.State != ScheduledState.Leased ||
                current.Claims >= current.Work.MaximumClaims)
                return new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable);
            ReleaseBeforeDispatch(current);
            return Save(current with { State = ScheduledState.Queued, EligibleAt = now, Lease = null, LeaseExpiresAt = null,
                Reason = SchedulingReason.None, Version = current.Version + 1 }, SchedulingStatus.Applied);
        }
    }

    public IReadOnlyDictionary<Guid, PendingMeteredComputation>? VerifiedHeldComputations { private get; init; }

    private bool GeneratedStageSettled(ScheduledJob parent, ClarificationEvent checkpoint, string role, Guid? dispatch = null)
    {
        // A renewal-carried author settled under its original checkpoint and is never registered again.
        if (role == "author" && checkpoint.Inputs.CarriedBuildAuthor is { } carried)
            return CarriedAuthorSettled(parent, checkpoint, carried, dispatch);
        // A renewal-carried review or author revision likewise settled under its original checkpoint.
        if (checkpoint.Inputs.CarriedStage(role) is { } carriedStage)
            return CarriedStageSettled(parent, checkpoint, carriedStage, dispatch);
        if (role == "author" && adoptedBuildAuthors.TryGetValue(parent.Work.Id, out var adoption) &&
            adoption.SuccessorRun == parent.Work.Id && adoption.SourceDigest == checkpoint.Inputs.EngineeringIntent?.Source.Digest &&
            checkpoint.Inputs.EngineeringIntent?.Intent.Supersedes == adoption.PredecessorRun &&
            (dispatch is null || dispatch == adoption.AuthorDispatch)) return true;
        var prefix = $"v02-stage:{parent.Work.Id:N}:{checkpoint.Id:N}:{role}:";
        var matches = jobs.Values.Where(j => j.Work.WorkReference.StartsWith(prefix, StringComparison.Ordinal) &&
            (checkpoint.Inputs.EngineeringIntent?.Intent.Policy.BuildPolicy is null || acceptedBuildStageJobs.Contains(j.Work.Id)))
            .Take(2).ToArray();
        if (matches is not [var stage]) return false;
        var current = clarifications.LastOrDefault(c => c.JobId == stage.Work.Id);
        var evidence = EngineeringRunEvidence.FromRecords(stage, current, settlements.Values.Where(s => s.Evidence.JobId == stage.Work.Id));
        return (evidence with { HeldComputation = VerifiedHeldComputations?.GetValueOrDefault(stage.Work.Id) })
            .ConfirmsGeneratedStage(parent, checkpoint, role, dispatch);
    }

    private bool CarriedAuthorSettled(ScheduledJob parent, ClarificationEvent checkpoint, BuildAuthorCarryover carried,
        Guid? dispatch)
    {
        if (!carried.Valid || dispatch is { } expected && expected != carried.Dispatch ||
            checkpoint.Inputs.EngineeringIntent?.Source.Digest != carried.SourceDigest ||
            clarifications.FirstOrDefault(c => c.JobId == parent.Work.Id && c.Id == carried.Checkpoint) is not { } original ||
            !CarriedAuthorCheckpointMatches(checkpoint, original) ||
            !jobs.TryGetValue(carried.Job, out var stage) || stage.DispatchId != carried.Dispatch ||
            !acceptedBuildStageJobs.Contains(carried.Job))
            return false;
        var current = clarifications.LastOrDefault(c => c.JobId == stage.Work.Id);
        var evidence = EngineeringRunEvidence.FromRecords(stage, current, settlements.Values.Where(s => s.Evidence.JobId == stage.Work.Id));
        return evidence.HasExactReceipt && evidence.ConfirmsGeneratedStage(parent, original, "author", carried.Dispatch);
    }

    private bool CarriedStageSettled(ScheduledJob parent, ClarificationEvent checkpoint, BuildStageCarryover carried,
        Guid? dispatch)
    {
        if (!carried.Valid || dispatch is { } expected && expected != carried.Dispatch ||
            clarifications.FirstOrDefault(c => c.JobId == parent.Work.Id && c.Id == carried.Checkpoint) is not { } original ||
            !CarriedStageCheckpointMatches(checkpoint, original, carried.Role) ||
            !jobs.TryGetValue(carried.Job, out var stage) || stage.DispatchId != carried.Dispatch ||
            !acceptedBuildStageJobs.Contains(carried.Job))
            return false;
        var current = clarifications.LastOrDefault(c => c.JobId == stage.Work.Id);
        var evidence = EngineeringRunEvidence.FromRecords(stage, current, settlements.Values.Where(s => s.Evidence.JobId == stage.Work.Id));
        return evidence.HasExactReceipt && evidence.ConfirmsGeneratedStage(parent, original, carried.Role, carried.Dispatch);
    }

    /// <summary>
    /// A renewed checkpoint may carry a review or author revision accepted under an earlier checkpoint of the run. As for
    /// the carried author, both keep the intent, source, grant identity, grants and authority. The earlier checkpoint may
    /// itself be a renewal: then it carried only stages that precede <paramref name="role"/>, which the renewed checkpoint
    /// still carries unchanged.
    /// </summary>
    public static bool CarriedStageCheckpointMatches(ClarificationEvent renewed, ClarificationEvent original, string role) =>
        original.JobId == renewed.JobId && original.Id != renewed.Id && original.Version < renewed.Version &&
        original.Kind != ClarificationEventKind.Dispatched &&
        renewed.Inputs.EngineeringIntent is { } binding && original.Inputs.EngineeringIntent is { } admitted &&
        admitted.Intent == binding.Intent && admitted.Source == binding.Source && admitted.GrantRevision == binding.GrantRevision &&
        renewed.Inputs.StageGraph is { } graph && original.Inputs.StageGraph is { } originalGraph &&
        originalGraph.QualifiedIntentGrant == graph.QualifiedIntentGrant && originalGraph.ParallelAuthors == graph.ParallelAuthors &&
        originalGraph.Grants.SequenceEqual(graph.Grants) &&
        original.Inputs.Authority.Scope == renewed.Inputs.Authority.Scope &&
        original.Inputs.Authority.Requester == renewed.Inputs.Authority.Requester &&
        (original.Inputs.CarriedBuildAuthor is null || original.Inputs.CarriedBuildAuthor == renewed.Inputs.CarriedBuildAuthor) &&
        (original.Inputs.CarriedBuildReview is null || original.Inputs.CarriedBuildReview == renewed.Inputs.CarriedBuildReview) &&
        BuildStageRole.TryParse(role, out _, out var round) &&
        EngineeringStageGraph.Roles(false, BuildStageRole.MaximumRevisionRounds).SkipWhile(later => later != role)
            .All(later => original.Inputs.CarriedStage(later) is null) &&
        EngineeringStageGraph.Roles(false, round).TakeWhile(earlier => earlier != role)
            .All(earlier => original.Inputs.CarriedStage(earlier) is not { } carried || carried == renewed.Inputs.CarriedStage(earlier));

    /// <summary>The renewed checkpoint keeps the original intent, source, grant identity, grants and authority.</summary>
    public static bool CarriedAuthorCheckpointMatches(ClarificationEvent renewed, ClarificationEvent original) =>
        original.JobId == renewed.JobId && original.Id != renewed.Id && original.Version < renewed.Version &&
        original.Kind != ClarificationEventKind.Dispatched &&
        renewed.Inputs.EngineeringIntent is { } binding && original.Inputs.EngineeringIntent is { } admitted &&
        admitted.Intent == binding.Intent && admitted.Source == binding.Source && admitted.GrantRevision == binding.GrantRevision &&
        renewed.Inputs.StageGraph is { } graph && original.Inputs.StageGraph is { } originalGraph &&
        originalGraph.QualifiedIntentGrant == graph.QualifiedIntentGrant && originalGraph.ParallelAuthors == graph.ParallelAuthors &&
        originalGraph.Grants.SequenceEqual(graph.Grants) &&
        original.Inputs.Authority.Scope == renewed.Inputs.Authority.Scope &&
        original.Inputs.Authority.Requester == renewed.Inputs.Authority.Requester &&
        original.Inputs.CarriedBuildAuthor is null;

    private bool GeneratedStagePrerequisitesSettled(ScheduledJob parent, ClarificationEvent checkpoint, string role) =>
        EngineeringStageGraph.RequiredSettlements(role, checkpoint.Inputs.StageGraph?.ParallelAuthors == true)
            .All(previous => GeneratedStageSettled(parent, checkpoint, previous));

    private bool GeneratedStagePrerequisitesSettled(string reference)
    {
        if (!reference.StartsWith("v02-stage:", StringComparison.Ordinal)) return true;
        return TryGeneratedStage(reference, out var parent, out var checkpoint, out var role) &&
            jobs.TryGetValue(parent, out var job) &&
            clarifications.LastOrDefault(c => c.JobId == parent) is { } bound && bound.Id == checkpoint &&
            GeneratedStagePrerequisitesSettled(job, bound, role);
    }

    internal EngineeringIntentExecution? GeneratedStageIntent(string reference) =>
        TryGeneratedStage(reference, out var parent, out var checkpoint, out _) &&
        clarifications.LastOrDefault(c => c.JobId == parent) is { } bound && bound.Id == checkpoint
            ? bound.Inputs.EngineeringIntent : null;

    // The output-limited attempt that the run's current checkpoint records as retired for this stage round.
    internal RetiredBuildStage? RetiredStage(string reference) =>
        TryGeneratedStage(reference, out var parent, out var checkpoint, out var role) &&
        clarifications.LastOrDefault(c => c.JobId == parent) is { } bound && bound.Id == checkpoint
            ? bound.Inputs.RetiredStage(role) : null;

    public static bool TryGeneratedStage(string reference, out Guid parent, out Guid checkpoint, out string role)
    {
        parent = checkpoint = default;
        role = "";
        if (!reference.StartsWith("v02-stage:", StringComparison.Ordinal)) return false;
        var parts = reference.Split(':');
        if (parts.Length != 5 || !Guid.TryParseExact(parts[1], "N", out parent) ||
            !Guid.TryParseExact(parts[2], "N", out checkpoint) ||
            parts[3] != "coauthor" && !BuildStageRole.TryParse(parts[3], out _, out _) ||
            parts[4].Length != 64 || !parts[4].All(char.IsAsciiHexDigit)) return false;
        role = parts[3];
        return true;
    }

    internal SchedulingResult? CheckGeneratedStageAdmission(ScheduledWork work, ScheduledStepInputs inputs)
    {
        if (!work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal)) return null;
        if (!TryGeneratedStage(work.WorkReference, out var parentId, out var checkpointId, out var role) || work.Id == parentId ||
            !jobs.TryGetValue(parentId, out var parent) || parent.State != ScheduledState.Queued ||
            !parent.Governed || parent.Work.TaskId != work.TaskId || parent.Work.WorkVersion != work.WorkVersion ||
            parent.Work.Funding != ExecutionFunding.Local || work.Funding == ExecutionFunding.Unknown ||
            parent.Work.ProjectId != work.ProjectId ||
            clarifications.LastOrDefault(c => c.JobId == parentId) is not { } bound || bound.Id != checkpointId ||
            bound.Inputs.Definition?.Mode != WorkflowMode.Build || bound.Inputs.EngineeringPolicyDigest is null ||
            bound.Inputs.Authority.Scope != inputs.Authority.Scope || bound.Inputs.Authority.Requester != inputs.Authority.Requester ||
            BuildStageRole.TryParse(role, out _, out var round) &&
                round > Math.Max(1, bound.Inputs.EngineeringIntent?.Intent.Policy.BuildPolicy?.MaximumRevisionRounds ?? 1) ||
            inputs.Definition?.Step != role || inputs.Definition.Mode != WorkflowMode.Analyze ||
            !MembershipAllows(bound.Inputs) || !bound.Inputs.Evaluate(WorkflowBoundary.Dispatch, now).Covered)
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);

        if (!StageAuthorized(parent, bound.Inputs, role, work, inputs, now))
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);

        if (!GeneratedStagePrerequisitesSettled(parent, bound, role))
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);

        // Even after an uncertain external effect or a changed question, no second
        // dispatch identity may replace the same stage. Resolve a conflicting history explicitly.
        var parentPrefix = $"v02-stage:{parentId:N}:";
        var roleJobs = jobs.Values.Where(j => j.Work.WorkReference.StartsWith(parentPrefix, StringComparison.Ordinal) &&
            j.Work.WorkReference.Split(':') is [_, _, _, var earlierRole, _] && earlierRole == role).ToArray();
        if (inputs.BuildAttempt is { Recovery: { } recovery } attempt)
        {
            var predecessor = roleJobs.FirstOrDefault(job => job.Work.Id == recovery.PredecessorJob);
            var previous = predecessor is null ? null : RegisteredInputs(predecessor)?.BuildAttempt;
            var fenced = recovery.UncertainPredecessor && predecessor is not null &&
                RecoverableStageReference(predecessor, work.WorkReference, recovery);
            if (bound.Inputs.EngineeringIntent?.Intent.Policy.BuildPolicy is not { } policy ||
                !Guid.TryParseExact(bound.Inputs.Authority.Scope.Workspace, "D", out var workspace) ||
                !IsWorkspaceAdministrator(workspace, recovery.Operator) || predecessor is null || previous is null ||
                !RecoverableStageReference(predecessor, work.WorkReference, recovery) || previous.StepKey != attempt.StepKey ||
                !recovery.Matches(predecessor, work.Id, previous.Number, policy.Stage(attempt.Stage).MaximumAttempts, now,
                    SenderConfirmedNotSent(predecessor), UnsentStepAttempts(roleJobs, attempt.StepKey, work.Id), fenced) ||
                roleJobs.Where(job => job.Work.Id != work.Id).Any(job =>
                    RegisteredInputs(job)?.BuildAttempt is not { } registered || registered.StepKey != attempt.StepKey ||
                    registered.Number >= attempt.Number || job.State != ScheduledState.ReconciliationRequired &&
                    !SenderConfirmedNotSent(job) && !RenewalFenced(job) && !OutputLimitRetired(job)))
                return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
            return null;
        }
        if (inputs.BuildAttempt is { Retired: { } retired } replacement)
        {
            // Only the one attempt that follows the retired one; a registered successor is replayed, never joined.
            if (roleJobs.FirstOrDefault(job => job.Work.Id != work.Id &&
                    RegisteredInputs(job)?.BuildAttempt?.Number >= replacement.Number) is { } successor)
                return new(SchedulingStatus.Conflict, SchedulingReason.Replay, successor);
            if (bound.Inputs.RetiredStage(role) != retired || replacement.Number != retired.Attempt + 1 ||
                roleJobs.FirstOrDefault(job => job.Work.Id == retired.Job) is not { } limited || !OutputLimitRetired(limited) ||
                roleJobs.Where(job => job.Work.Id != work.Id).Any(job =>
                    RegisteredInputs(job)?.BuildAttempt is not { } registered || registered.StepKey != replacement.StepKey ||
                    !SenderConfirmedNotSent(job) && !RenewalFenced(job) && !OutputLimitRetired(job)))
                return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
            return null;
        }
        var old = roleJobs.FirstOrDefault(j => j.Work.Id != work.Id) ?? roleJobs.FirstOrDefault();
        if (old is null || old.Work.Id == work.Id) return null;
        if (role == "author" && bound.Inputs.EngineeringIntent is { AuthorRecovery: { } priorRecovery } binding &&
            old.Work.Id == priorRecovery.Job &&
            UnresolvedAuthorLease(parent, priorRecovery, binding) is not null &&
            old.Work.WorkReference.Split(':')[^1] == work.WorkReference.Split(':')[^1] &&
            jobs.Values.All(stage => stage.Work.Id == priorRecovery.Job ||
                !stage.Work.WorkReference.StartsWith($"v02-stage:{parentId:N}:{checkpointId:N}:author:", StringComparison.Ordinal) ||
                stage.Work.Id == work.Id))
            return null;
        return new(SchedulingStatus.Conflict, SchedulingReason.Replay, old);
    }

    private bool GeneratedParentAllows(ScheduledJob child)
    {
        if (RegisteredInputs(child)?.BuildAttempt?.Recovery is not null && !BuildRecoveryCurrent(child)) return false;
        if (RegisteredInputs(child)?.BuildAttempt?.Retired is { } retired && (RetiredStage(child.Work.WorkReference) != retired ||
                !jobs.TryGetValue(retired.Job, out var limited) || !OutputLimitRetired(limited))) return false;
        if (TryGeneratedStage(child.Work.WorkReference, out var parentId, out _, out _) &&
            clarifications.LastOrDefault(e => e.JobId == parentId)?.Inputs.EngineeringIntent is
                { AuthorRecovery: { } recovery } binding &&
            (!jobs.TryGetValue(parentId, out var parent) || UnresolvedAuthorLease(parent, recovery, binding) is null))
            return false;
        return GeneratedParentAllows(child, id => jobs.GetValueOrDefault(id),
            id => clarifications.LastOrDefault(e => e.JobId == id), MembershipAllows, now);
    }

    private bool BuildRecoveryCurrent(ScheduledJob child)
    {
        if (RegisteredInputs(child)?.BuildAttempt is not { Recovery: { } recovery } attempt ||
            !jobs.TryGetValue(recovery.PredecessorJob, out var predecessor) ||
            RegisteredInputs(predecessor)?.BuildAttempt is not { } previous || previous.StepKey != attempt.StepKey ||
            GeneratedStageIntent(child.Work.WorkReference)?.Intent is not { Policy.BuildPolicy: { } policy } intent ||
            !TryGeneratedStage(child.Work.WorkReference, out var parentId, out _, out var role))
            return false;
        // The successor of a sent, unresolved predecessor stays current only under the renewal that fenced it. A late
        // outcome of the fenced predecessor settles its own accounting and does not withdraw the registered successor.
        var fenced = recovery.UncertainPredecessor && RecoverableStageReference(predecessor, child.Work.WorkReference, recovery);
        if (recovery.UncertainPredecessor && !fenced) return false;
        var parentPrefix = $"v02-stage:{parentId:N}:";
        var roleJobs = jobs.Values.Where(job => job.Work.WorkReference.StartsWith(parentPrefix, StringComparison.Ordinal) &&
            TryGeneratedStage(job.Work.WorkReference, out _, out _, out var earlierRole) && earlierRole == role);
        return IsWorkspaceAdministrator(intent.Workspace, recovery.Operator) &&
            recovery.Matches(predecessor, child.Work.Id, previous.Number, policy.Stage(attempt.Stage).MaximumAttempts, now,
                SenderConfirmedNotSent(predecessor), UnsentStepAttempts(roleJobs, attempt.StepKey, child.Work.Id), fenced,
                registered: true);
    }

    // Earlier attempts of one step that the sender attested as never sent made no provider effect. The one attempt that
    // an admitted renewal retired after a confirmed output limit was replaced under that renewal's own authority.
    private int UnsentStepAttempts(IEnumerable<ScheduledJob> roleJobs, string stepKey, Guid excluding) =>
        roleJobs.Count(job => job.Work.Id != excluding && RegisteredInputs(job)?.BuildAttempt?.StepKey == stepKey &&
            (SenderConfirmedNotSent(job) || OutputLimitRetired(job)));

    // A recovery replaces exactly its predecessor stage. An admitted renewal gives the run a new checkpoint, so a
    // predecessor the sender attested as never sent, or a sent and unresolved one whose retry the operator explicitly
    // authorized, may be retried under the current checkpoint for the same run, role and inputs. Its own checkpoint
    // must be an earlier one of this run.
    // A sent and unresolved predecessor is retried only across that renewal, never within its own checkpoint: the
    // renewed checkpoint names its dispatch (the store admits that renewal only while the predecessor is unresolved),
    // and no output of an earlier checkpoint can become the stage's output, so a late outcome of the predecessor can
    // only settle its own accounting.
    private bool RecoverableStageReference(ScheduledJob predecessor, string reference, BuildStageRecovery recovery) =>
        !recovery.UncertainPredecessor && predecessor.Work.WorkReference == reference ||
        (!recovery.UncertainPredecessor && SenderConfirmedNotSent(predecessor) ||
            recovery.UncertainPredecessor && !SenderConfirmedNotSent(predecessor) && predecessor.DispatchId is not null &&
            clarifications.LastOrDefault(item => item.JobId == recovery.SuccessorParent(reference)) is
                { Kind: ClarificationEventKind.AuthorityRenewed } renewal &&
            renewal.Inputs.RenewedUncertainDispatch == predecessor.DispatchId) &&
        TryGeneratedStage(predecessor.Work.WorkReference, out var earlierParent, out var earlierCheckpoint, out var earlierRole) &&
        TryGeneratedStage(reference, out var parent, out var checkpoint, out var role) &&
        earlierParent == parent && earlierRole == role && earlierCheckpoint != checkpoint &&
        predecessor.Work.WorkReference[^64..] == reference[^64..] &&
        clarifications.Any(item => item.JobId == parent && item.Id == earlierCheckpoint) &&
        clarifications.LastOrDefault(item => item.JobId == parent)?.Id == checkpoint;

    // A sent attempt that an admitted stage renewal of its run named: no outcome of it can become the stage's output.
    private bool RenewalFenced(ScheduledJob job) =>
        job.DispatchId is { } dispatch && TryGeneratedStage(job.Work.WorkReference, out var parent, out var checkpoint, out _) &&
        clarifications.Any(item => item.JobId == parent && item.Id != checkpoint &&
            item.Kind == ClarificationEventKind.AuthorityRenewed && item.Inputs.RenewedUncertainDispatch == dispatch);

    // A confirmed output-limited attempt that the run's current checkpoint records as retired.
    private bool OutputLimitRetired(ScheduledJob job) =>
        job.DispatchId is { } dispatch && TryGeneratedStage(job.Work.WorkReference, out var parent, out var checkpoint, out var role) &&
        clarifications.LastOrDefault(item => item.JobId == parent)?.Inputs.RetiredStage(role) is { Valid: true } retired &&
        retired.Job == job.Work.Id && retired.Dispatch == dispatch && retired.Checkpoint == checkpoint &&
        retired.Attempt == RegisteredInputs(job)?.BuildAttempt?.Number && !acceptedBuildStageJobs.Contains(job.Work.Id) &&
        EngineeringRunEvidence.FromRecords(job, clarifications.LastOrDefault(item => item.JobId == job.Work.Id),
            settlements.Values.Where(item => item.Evidence.JobId == job.Work.Id)).ConfirmedOutputLimited(dispatch);

    private bool SentOutcomeUnresolved(ScheduledJob job) => job is
        { State: ScheduledState.ReconciliationRequired, TerminalConfirmed: false, DispatchId: { } dispatch } &&
        EngineeringRunEvidence.FromRecords(job, clarifications.LastOrDefault(item => item.JobId == job.Work.Id),
            settlements.Values.Where(item => item.Evidence.JobId == job.Work.Id)).SentOutcomeUnresolved(dispatch);

    private bool SenderConfirmedNotSent(ScheduledJob job) => job is
        { State: ScheduledState.Completed, TerminalConfirmed: true, DispatchId: { } dispatch } &&
        EngineeringRunEvidence.FromRecords(job, clarifications.LastOrDefault(item => item.JobId == job.Work.Id),
            settlements.Values.Where(item => item.Evidence.JobId == job.Work.Id)).SenderConfirmedNotSent(dispatch);

    public void FenceRevokedBuildRun(Guid run)
    {
        foreach (var job in jobs.Values.Where(job => job.State is ScheduledState.Leased or ScheduledState.Dispatching &&
            (job.Work.Id == run || TryGeneratedStage(job.Work.WorkReference, out var parent, out _, out _) && parent == run)).ToArray())
            Cancel(job.Work.Id, recordClarification: false);
    }

    private static bool GeneratedParentAllows(ScheduledJob child, Func<Guid, ScheduledJob?> findJob,
        Func<Guid, ClarificationEvent?> checkpoint, Func<ScheduledStepInputs, bool> membershipAllows, DateTimeOffset now)
    {
        if (!child.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal)) return true;
        if (!TryGeneratedStage(child.Work.WorkReference, out var id, out var checkpointId, out var role) || child.Work.Id == id ||
            !child.Governed ||
            findJob(id) is not { } parent || parent.State != ScheduledState.Queued || !parent.Governed ||
            parent.Work.TaskId != child.Work.TaskId || parent.Work.WorkVersion != child.Work.WorkVersion ||
            parent.Work.ProjectId != child.Work.ProjectId ||
            parent.Work.Funding != ExecutionFunding.Local || child.Work.Funding == ExecutionFunding.Unknown) return false;
        var bound = checkpoint(id);
        var childBound = checkpoint(child.Work.Id);
        return bound?.Id == checkpointId && bound.Inputs.Definition?.Mode == WorkflowMode.Build &&
            childBound?.Inputs.Authority.Scope == bound.Inputs.Authority.Scope &&
            childBound.Inputs.Authority.Requester == bound.Inputs.Authority.Requester &&
            childBound.Inputs.Definition is { Mode: WorkflowMode.Analyze } definition && definition.Step == role &&
            StageAuthorized(parent, bound.Inputs, role, child.Work, childBound.Inputs, now) &&
            bound.Inputs.EngineeringPolicyDigest is not null && childBound.Inputs.EngineeringPolicyDigest is not null &&
            membershipAllows(bound.Inputs) && bound.Inputs.Evaluate(WorkflowBoundary.Dispatch, now).Covered;
    }

    private static bool StageAuthorized(ScheduledJob parent, ScheduledStepInputs bound, string role, ScheduledWork work,
        ScheduledStepInputs inputs, DateTimeOffset now)
    {
        if (bound.StageGraph is not { } graph) return role != "coauthor" && parent.Work.ProviderId == work.ProviderId;
        return graph.Find(role) is { } grant && grant.Provider == work.ProviderId && grant.Funding == work.Funding &&
            work.Resources.Any(r => r.Resource.Kind == ResourceKind.OutputTokens && r.Amount > 0 && r.Amount <= grant.MaximumOutputTokens) &&
            inputs.UsageQuote is { Enforceable: true } quote && quote.MaximumUsd <= grant.MaximumUsd &&
            (graph.QualifiedIntentGrant is not { } revision ||
                graph.QualifiedGrantExpiresAt is { } expiry && expiry > now && bound.EngineeringIntent?.GrantRevision == revision &&
                quote.MaximumUsd == grant.MaximumUsd &&
                work.Resources.Any(r => r.Resource == new ResourceKey(ResourceKind.OutputTokens) && r.Amount == grant.MaximumOutputTokens) &&
                inputs.Definition?.DefinitionRevision == EngineeringStageGraph.QualifiedStageRevision(revision, work.Id, role));
    }

    internal static bool GeneratedStageReceiptMatches(ScheduledWork work, ScheduledStepInputs parent, ScheduledStepInputs child)
    {
        if (parent.EngineeringIntent is not { } binding) return true;
        var receipt = child.ContextReceipt;
        if (parent.StageGraph?.QualifiedIntentGrant is null) return binding.MatchesReceipt(receipt);
        return TryGeneratedStage(work.WorkReference, out _, out _, out var role) &&
            parent.StageGraph.Find(role) is { } grant && receipt is not null &&
            binding.MatchesStageReceipt(receipt, grant) &&
            receipt.Stage == role &&
            receipt.Version == 1 && receipt.PromptSha256 is { Length: 64 } prompt && prompt.All(char.IsAsciiHexDigit) &&
            receipt.PolicyDigest == child.EngineeringPolicyDigest &&
            receipt.Budget.ReservedOutputTokens == grant.MaximumOutputTokens &&
            work.WorkReference.EndsWith(":" + prompt, StringComparison.Ordinal);
    }

    internal static bool QualifiedStageDispatchMatches(ScheduledJob stage, Guid dispatch,
        EngineeringIntentExecution parent, EngineeringStageGraph graph, ProviderDispatchBinding? binding) =>
        TryGeneratedStage(stage.Work.WorkReference, out _, out _, out var role) &&
        graph.Find(role) is { } grant && binding is not null && stage.Lease is { } lease && binding.Job == stage.Work.Id && binding.Dispatch == dispatch &&
        binding.LeaseEpoch == lease.Epoch && binding.Principal == parent.Intent.Principal &&
        binding.Workspace == parent.Intent.Workspace && binding.Provider == grant.Provider &&
        binding.Model == grant.Model &&
        (grant.Qualification is not null || binding.Provider == parent.Route.ProviderId && binding.Model == parent.Route.Model) &&
        (parent.StableRouteVersion is { } stable
            ? parent.Intent.Policy.BuildPolicy is not null && grant.Qualification is null &&
                binding.PersonalProviderManagedSubscription && binding.StableBuildRoute == stable &&
                binding.Qualification is { Length: 64 } && binding.Qualification.All(char.IsAsciiHexDigit)
            : binding.Qualification == (grant.Qualification ?? parent.RouteVersion)) &&
        binding.WorkRevision == parent.Intent.TaskRevision && binding.Funding == stage.Work.Funding &&
        (binding.Funding switch
        {
            ExecutionFunding.Local or ExecutionFunding.Subscription => binding.FundingAuthority is null,
            ExecutionFunding.MeteredMonetary => binding.FundingAuthority == (grant.Qualification ?? parent.RouteVersion),
            _ => false
        });
}
