using Confluxor.Core.Workflows;

internal static class BuildLifecycleChecks
{
    public static void Run()
    {
        var limits = new BuildStageLimits(60, 240, 600, 1, 2);
        var policy = new BuildExecutionPolicy(1, 3600, 3600, 229376, 45056, 180224,
            76800, 1024 * 1024, 0, 0, 1, [.. Enumerable.Repeat(limits, Enum.GetValues<BuildStage>().Length)]);
        Require(policy.Validate().IsEmpty, "supported policy");
        var equivalent = policy with { Stages = [.. policy.Stages] };
        Require(policy == equivalent && policy.GetHashCode() == equivalent.GetHashCode() &&
            policy.Digest() == equivalent.Digest(), "stable policy identity across durable copies");
        var oversized = policy with { Stages = policy.Stages.SetItem(1, limits with { StartToCloseSeconds = 301 }) };
        Require(oversized.Validate().Contains("Stages.Author.StartToCloseSeconds"), "transport ceiling");
        Require((policy with { MaximumStreamBytes = 1 }).Validate().Contains("MaximumStreamBytes"), "envelope bound");
        var now = DateTimeOffset.UnixEpoch.AddYears(1);
        var end = now.AddHours(1);
        var deadlines = BuildAttemptDeadlines.Create(limits, now, now.AddSeconds(3), end);
        Require(deadlines?.FinishBy == now.AddSeconds(243) && deadlines.Value.GrantExpiresAt == now.AddSeconds(253),
            "derived execution and settlement deadlines");
        Require(BuildAttemptDeadlines.Create(limits, now, now.AddSeconds(60), end) is null, "exclusive lease start boundary");
        Require(BuildAttemptDeadlines.Create(limits, now, now, now.AddSeconds(239)) is null, "insufficient run horizon");

        var run = BuildRunMachine.Initial;
        Advance(BuildRunEventKind.SourceCaptured, BuildRunState.SourceSealed, BuildStage.Author);
        Advance(BuildRunEventKind.StartStage, BuildRunState.Authoring, BuildStage.Author);
        Advance(BuildRunEventKind.StageSucceeded, BuildRunState.Reviewing, BuildStage.Review);
        Require(BuildRunMachine.Next(run, new(BuildRunEventKind.StageSucceeded, BuildStage.Author), policy, now, end) is null,
            "stale stage completion");
        Advance(BuildRunEventKind.Block, BuildRunState.Blocked, BuildStage.Review, BuildReasonCode.UncertainDispatch);
        Require(run.ResumeTo == BuildRunState.Reviewing, "review continuation position");
        Require(BuildRunMachine.Next(run, new(BuildRunEventKind.Resume, run.Stage), policy, end, end) is null,
            "expired continuation");
        Advance(BuildRunEventKind.Resume, BuildRunState.Reviewing, BuildStage.Review);
        Advance(BuildRunEventKind.RevisionRequested, BuildRunState.Revising, BuildStage.AuthorRevision);
        Advance(BuildRunEventKind.StageSucceeded, BuildRunState.Reviewing, BuildStage.ReviewRevision);
        Require(BuildRunMachine.Next(run, new(BuildRunEventKind.RevisionRequested, run.Stage), policy, now, end)?.State ==
            BuildRunState.Failed, "second revision refusal");
        Advance(BuildRunEventKind.ReviewAccepted, BuildRunState.Verifying, BuildStage.Verify);
        Require(BuildRunMachine.Next(run, new(BuildRunEventKind.VerificationFailed, run.Stage), policy, now, end)?.State ==
            BuildRunState.Failed, "failed verification never advances to publication");
        Advance(BuildRunEventKind.StageSucceeded, BuildRunState.CandidateReady, BuildStage.CreateCommit);
        Advance(BuildRunEventKind.CommitMaterialized, BuildRunState.AwaitingApproval, BuildStage.PushBranch);
        Require(BuildRunMachine.Next(run, new(BuildRunEventKind.BranchConfirmed, run.Stage), policy, now, end) is null,
            "missing approval");
        Advance(BuildRunEventKind.PublicationApproved, BuildRunState.Publishing, BuildStage.PushBranch);
        Advance(BuildRunEventKind.BranchConfirmed, BuildRunState.Publishing, BuildStage.CreateDraft);
        Advance(BuildRunEventKind.DraftConfirmed, BuildRunState.Published, BuildStage.CreateDraft);
        Require(BuildRunMachine.Next(run, new(BuildRunEventKind.Cancel, run.Stage), policy, now, end) is null,
            "terminal run cannot be reopened");
        Console.WriteLine("PASS Build lifecycle policy and transitions");

        void Advance(BuildRunEventKind kind, BuildRunState expected, BuildStage stage, BuildReasonCode reason = BuildReasonCode.None)
        {
            run = BuildRunMachine.Next(run, new(kind, run.Stage, reason), policy, now, end)
                ?? throw new InvalidOperationException($"Missing transition for {kind}.");
            Require(run.State == expected && run.Stage == stage, $"{kind} reaches {expected}/{stage}");
        }
    }

    private static void Require(bool valid, string check)
    {
        if (!valid) throw new InvalidOperationException($"Build lifecycle check failed: {check}.");
    }
}
