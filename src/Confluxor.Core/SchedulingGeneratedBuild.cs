using Confluxor.Core.Workflows;

namespace Confluxor.Core.Scheduling;

public sealed partial class SchedulingTransaction
{
    internal SchedulingResult ResumeEligibleGeneratedBuild(ScheduledJob expected)
    {
        if (!jobs.TryGetValue(expected.Work.Id, out var job) || expected.Version != job.Version ||
            job.State != ScheduledState.Deferred || job.Reason is not (SchedulingReason.CapacityExhausted or SchedulingReason.MissingCapacity) ||
            job.EligibleAt is null || job.EligibleAt > now || !job.Governed || !MembershipAllows(job) ||
            clarifications.LastOrDefault(e => e.JobId == job.Work.Id)?.Inputs.Definition?.Mode != WorkflowMode.Build)
            return new(SchedulingStatus.Deferred, SchedulingReason.NotEligible);
        if (job.Reason == SchedulingReason.MissingCapacity && MissingPeriod(ApplicableAccounts(job.Work, RegisteredWorkspace(job))))
            return new(SchedulingStatus.Deferred, SchedulingReason.MissingCapacity);
        // No hold or dispatch exists in this state. Re-enter the normal admission checks and reserve afresh.
        return Save(job with { State = ScheduledState.Queued, Version = job.Version + 1 }, SchedulingStatus.Applied);
    }

    internal SchedulingResult RejectGeneratedBuild(ScheduledJob expected)
    {
        if (!jobs.TryGetValue(expected.Work.Id, out var job) || job.Version != expected.Version ||
            job.State != ScheduledState.Queued || !job.Governed || !MembershipAllows(job))
            return new(SchedulingStatus.Conflict, SchedulingReason.StaleLease);
        return Save(job with { State = ScheduledState.Rejected, EligibleAt = null, Reason = SchedulingReason.WorkUnavailable,
            Version = job.Version + 1 }, SchedulingStatus.Applied);
    }

    internal SchedulingResult CompleteGeneratedVerification(ScheduledJob expected, Guid checkpointId, string artifact,
        Guid author, Guid reviewer, bool passed, bool revised = false, Guid? coauthor = null,
        EngineeringIntentExecution? intent = null)
    {
        const string prefix = "t04-candidate:";
        if (!MayRunBuildChecks(expected) || !artifact.StartsWith(prefix, StringComparison.Ordinal) ||
            artifact.Length != prefix.Length + 64 || !artifact[prefix.Length..].All(char.IsAsciiHexDigit))
            return new(SchedulingStatus.Denied, SchedulingReason.StaleLease);
        var checkpoint = clarifications.LastOrDefault(c => c.JobId == expected.Work.Id);
        if (checkpoint?.Id != checkpointId || checkpoint.Inputs.EngineeringIntent != intent ||
            intent is not null && checkpoint.Inputs.StageGraph is null || author == reviewer ||
            (checkpoint.Inputs.StageGraph?.ParallelAuthors == true) != coauthor.HasValue ||
            (coauthor is { } second && (second == author || second == reviewer || !SettledStage("coauthor", second))) ||
            !SettledStage(revised ? "author-revision" : "author", author) ||
            !SettledStage(revised ? "review-revision" : "review", reviewer))
            return new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable);
        if (passed) return AcceptBuildCandidate(expected, artifact, verifiedStages: true);
        var failed = AcceptBuildCandidate(expected, "v02-verification-failed:" + artifact[prefix.Length..], verifiedStages: true);
        if (failed is not { Status: SchedulingStatus.Applied, Job: { State: ScheduledState.Completed } job }) return failed;
        // Completed is the existing ledger state for terminal confirmed zero-use local
        // checks. Keep its failure reason and immutable failed artifact in the same commit.
        return Save(job with { Reason = SchedulingReason.WorkUnavailable, Version = job.Version + 1 }, SchedulingStatus.Denied);

        bool SettledStage(string role, Guid dispatch)
        {
            var prefix = $"v02-stage:{expected.Work.Id:N}:{checkpointId:N}:{role}:";
            var stage = jobs.Values.SingleOrDefault(j => j.DispatchId == dispatch);
            if (stage is not { State: ScheduledState.Completed, Reason: SchedulingReason.None,
                    TerminalConfirmed: true, Governed: true } ||
                !stage.Work.WorkReference.StartsWith(prefix, StringComparison.Ordinal) ||
                stage.Work.WorkVersion != expected.Work.WorkVersion || stage.Work.TaskId != expected.Work.TaskId ||
                stage.Work.ProviderId != (checkpoint.Inputs.StageGraph?.Find(role)?.Provider ?? expected.Work.ProviderId)) return false;
            var inputs = clarifications.LastOrDefault(c => c.JobId == stage.Work.Id)?.Inputs;
            return inputs?.Authority.Scope == checkpoint.Inputs.Authority.Scope &&
                inputs.Authority.Requester == checkpoint.Inputs.Authority.Requester &&
                settlements.Values.Any(s => s.Evidence.JobId == stage.Work.Id && s.Evidence.TerminalConfirmed &&
                    s.Evidence.EvidenceReference == $"execution:{dispatch:N}");
        }
    }

    internal EngineeringIntentExecution? GeneratedStageIntent(string reference) =>
        TryGeneratedStage(reference, out var parent, out var checkpoint, out _) &&
        clarifications.LastOrDefault(c => c.JobId == parent) is { } bound && bound.Id == checkpoint
            ? bound.Inputs.EngineeringIntent : null;

    public static bool TryGeneratedStage(string reference, out Guid parent, out Guid checkpoint, out string role)
    {
        parent = checkpoint = default;
        role = "";
        if (!reference.StartsWith("v02-stage:", StringComparison.Ordinal)) return false;
        var parts = reference.Split(':');
        if (parts.Length != 5 || !Guid.TryParseExact(parts[1], "N", out parent) ||
            !Guid.TryParseExact(parts[2], "N", out checkpoint) ||
            parts[3] is not ("author" or "coauthor" or "review" or "author-revision" or "review-revision") ||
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
            inputs.Definition?.Step != role || inputs.Definition.Mode != WorkflowMode.Analyze ||
            !MembershipAllows(bound.Inputs) || !bound.Inputs.Evaluate(WorkflowBoundary.Dispatch, now).Covered)
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);

        if (!StageAuthorized(parent, bound.Inputs, role, work, inputs))
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);

        foreach (var previous in EngineeringStageGraph.Prerequisites(role, bound.Inputs.StageGraph?.ParallelAuthors == true))
        {
            var prefix = $"v02-stage:{parentId:N}:{checkpointId:N}:{previous}:";
            if (!jobs.Values.Any(j => j.Work.WorkReference.StartsWith(prefix, StringComparison.Ordinal) &&
                j.TerminalConfirmed && j.State == ScheduledState.Completed && j.Reason == SchedulingReason.None &&
                settlements.Values.Any(s => s.Evidence.JobId == j.Work.Id && s.Evidence.TerminalConfirmed &&
                    s.Evidence.EvidenceReference == $"execution:{j.DispatchId:N}")))
                return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        }

        // Even after an uncertain external effect or a changed question, no second
        // dispatch identity may replace the same stage. Resolve a conflicting history explicitly.
        var parentPrefix = $"v02-stage:{parentId:N}:";
        var old = jobs.Values.FirstOrDefault(j => j.Work.WorkReference.StartsWith(parentPrefix, StringComparison.Ordinal) &&
            j.Work.WorkReference.Split(':') is [_, _, _, var earlierRole, _] && earlierRole == role);
        if (old is null || old.Work.Id == work.Id) return null;
        return new(SchedulingStatus.Conflict, SchedulingReason.Replay, old);
    }

    private bool GeneratedParentAllows(ScheduledJob child) => GeneratedParentAllows(child,
        id => jobs.GetValueOrDefault(id), id => clarifications.LastOrDefault(e => e.JobId == id), MembershipAllows, now);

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
            StageAuthorized(parent, bound.Inputs, role, child.Work, childBound.Inputs) &&
            bound.Inputs.EngineeringPolicyDigest is not null && childBound.Inputs.EngineeringPolicyDigest is not null &&
            membershipAllows(bound.Inputs) && bound.Inputs.Evaluate(WorkflowBoundary.Dispatch, now).Covered;
    }

    private static bool StageAuthorized(ScheduledJob parent, ScheduledStepInputs bound, string role, ScheduledWork work, ScheduledStepInputs inputs)
    {
        if (bound.StageGraph is not { } graph) return role != "coauthor" && parent.Work.ProviderId == work.ProviderId;
        return graph.Find(role) is { } grant && grant.Provider == work.ProviderId && grant.Funding == work.Funding &&
            work.Resources.Any(r => r.Resource.Kind == ResourceKind.OutputTokens && r.Amount > 0 && r.Amount <= grant.MaximumOutputTokens) &&
            inputs.UsageQuote is { Enforceable: true } quote && quote.MaximumUsd <= grant.MaximumUsd;
    }
}
