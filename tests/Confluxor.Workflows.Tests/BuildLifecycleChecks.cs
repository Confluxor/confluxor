using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Collections.Immutable;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Workflows;

internal static class BuildLifecycleChecks
{
    public static void Run()
    {
        var limits = new BuildStageLimits(60, 240, 600, 1, 2);
        var policy = new BuildExecutionPolicy(1, 3600, 3600, 229376, 45056, 180224,
            76800, 1024 * 1024, 0, 0, 1, [.. Enumerable.Repeat(limits, Enum.GetValues<BuildStage>().Length)]);
        Require(policy.Validate().IsEmpty, "supported policy");
        CheckClosedDispatchAdoptionAdmission(policy);
        var equivalent = policy with { Stages = [.. policy.Stages] };
        Require(policy == equivalent && policy.GetHashCode() == equivalent.GetHashCode() &&
            policy.Digest() == equivalent.Digest(), "stable policy identity across durable copies");
        var oversized = policy with { Stages = policy.Stages.SetItem(1, limits with { StartToCloseSeconds = 901, ScheduleToCloseSeconds = 961 }) };
        Require(oversized.Validate().Contains("Stages.Author.StartToCloseSeconds"), "transport ceiling");
        var longest = policy with { Stages = policy.Stages.SetItem(1, limits with { StartToCloseSeconds = 900, ScheduleToCloseSeconds = 960 }) };
        Require(longest.Validate().IsEmpty, "a provider stage may use the whole configured transport ceiling");
        var verifyIndex = (int)BuildStage.Verify - 1;
        var verifyLimit = limits with { StartToCloseSeconds = 600, ScheduleToCloseSeconds = 660 };
        Require((policy with { Stages = policy.Stages.SetItem(verifyIndex, verifyLimit) }).Validate().IsEmpty &&
            (policy with { Stages = policy.Stages.SetItem(verifyIndex, verifyLimit with { StartToCloseSeconds = 601 }) })
            .Validate().Contains("Stages.Verify.StartToCloseSeconds"), "contained verification supports the configured ceiling only");
        Require((policy with { MaximumStreamBytes = 1 }).Validate().Contains("MaximumStreamBytes"), "envelope bound");
        if (!OperatingSystem.IsWindows())
        {
            CheckConfiguredPolicy(policy);
            CheckSenderOutcomeCustody();
            CheckUnclaimedSubscriptionFence();
            CheckHistoricalOutputManifest();
        }
        var now = DateTimeOffset.UnixEpoch.AddYears(1);
        var end = now.AddHours(1);
        var deadlines = BuildAttemptDeadlines.Create(limits, now, now.AddSeconds(3), end);
        Require(deadlines?.FinishBy == now.AddSeconds(243) && deadlines.Value.GrantExpiresAt == now.AddSeconds(253),
            "derived execution and settlement deadlines");
        CheckAbsoluteAttemptDeadline(now, deadlines!.Value);
        Require(BuildAttemptDeadlines.Create(limits, now, now.AddSeconds(60), end) is null, "exclusive lease start boundary");
        Require(BuildAttemptDeadlines.Create(limits, now, now, now.AddSeconds(239)) is null, "insufficient run horizon");
        Require(policy.SourceCaptureBudget(now, now.AddSeconds(59)) == TimeSpan.FromSeconds(240) &&
            policy.SourceCaptureBudget(now, now.AddSeconds(60)) == TimeSpan.Zero &&
            policy.SourceCaptureCloseBy(now) == now.AddSeconds(600), "source capture uses the persisted stage and run horizons");
        var clock = new BuildStageClock(BuildRunState.Reviewing, BuildStage.Review, now, now.AddSeconds(10), now.AddSeconds(69));
        Require(clock.Deadlines(policy, BuildStage.Review)?.FinishBy == now.AddSeconds(309) &&
            clock.Deadlines(policy, BuildStage.Author) is null &&
            (clock with { ObservedAt = now.AddSeconds(70) }).Deadlines(policy, BuildStage.Review) is null &&
            (clock with { Revoked = true }).Deadlines(policy, BuildStage.Review) is null &&
            (clock with { State = BuildRunState.Blocked }).Deadlines(policy, BuildStage.Review) is null,
            "a persisted stage starts within its own window and only from an eligible run position");
        Require((clock with { ObservedAt = now.AddSeconds(110) }).Deadlines(policy, BuildStage.Review, now.AddSeconds(100))
                is { FinishBy: var finish, CloseBy: var close } && finish == now.AddSeconds(350) && close == now.AddSeconds(610) &&
            (clock with { ObservedAt = now.AddSeconds(400) }).Deadlines(policy, BuildStage.Review, now.AddSeconds(390)) is null,
            "an authorized successor gets a new queue window without extending the original stage deadline");
        var commit = new BuildStageClock(BuildRunState.CandidateReady, BuildStage.CreateCommit, now, now.AddSeconds(10), now.AddSeconds(3_000));
        var commitLimits = policy.Stage(BuildStage.CreateCommit);
        var runEnds = now.AddSeconds(policy.RunSeconds);
        Require((commit with { ObservedAt = runEnds.AddSeconds(-commitLimits.StartToCloseSeconds) }).Deadlines(policy, BuildStage.CreateCommit)
                is { FinishBy: var commitBy } && commitBy == runEnds &&
            (commit with { ObservedAt = runEnds.AddSeconds(1 - commitLimits.StartToCloseSeconds) }).Deadlines(policy, BuildStage.CreateCommit) is null &&
            (commit with { Revoked = true, ObservedAt = now.AddSeconds(20) }).Deadlines(policy, BuildStage.CreateCommit) is null &&
            (commit with { State = BuildRunState.Blocked, ObservedAt = now.AddSeconds(20) }).Deadlines(policy, BuildStage.CreateCommit) is null &&
            (commit with { ObservedAt = now.AddSeconds(20) }).Deadlines(policy, BuildStage.CreateCommit)?.FinishBy ==
                now.AddSeconds(20 + commitLimits.StartToCloseSeconds),
            "a commit attempt starts with the request that creates it and ends before the sealed run deadline");

        var run = BuildRunMachine.Initial;
        Advance(BuildRunEventKind.SourceCaptured, BuildRunState.SourceSealed, BuildStage.Author);
        var adopted = BuildRunMachine.Next(run, new(BuildRunEventKind.AdoptAuthor, BuildStage.Author), policy, now, end);
        Require(adopted is { State: BuildRunState.Reviewing, Stage: BuildStage.Review } &&
            BuildRunMachine.Next(adopted.Value, new(BuildRunEventKind.AdoptAuthor, BuildStage.Review), policy, now, end) is null &&
            BuildRunMachine.Next(run, new(BuildRunEventKind.AdoptAuthor, BuildStage.Review), policy, now, end) is null,
            "a legacy author can be adopted once from a sealed source, never as a repeated stage transition");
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
        CheckRevisionRounds(policy, now, end);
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
        CheckUncertainOccupancy(now);
        CheckVerificationSlot(policy, now);
        CheckPinnedIssueAuthority(policy, now);
        CheckAdmittedInputSeal(now);
        Console.WriteLine("PASS Build lifecycle policy and transitions");

        void Advance(BuildRunEventKind kind, BuildRunState expected, BuildStage stage, BuildReasonCode reason = BuildReasonCode.None)
        {
            run = BuildRunMachine.Next(run, new(kind, run.Stage, reason), policy, now, end)
                ?? throw new InvalidOperationException($"Missing transition for {kind}.");
            Require(run.State == expected && run.Stage == stage, $"{kind} reaches {expected}/{stage}");
        }
    }

    private static void CheckRevisionRounds(BuildExecutionPolicy one, DateTimeOffset now, DateTimeOffset end)
    {
        Require((one with { MaximumRevisionRounds = 0 }).Validate().IsEmpty &&
            (one with { MaximumRevisionRounds = BuildStageRole.MaximumRevisionRounds }).Validate().IsEmpty &&
            (one with { MaximumRevisionRounds = -1 }).Validate().Contains("MaximumRevisionRounds") &&
            (one with { MaximumRevisionRounds = BuildStageRole.MaximumRevisionRounds + 1 }).Validate().Contains("MaximumRevisionRounds"),
            "the number of revision rounds is configurable and bounded");
        var policy = one with { MaximumRevisionRounds = 3 };
        var run = new BuildRunPosition(BuildRunState.Reviewing, BuildStage.Review, 0);
        for (var round = 1; round <= 3; round++)
        {
            run = BuildRunMachine.Next(run, new(BuildRunEventKind.RevisionRequested, run.Stage), policy, now, end)!.Value;
            Require(run is { State: BuildRunState.Revising, Stage: BuildStage.AuthorRevision } && run.Ordinal == round, "each request opens the next round");
            run = BuildRunMachine.Next(run, new(BuildRunEventKind.StageSucceeded, run.Stage), policy, now, end)!.Value;
            Require(run is { State: BuildRunState.Reviewing, Stage: BuildStage.ReviewRevision } && run.Ordinal == round, "a revision is reviewed in its own round");
            Require(BuildRunMachine.Next(run, new(BuildRunEventKind.ReviewAccepted, run.Stage), policy, now, end)?.State ==
                BuildRunState.Verifying, "any round can be accepted");
        }
        Require(BuildRunMachine.Next(run, new(BuildRunEventKind.RevisionRequested, run.Stage), policy, now, end)?.State ==
            BuildRunState.Failed, "the last sealed round ends the run");
        for (var round = 0; round <= 3; round++)
        {
            var next = BuildRunMachine.Next(new(BuildRunState.Verifying, BuildStage.Verify, round),
                new(BuildRunEventKind.VerificationRevisionRequested, BuildStage.Verify), policy, now, end);
            Require(round == 3 ? next is null : next is { State: BuildRunState.Revising, Stage: BuildStage.AuthorRevision } &&
                next.Value.Ordinal == round + 1, "failed checks open the next sealed round and never one beyond it");
        }
        Require(policy.MaximumVerificationClaims() == 4 * policy.Stage(BuildStage.Verify).MaximumAttempts,
            "every round's candidate can reach the required checks");
        CheckVerificationReport();

        var roles = EngineeringStageGraph.Roles(false, 3);
        Require(roles.SequenceEqual(["author", "review", "author-revision", "review-revision", "author-revision-2",
                "review-revision-2", "author-revision-3", "review-revision-3"]) &&
            EngineeringStageGraph.Roles(false, 0).SequenceEqual(EngineeringStageGraph.Roles(false)) &&
            EngineeringStageGraph.Roles(false, 1).SequenceEqual(EngineeringStageGraph.Roles(false)),
            "later rounds follow the original roles in order");
        Require(roles.All(role => BuildStageRole.TryParse(role, out var stage, out var ordinal) &&
                BuildStageRole.For(stage, ordinal) == role && BuildStageAttempt.First(Guid.NewGuid(), role, "") is { } attempt &&
                attempt.Stage == stage && attempt.Ordinal == ordinal) &&
            BuildStageRole.Grant("review-revision-3") == "review-revision" && BuildStageRole.Grant("coauthor") == "coauthor",
            "a role and its stage position identify each other");
        foreach (var invalid in new[] { null, "", "coauthor", "author-2", "author-revision-", "author-revision-1", "author-revision-9",
                     "author-revision-02", "author-revision-2x", "review-revision2", "Review", "verify" })
            Require(!BuildStageRole.TryParse(invalid, out _, out _) && !BuildStageRole.IsAuthor(invalid) &&
                !BuildStageRole.IsReview(invalid), "an unknown role has no stage: " + invalid);
        var graph = new EngineeringStageGraph(1, false, [.. EngineeringStageGraph.Roles(false).Select(role =>
            new EngineeringStageGrant(role, "fixture", "model", ExecutionFunding.Local, 0, 8192))]);
        Require(graph.Find("author-revision-3")?.Role == "author-revision" && graph.Find("review-revision-2")?.Role == "review-revision" &&
            graph.Find("author-revision-9") is null, "later rounds run under the sealed revision grants");
        Require(roles.All(role => BuildStageRole.IsRevision(role) == role.Contains("revision", StringComparison.Ordinal)) &&
            !BuildStageRole.IsRevision("coauthor") && !BuildStageRole.IsRevision("author-revision-9"), "every round counts as a revision");
        var second = new BuildStageClock(BuildRunState.Revising, BuildStage.AuthorRevision, now, now, now) { Ordinal = 2 };
        Require(second.Deadlines(policy, BuildStage.AuthorRevision, ordinal: 2) is not null &&
            second.Deadlines(policy, BuildStage.AuthorRevision, ordinal: 1) is null,
            "an earlier round cannot start once a later round is current");
        Console.WriteLine("PASS configurable Build revision rounds");
    }

    private static void CheckVerificationReport()
    {
        ImmutableArray<EngineeringCheckEvidence> checks = [new("first", 0), new("second", 1), new("third", 2), new("fourth", 3)];
        var report = BuildVerificationFailure.Describe(checks, new Dictionary<string, string>
        {
            ["first"] = "unused", ["second"] = new string('x', 9000) + "\u001b[31mred\u001b[0m\0\té last line",
            ["third"] = "Authorization: " + "Bearer fixture"
        });
        var failure = new BuildVerificationFailure(0, new string('a', 64), Guid.NewGuid(), Guid.NewGuid(), report);
        Require(failure.Valid && report.Contains("check first: Passed (exit 0)") && report.Contains("check second: Failed (exit 1)") &&
            !report.Contains("unused") && report.Contains("red ? last line") && !report.Contains("Bearer") &&
            report.Contains("output of third (end):\n(withheld") && report.Contains("output of fourth (end):\n(no output was captured)"),
            "the report keeps the end of each failed check, drops control sequences and withholds credentials");
        var many = Enumerable.Range(0, 32).Select(index => new EngineeringCheckEvidence($"check-{index}", 1)).ToImmutableArray();
        Require((failure with { Report = BuildVerificationFailure.Describe(many, many.ToDictionary(check => check.Name, _ => new string('y', 9000))) }).Valid,
            "many failed checks stay within the bound");
        Require(!(failure with { Report = new string('z', BuildVerificationFailure.MaximumReportBytes + 1) }).Valid &&
            !(failure with { Ordinal = BuildStageRole.MaximumRevisionRounds }).Valid && !(failure with { Report = "a\u001bb" }).Valid,
            "an oversized, late or unprintable failure is refused");
    }

    private static void CheckClosedDispatchAdoptionAdmission(BuildExecutionPolicy execution)
    {
        var digest = new string('a', 64);
        var profile = new EngineeringProfilePolicy(new(Guid.NewGuid(), digest), Guid.NewGuid(),
            "remote-git", digest, digest, null) { BuildPolicy = execution };
        var intent = new EngineeringRunIntent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), 1, Guid.NewGuid(), digest, true, Guid.NewGuid(), WorkflowMode.Build,
            profile, digest) { Supersedes = Guid.NewGuid() };
        var controls = new EngineeringOperationalControls();
        controls.StopDispatch();
        Require(!controls.MayDispatch("fixture") && controls.MayAdmitPendingAdoption(intent, "fixture"),
            "a sealed successor can be admitted while all dispatch remains closed");
        Require(!controls.MayAdmitPendingAdoption(intent with { Supersedes = null }, "fixture") &&
            !controls.MayAdmitPendingAdoption(intent with { Imported = false }, "fixture") &&
            !controls.MayAdmitPendingAdoption(intent with { Policy = profile with { BuildPolicy = null } }, "fixture") &&
            !controls.MayAdmitPendingAdoption(intent with { Policy = profile with { SourceKind = "local-directory" } }, "fixture"),
            "only a sealed imported remote Build successor qualifies");
        controls.DisableProvider("fixture");
        Require(!controls.MayAdmitPendingAdoption(intent, "fixture"), "provider revocation still denies admission");
        controls.StopAdmission();
        Require(!controls.MayAdmitPendingAdoption(intent, "another"), "the admission stop remains effective");
    }

    private static void CheckAdmittedInputSeal(DateTimeOffset now)
    {
        const string provider = "fixture-provider";
        var digest = new string('a', 64);
        var scope = new StepInputScope(Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"), "fixture-revision");
        var repository = Guid.NewGuid();
        var work = new ScheduledWork(Guid.NewGuid(), provider, scope.Task, null, "fixture", scope.Revision,
            ExecutionFunding.Local, [new(new(ResourceKind.LocalComputeSlots), 1)], now);
        var definition = new StepInputDefinition(1, "fixture", "fixture", WorkflowMode.Build,
            [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch], []);
        var grants = EngineeringStageGraph.Roles(false).Select(role =>
            new EngineeringStageGrant(role, provider, "fixture-model", ExecutionFunding.Subscription, 0, 64)).ToImmutableArray();
        var admitted = new AdmittedBuildInputs(512, 1024, new(2048, 8192), [provider]);
        var graph = new EngineeringStageGraph(1, false, grants)
        {
            QualifiedIntentGrant = digest, QualifiedGrantExpiresAt = now.AddMinutes(5),
            ProviderManagedSubscriptionCompute = true, LocalVerificationWithoutInference = true,
            AdmittedInputs = admitted
        };
        var source = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add("README.md", [.. "fixture"u8]);
        var policy = new GeneratedBuildPolicy(new(work.Id, work.WorkVersion,
            ImmutableDictionary<string, string>.Empty.Add(repository.ToString("D"), digest), source, source,
            ["fixture-check"], TimeSpan.FromSeconds(30)), ["README.md"])
        {
            VerificationPolicyDigest = digest, MaximumExcerptBytes = 512, MaximumResponseBytes = 1024,
            EffectiveSubscriptionInputLimits = admitted.EffectiveSubscriptionInputLimits
        };
        var before = Convert.ToHexString(SHA256.HashData("fixture"u8));
        var original = new JsonObject { ["policy"] = new string('a', 64), ["edits"] = new JsonArray
        {
            new JsonObject { ["path"] = "README.md", ["beforeSha256"] = before, ["utf8"] = "changed" }
        } }.ToJsonString();
        Require(policy.Apply(original) is null && policy.RebindVerifiedAuthorResponse(original) is { } rebound &&
            policy.Apply(rebound) is not null &&
            policy.RebindVerifiedAuthorResponse(original.Replace(before, new string('0', 64), StringComparison.Ordinal)) is null &&
            policy.RebindVerifiedAuthorResponse(original.Replace("\"edits\"", "\"policy\":\"x\",\"edits\"",
                StringComparison.Ordinal)) is null,
            "a retained author proposal is rebound only after strict structure and source-preimage validation");
        Require(graph.Within(0) && !(graph with { AdmittedInputs = admitted with { Egress = ["unapproved"] } }).Within(0),
            "admitted inputs must use declared recipients and validated limits");
        var routes = ImmutableHashSet.Create(provider);
        var initial = StockEngineeringCatalog.ReconstructAdmittedBuildPlan(work, definition, graph, grants[0], repository, 0, policy, routes, routes);
        var changed = StockEngineeringCatalog.ReconstructAdmittedBuildPlan(work, definition,
            graph with { AdmittedInputs = admitted with { MaximumResponseBytes = 2048 } }, grants[0], repository, 0, policy, routes, routes);
        Require(initial.ComputePolicyDigest() != changed.ComputePolicyDigest(), "admitted reconstruction limits are covered by the durable binding");
    }

    private static void CheckAbsoluteAttemptDeadline(DateTimeOffset start, BuildAttemptDeadlines deadlines)
    {
        var request = ExecutionRequest.ForPureInference("synthetic", "fixture-model", TimeSpan.FromMinutes(4)) with
            { ExecutionDeadlineUtc = deadlines.FinishBy };
        Require(request.LimitExecutionDuration(start.AddSeconds(13), TimeSpan.FromMinutes(4)) == TimeSpan.FromSeconds(230) &&
            request.LimitExecutionDuration(start.AddSeconds(13), TimeSpan.FromSeconds(20)) == TimeSpan.FromSeconds(20) &&
            request.LimitExecutionDuration(deadlines.FinishBy, TimeSpan.FromMinutes(4)) == TimeSpan.Zero,
            "elapsed coordination work reduces the remaining provider time without moving the absolute deadline");
        var coordinated = new CoordinatedExecutionRequest("fixture", "synthetic-task", request,
            new(ExecutionMode.PureInference), new() { AllowedModes = [ExecutionMode.PureInference] },
            new() { MaximumOutputTokens = 40 }, new(), new() { OutputTokens = 40 }, TimeSpan.FromMinutes(4));
        var registry = new ProviderRegistry();
        try
        {
            var expired = new ExecutionCoordinator(registry, TimeProvider.System).ExecuteAsync(coordinated).GetAwaiter().GetResult();
            Require(expired is { Outcome: CoordinatedExecutionOutcome.TimedOut, Reason: CoordinationReason.ExecutionDeadlineExceeded },
                "an expired durable execution deadline is reported before provider acquisition");
        }
        finally { registry.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    private static void CheckPinnedIssueAuthority(BuildExecutionPolicy execution, DateTimeOffset now)
    {
        var workspace = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var task = Guid.NewGuid();
        var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
        var digest = new string('a', 64);
        var policy = new EngineeringProfilePolicy(new(Guid.NewGuid(), digest), Guid.NewGuid(), "remote-git", digest, digest, source)
            { BuildPolicy = execution };
        var intent = new EngineeringRunIntent(workspace, actor, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
            task, "1:1", true, Guid.NewGuid(), WorkflowMode.Build, policy, digest) { TaskContentRevision = digest };
        var authority = intent.DirectAuthority();
        var issue = new SourceIssue("fixture", "1", "https://fixture.invalid/issue/1", now, now, "provider-revision",
            "Synthetic issue", "Fixture input", "open", ["owner"]) { ContentRevision = digest };
        var refreshed = new BacklogItem(task, source, IssueAvailability.Visible, TaskOwnerState.Verified, actor, null, "2:1", issue);
        Require(SchedulingTransaction.MatchesImportedAuthority(authority, refreshed, intent) &&
            !SchedulingTransaction.MatchesImportedAuthority(authority, refreshed) &&
            !SchedulingTransaction.MatchesImportedAuthority(authority, refreshed with { Issue = issue with { ContentRevision = new string('b', 64) } }, intent) &&
            !SchedulingTransaction.MatchesImportedAuthority(authority, refreshed with { Owner = Guid.NewGuid() }, intent) &&
            !SchedulingTransaction.MatchesImportedAuthority(authority,
                refreshed with { Owner = null, Issue = null, Ownership = TaskOwnerState.Stale }, intent),
            "a refreshed projection keeps the pinned issue authority only for the same content and current assignment");

        var stale = new WorkSourceState(new(source, "fixture-source", TimeSpan.FromMinutes(1), [actor]),
            new(FreshUntil: now.AddSeconds(-1), Availability: IssueAvailability.Visible),
            [new(task, source, issue, 2, 1)], [new("owner", actor)], [], MappingVersion: 1);
        var member = new WorkspaceMembership(workspace, actor, 1, WorkspaceRole.Engineer, MembershipStatus.Active);
        Require(SchedulingTransaction.ResolveBacklogAuthority(workspace, task, actor, stale, [member], now, intent) is null &&
            SchedulingTransaction.ResolveAdmittedBuildSourceAuthority(intent, stale, [member], now)?.Scope == authority.Scope,
            "projection expiry prevents another launch while preserving the original committed dispatch");
        Require(SchedulingTransaction.ResolveAdmittedBuildSourceAuthority(intent, stale with { Enabled = false }, [member], now) is null &&
            SchedulingTransaction.ResolveAdmittedBuildSourceAuthority(intent, stale, [member with { Status = MembershipStatus.Disabled }], now) is null &&
            SchedulingTransaction.ResolveAdmittedBuildSourceAuthority(intent, stale with
            { Tasks = [stale.Tasks[0] with { Issue = issue with { Availability = IssueAvailability.Deleted } }] }, [member], now) is null,
            "disabled source, revoked membership and observed issue deletion revoke admitted source authority");
    }

    [UnsupportedOSPlatform("windows")]
    private static void CheckHistoricalOutputManifest()
    {
        var scratch = Path.Combine(Environment.CurrentDirectory, "diagnostics", "v02", $"output-manifest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratch, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var file = Path.Combine(scratch, "personal-output.json");
            var owner = Guid.NewGuid();
            var workspace = Guid.NewGuid();
            var provider = new string('p', 128);
            var digest = new string('a', 64);
            var policy = new PersonalOutputAdmission(2, owner, workspace, provider, Guid.NewGuid(), Guid.NewGuid(), 32768, 230891)
            {
                Quarantines = [.. Enumerable.Range(0, 10).Select(_ => new PersonalQualificationQuarantine(1, owner, workspace,
                    provider, Guid.NewGuid(), Guid.NewGuid(), digest, digest))]
            };
            var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
                { WriteIndented = true };
            var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(policy, options);
            File.WriteAllBytes(file, bytes);
            var pin = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var maximum = PersonalOutputAdmission.MaximumDocumentBytes;
            Require(bytes.Length > 4096, "Historical fixture exceeds the original pinned-read limit");
            Require(EngineeringGenerations.FileMatches(file, pin, maximum), "Worker admits the ten-entry manifest");
            Require(System.Text.Json.JsonSerializer.Deserialize<PersonalOutputAdmission>(
                    ChatGptOAuthTransport.ReadPinned(file, pin, maximum), options) is { Valid: true, Quarantines.Length: 10 },
                "Sender admits the ten-entry manifest");

            var oversized = bytes.Concat(Enumerable.Repeat((byte)' ', maximum + 1 - bytes.Length)).ToArray();
            File.WriteAllBytes(file, oversized);
            pin = Convert.ToHexStringLower(SHA256.HashData(oversized));
            Require(!EngineeringGenerations.FileMatches(file, pin, maximum), "Worker refuses a correctly pinned oversized manifest");
            try
            {
                ChatGptOAuthTransport.ReadPinned(file, pin, maximum);
            }
            catch (InvalidOperationException)
            {
                return;
            }
            Require(false, "Sender refuses a correctly pinned oversized manifest");
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    [UnsupportedOSPlatform("windows")]
    private static void CheckSenderOutcomeCustody()
    {
        var directory = Path.Combine(Environment.CurrentDirectory, "diagnostics", "v02", $"build-outcome-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            using var root = PosixPrivateStorage.OpenDirectory(directory);
            var route = new NativeInferenceRoute("fixture", NativeInferenceRoute.ChatGpt, "fixture-model", "registered-oauth",
                4096, 1024, 30) { SubscriptionInputLimits = new(1024, 4096) };
            var digest = new string('a', 64);
            var config = new DedicatedProviderSender.Configuration(1, 1, 2, route, digest, 1024, null, "fixture",
                null, null, PermitLedgerDirectory: directory, PermitLedgerIdentity: PosixPrivateStorage.Identity(root),
                RequireCommittedHandoff: true) { PersonalInstallation = new(Guid.NewGuid(), "fixture") };
            var scope = new ScheduledProviderScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "fixture", digest);
            var binding = new ProviderDispatchBinding(scope.Workspace, scope.Member, scope.WorkId, scope.Dispatch, 1,
                route.Id, route.Model, ExecutionFunding.Subscription, digest, null, scope.Revision, digest)
                { PersonalProviderManagedSubscription = true };
            var request = System.Text.Encoding.UTF8.GetBytes("synthetic provider request");
            var requestDigest = DedicatedProviderSender.Digest(request);
            var permitDigest = DedicatedProviderSender.Digest("synthetic handoff permit"u8.ToArray());
            var known = new DedicatedSubscriptionHandoff.Receipt(scope.Dispatch, permitDigest, ExecutionStatus.Succeeded,
                "synthetic provider output", new(5, 0, null, 8, null));
            var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
            var claim = new ExclusiveProviderDispatch(directory, TimeProvider.System);
            Require(claim.SendAsync(scope.WorkId, deadline, request, () => true, _ => Task.FromResult(true), default)
                .IsCompletedSuccessfully, "synthetic sender created an exact consumed permit without contacting a provider");
            Require(ExclusiveProviderDispatch.ReadSubscriptionOutcome(config, binding, 8192) is null,
                "consumption of a permit alone does not attest a terminal outcome");
            ExclusiveProviderDispatch.RecordSubscriptionOutcome(config, binding, requestDigest, known, 8192);
            ExclusiveProviderDispatch.RecordSubscriptionOutcome(config, binding, requestDigest, known, 8192);
            Require(ExclusiveProviderDispatch.ReadSubscriptionOutcome(config, binding, 8192) == known &&
                ExclusiveProviderDispatch.ReadSubscriptionOutcome(config, binding with { LeaseEpoch = 2 }, 8192) is null,
                "the original dispatch can recover the saved outcome; a different attempt cannot");
            try
            {
                ExclusiveProviderDispatch.RecordSubscriptionOutcome(config, binding, requestDigest,
                    known with { Text = "replacement" }, 8192);
            }
            catch (InvalidDataException)
            {
                ExclusiveProviderDispatch.RecordSubscriptionOutcome(config, binding, requestDigest, known, 8192);
                return;
            }
            Require(false, "a conflicting sender result cannot replace the exact terminal receipt");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    // A personal Build permit that no send ever claimed is fenced once, exactly, and then attested as not sent.
    // Exclusive creation of the job claim is the linearization point that every send also passes.
    [UnsupportedOSPlatform("windows")]
    private static void CheckUnclaimedSubscriptionFence()
    {
        var directory = Path.Combine(Environment.CurrentDirectory, "diagnostics", "v02", $"build-fence-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            using var root = PosixPrivateStorage.OpenDirectory(directory);
            var route = new NativeInferenceRoute("fixture", NativeInferenceRoute.ChatGpt, "fixture-model", "registered-oauth",
                4096, 1024, 30) { SubscriptionInputLimits = new(1024, 4096) };
            var budgeted = route with { PersonalBuildBudget = new(32768, 8192, 262144, 60, 60) };
            var digest = new string('a', 64);
            var config = new DedicatedProviderSender.Configuration(1, 1, 2, budgeted, digest, 1024, null, "fixture",
                null, null, PermitLedgerDirectory: directory, PermitLedgerIdentity: PosixPrivateStorage.Identity(root),
                RequireCommittedHandoff: true) { PersonalInstallation = new(Guid.NewGuid(), "fixture") };
            ProviderDispatchBinding Binding() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
                route.Id, route.Model, ExecutionFunding.Subscription, digest, null, digest, digest)
                { PersonalProviderManagedSubscription = true };
            var unclaimed = Binding();
            var fence = ExclusiveProviderDispatch.UnclaimedFenceDigest(unclaimed);
            Require(fence == ExclusiveProviderDispatch.UnclaimedFenceDigest(unclaimed) &&
                fence != ExclusiveProviderDispatch.UnclaimedFenceDigest(unclaimed with { LeaseEpoch = 2 }),
                "the reconciliation fence identity is exact to its binding");
            var proof = ExclusiveProviderDispatch.FenceUnclaimedSubscription(config, unclaimed, fence, fence, 8192);
            Require(proof is { NotSent: true, Status: ExecutionStatus.PolicyUnavailable, Text: null, Usage: null } &&
                proof.Dispatch == unclaimed.Dispatch && ExclusiveProviderDispatch.ReadSubscriptionOutcome(config, unclaimed, 8192) == proof,
                "an unclaimed personal Build permit is fenced and attested as not sent");
            Require(ExclusiveProviderDispatch.FenceUnclaimedSubscription(config, unclaimed, fence, fence, 8192) is null &&
                ExclusiveProviderDispatch.ReadSubscriptionOutcome(config, unclaimed, 8192) == proof,
                "a second fence leaves the first attestation authoritative");
            var send = new ExclusiveProviderDispatch(directory, TimeProvider.System);
            var sent = false;
            try
            {
                _ = send.SendAsync(unclaimed.Job, DateTimeOffset.UtcNow.AddSeconds(30), "late synthetic send"u8.ToArray(),
                    () => true, _ => { sent = true; return Task.FromResult(true); }, default);
                Require(false, "a fenced permit cannot be sent");
            }
            catch (InvalidOperationException) { Require(!sent, "the fence prevents transmission"); }

            var claimed = Binding();
            Require(send.SendAsync(claimed.Job, DateTimeOffset.UtcNow.AddSeconds(30), "synthetic provider request"u8.ToArray(),
                () => true, _ => Task.FromResult(true), default).IsCompletedSuccessfully &&
                ExclusiveProviderDispatch.FenceUnclaimedSubscription(config, claimed,
                    ExclusiveProviderDispatch.UnclaimedFenceDigest(claimed),
                    ExclusiveProviderDispatch.UnclaimedFenceDigest(claimed), 8192) is null &&
                ExclusiveProviderDispatch.ReadSubscriptionOutcome(config, claimed, 8192) is null,
                "a claimed send is never attested as not sent; it stays uncertain until its own journal decides");
            var unbudgeted = config with { Route = route };
            try
            {
                ExclusiveProviderDispatch.FenceUnclaimedSubscription(unbudgeted, Binding(), fence, fence, 8192);
                Require(false, "a route without a personal Build budget cannot fence");
            }
            catch (InvalidDataException) { }
        }
        finally { Directory.Delete(directory, recursive: true); }

        var predecessor = new ScheduledJob(new ScheduledWork(Guid.NewGuid(), "fixture", "task", null, "stage", "revision",
            ExecutionFunding.Subscription, [], DateTimeOffset.UnixEpoch), ScheduledState.Completed, DateTimeOffset.UnixEpoch,
            null, 1, 3, DispatchId: Guid.NewGuid(), TerminalConfirmed: true);
        var successor = Guid.NewGuid();
        var recovery = new BuildStageRecovery(Guid.NewGuid(), Guid.NewGuid(), predecessor.Work.Id, predecessor.DispatchId!.Value,
            predecessor.Version, successor, 2, DateTimeOffset.UtcNow.AddMinutes(5));
        Require(recovery.Matches(predecessor, successor, 1, 1, DateTimeOffset.UtcNow, senderConfirmedNotSent: true) &&
            !recovery.Matches(predecessor, successor, 1, 1, DateTimeOffset.UtcNow) &&
            !(recovery with { Attempt = 3 }).Matches(predecessor, successor, 2, 1, DateTimeOffset.UtcNow, senderConfirmedNotSent: true),
            "only an attested unsent predecessor frees its own attempt; sent attempts never exceed the stage cap");
        Require((recovery with { Attempt = 3 }).Matches(predecessor, successor, 2, 1, DateTimeOffset.UtcNow,
                senderConfirmedNotSent: true, unsentAttempts: 2) &&
            !(recovery with { Attempt = 3 }).Matches(predecessor, successor, 2, 1, DateTimeOffset.UtcNow,
                senderConfirmedNotSent: true, unsentAttempts: 1) &&
            !recovery.Matches(predecessor, successor, 1, 1, DateTimeOffset.UtcNow, senderConfirmedNotSent: true, unsentAttempts: 0) &&
            !recovery.Matches(predecessor, successor, 1, 1, DateTimeOffset.UtcNow, senderConfirmedNotSent: true, unsentAttempts: 2),
            "every attested unsent attempt in the chain is excluded from the cap, and only those");
        var uncertain = predecessor with { State = ScheduledState.ReconciliationRequired, TerminalConfirmed = false };
        Require(!recovery.Matches(uncertain, successor, 1, 1, DateTimeOffset.UtcNow),
            "an uncertain predecessor still consumes its attempt");
        Require((recovery with { Attempt = 3 }).Matches(uncertain, successor, 2, 2, DateTimeOffset.UtcNow, unsentAttempts: 1) &&
            !(recovery with { Attempt = 3 }).Matches(uncertain, successor, 2, 2, DateTimeOffset.UtcNow),
            "an earlier unsent attempt frees its slot for an uncertain predecessor's successor");
        CheckUncertainPredecessorRecovery(uncertain, successor);
    }

    // The explicit uncertain-predecessor authorization exempts exactly one sent, unresolved predecessor from the cap.
    private static void CheckUncertainPredecessorRecovery(ScheduledJob uncertain, Guid successor)
    {
        var now = DateTimeOffset.UtcNow;
        var authorized = new BuildStageRecovery(Guid.NewGuid(), Guid.NewGuid(), uncertain.Work.Id, uncertain.DispatchId!.Value,
            uncertain.Version, successor, 2, now.AddMinutes(5)) { UncertainPredecessor = true };
        // Registration: the current checkpoint's stage renewal must have fenced the predecessor (named its dispatch).
        bool Registers(BuildStageRecovery recovery, ScheduledJob predecessor, int lastAttempt = 1, Guid? to = null,
            bool notSent = false, int? unsent = null, bool fenced = true) =>
            recovery.Matches(predecessor, to ?? successor, lastAttempt, 1, now, notSent, unsent, fenced);
        Require(Registers(authorized, uncertain),
            "an authorized successor retries a sent, unresolved predecessor once under a one-attempt cap");
        Require(!Registers(authorized with { UncertainPredecessor = false }, uncertain),
            "without the explicit authorization the sent attempt still consumes the cap");
        Require(!Registers(authorized, uncertain, fenced: false),
            "the authorization needs the renewal that fenced the predecessor");
        var settled = uncertain with { State = ScheduledState.Completed, TerminalConfirmed = true };
        var unknownUsage = uncertain with { TerminalConfirmed = true, Reason = SchedulingReason.UnknownConsumption };
        Require(Registers(authorized, settled) && Registers(authorized, unknownUsage) &&
            !Registers(authorized, settled, fenced: false) && !Registers(authorized, unknownUsage, fenced: false),
            "a predecessor that resolved late after the fencing renewal (completed, or awaiting reconciliation of its " +
            "reported usage) may still be retried at its exact version; an unfenced resolved predecessor never is");
        Require(!Registers(authorized, uncertain with { State = ScheduledState.Queued }) &&
            !Registers(authorized, uncertain with { State = ScheduledState.Leased }) &&
            !Registers(authorized, uncertain with { State = ScheduledState.Dispatching }) &&
            !Registers(authorized, uncertain with { State = ScheduledState.Cancelled }),
            "a fenced predecessor must be awaiting reconciliation or completed");
        Require(!Registers(authorized, settled, notSent: true) &&
            !Registers(authorized, uncertain, notSent: true),
            "an attested unsent predecessor is not an uncertain one: the two recoveries never combine");
        Require(!Registers(authorized with { Attempt = 3 }, uncertain, lastAttempt: 2) &&
            !Registers(authorized with { Attempt = 3 }, uncertain),
            "the exemption is one attempt: a successor's own uncertain retry exceeds the cap again");
        Require(Registers(authorized with { Attempt = 3 }, uncertain, lastAttempt: 2, unsent: 1) &&
            !Registers(authorized with { Attempt = 4 }, uncertain, lastAttempt: 3, unsent: 1),
            "earlier attested unsent attempts still count as free; only one sent attempt is exempted");
        Require(!Registers(authorized, uncertain with { Version = uncertain.Version + 1 }) &&
            !Registers(authorized, settled with { Version = uncertain.Version + 1 }) &&
            !Registers(authorized, uncertain with { DispatchId = Guid.NewGuid() }) &&
            !Registers(authorized, uncertain, to: Guid.NewGuid()) &&
            !Registers(authorized with { ExpiresAt = now.AddSeconds(-1) }, uncertain),
            "registration binds the exact predecessor version, dispatch, successor and expiry");
        // After registration: a late outcome of the fenced predecessor (a new version, resolved) does not withdraw the
        // successor, which still needs the fence, the exact dispatch, successor, attempt and an unexpired authorization.
        bool Current(BuildStageRecovery recovery, ScheduledJob predecessor, bool fenced = true, Guid? to = null) =>
            recovery.Matches(predecessor, to ?? successor, 1, 1, now, false, null, fenced, registered: true);
        var late = settled with { Version = uncertain.Version + 2 };
        Require(Current(authorized, uncertain) && Current(authorized, late) &&
            Current(authorized, uncertain with { Version = uncertain.Version + 1 }),
            "a registered successor stays current when its fenced predecessor resolves late or changes version");
        Require(!Current(authorized, late, fenced: false) && !Current(authorized, uncertain, fenced: false) &&
            !Current(authorized, late with { DispatchId = Guid.NewGuid() }) && !Current(authorized, late, to: Guid.NewGuid()) &&
            !Current(authorized with { ExpiresAt = now.AddSeconds(-1) }, late) &&
            !Current(authorized with { Attempt = 3 }, late),
            "a registered successor needs the fence, the exact dispatch, successor, attempt and an unexpired authorization");
        var ordinary = authorized with { UncertainPredecessor = false };
        Require(!ordinary.Matches(settled with { Version = uncertain.Version + 1 }, successor, 1, 1, now, true, 1,
                true, registered: true) &&
            ordinary.Matches(settled, successor, 1, 1, now, true, 1, false, registered: true),
            "an ordinary unsent recovery keeps its exact predecessor version after registration");
        var serialized = System.Text.Json.JsonSerializer.Serialize(authorized);
        Require(serialized.Contains("\"UncertainPredecessor\":true", StringComparison.Ordinal) &&
            !System.Text.Json.JsonSerializer.Serialize(authorized with { UncertainPredecessor = false })
                .Contains("UncertainPredecessor", StringComparison.Ordinal) &&
            System.Text.Json.JsonSerializer.Deserialize<BuildStageRecovery>(serialized) == authorized,
            "the authorization is durable, and an ordinary recovery keeps its earlier serialized form");
        var carry = new BuildStageCarryover(1, "review", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new string('a', 64));
        Require(carry.Valid && carry.Stage == BuildStage.Review && carry.Ordinal == 0 &&
            (carry with { Role = "author-revision" }) is { Valid: true, Stage: BuildStage.AuthorRevision, Ordinal: 1 } &&
            (carry with { Role = "review-revision-2" }) is { Valid: true, Stage: BuildStage.ReviewRevision, Ordinal: 2 } &&
            !(carry with { Role = "review-revision-9" }).Valid &&
            !(carry with { Role = "author" }).Valid && !(carry with { Version = 2 }).Valid &&
            !(carry with { OutputDigest = new string('A', 64) }).Valid && !(carry with { Job = Guid.Empty }).Valid,
            "a carried review or revision names one exact accepted attempt");
    }

    private static void CheckVerificationSlot(BuildExecutionPolicy execution, DateTimeOffset now)
    {
        var run = Guid.NewGuid();
        var workspace = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var task = Guid.NewGuid();
        var repository = Guid.NewGuid();
        var digest = new string('a', 64);
        var profile = new EngineeringProfilePolicy(new(Guid.NewGuid(), digest), repository, "local-directory", digest, digest, null)
            { BuildPolicy = execution };
        var intent = new EngineeringRunIntent(workspace, actor, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
            task, digest, false, run, WorkflowMode.Build, profile, digest);
        var source = new EngineeringSourceBaseline(workspace, run, repository, digest, digest);
        var route = new RouteIdentity("fixture", "fixture-model");
        var binding = new EngineeringIntentExecution(intent, source, route, digest, digest, 0);
        var controls = new EngineeringOperationalControls();
        var localGate = typeof(EngineeringOperationalControls).GetMethod("MayVerifyBuild",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        bool MayVerify(bool independent) => (bool)localGate.Invoke(controls, [route.ProviderId, independent])!;
        controls.DisableProvider(route.ProviderId);
        Require(MayVerify(true) && !MayVerify(false) && !controls.MayDispatch(route.ProviderId),
            "a disabled provider cannot dispatch and does not block independent local verification");
        controls.StopDispatch();
        Require(!MayVerify(true), "the global stop remains effective for local verification");
        var graph = new EngineeringStageGraph(1, false, [.. EngineeringStageGraph.Roles(false).Select(role =>
            new EngineeringStageGrant(role, route.ProviderId, route.Model, ExecutionFunding.Subscription, 0, 16))])
        {
            QualifiedIntentGrant = digest, QualifiedGrantExpiresAt = now.AddMinutes(2),
            ProviderManagedSubscriptionCompute = true, LocalVerificationWithoutInference = true
        };
        var compute = new ResourceKey(ResourceKind.LocalComputeSlots);
        var capacity = new CapacityDefinition(Guid.NewGuid(), CapacityScope.Global, null, compute, 1);
        var work = new ScheduledWork(run, route.ProviderId, task.ToString("D"), null, "build", digest,
            ExecutionFunding.Local, [new(compute, 1)], now);
        var parent = new ScheduledJob(work, ScheduledState.Queued, now, now, 0, 1, Governed: true);
        var verificationInput = new StepInputRequirement("verification", "Fixture verification input", TimeSpan.FromMinutes(1),
            [new(Confluxor.Core.Context.ContextOrigin.Repository, "fixture-build")], [digest]);
        var verificationAuthority = intent.DirectAuthority();
        var inputs = new ScheduledStepInputs(new(1, digest, "build", WorkflowMode.Build,
            [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch, WorkflowBoundary.Retry], [verificationInput]),
            verificationAuthority, "build", [new(verificationAuthority.Scope, verificationInput.Key, digest,
                new(Confluxor.Core.Context.ContextOrigin.Repository, "fixture-build", now, digest))])
            { EngineeringIntent = binding, StageGraph = graph };
        var repositoryScope = ImmutableHashSet.Create(repository.ToString("D"));
        var egress = ImmutableHashSet.Create(route.ProviderId);
        var files = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add("src/example.cs", [1, 2]);
        var checks = ImmutableHashSet.Create("build");
        var tree = new EngineeringBuildJob(run, digest,
            ImmutableDictionary<string, string>.Empty.Add(repository.ToString("D"), digest), files, files, checks, TimeSpan.FromSeconds(5));
        var policy = new GeneratedBuildPolicy(tree, ImmutableHashSet.Create("src/example.cs"));
        var definition = inputs.Definition!;
        var originalStep = new EngineeringWorkflowStep(definition, repositoryScope, [], egress,
            [ToolIsolationGuarantee.BlocksAllToolExecution, ToolIsolationGuarantee.BlocksExternalDataDisclosure,
                ToolIsolationGuarantee.BlocksExternalSideEffects], 16, 0, checks) { StageGraph = graph, AllowedEgress = egress };
        var originalAction = new EngineeringWorkflowAction(WorkflowMode.Build, route.ProviderId, ExecutionMode.PureInference,
            repositoryScope, [], checks, 16, true, false)
            { BuildInputDigest = policy.Digest(), Egress = egress, InferenceFunding = ExecutionFunding.Subscription };
        var admitted = new EngineeringSubmissionPlan(work, originalStep, originalAction, []);
        var readback = StockEngineeringCatalog.ReconstructAdmittedBuildPlan(work, definition, graph, graph.Find("author")!,
            repository, 0, policy, egress, egress);
        Require(readback.ComputePolicyDigest() == admitted.ComputePolicyDigest() &&
            (readback with { Step = readback.Step with { AllowedEgress = [] } }).ComputePolicyDigest() != admitted.ComputePolicyDigest(),
            "reading back a durable Build preserves its exact policy seal and rejects a different egress scope");
        var checkpoint = new ClarificationEvent(Guid.NewGuid(), run, 1, ClarificationEventKind.Registered, now, actor,
            inputs with { EngineeringPolicyDigest = admitted.ComputePolicyDigest() }, []);
        var (author, authored, authorReceipt) = SettledStage("author");
        var (review, reviewed, reviewReceipt) = SettledStage("review");
        var stable = new string('c', 64);
        var rotatingCheckpoint = checkpoint with { Inputs = inputs with { EngineeringIntent = binding with { StableRouteVersion = stable } } };
        var rotatedBinding = reviewed.ProviderDispatch! with
        {
            Qualification = new string('d', 64), StableBuildRoute = stable, PersonalProviderManagedSubscription = true
        };
        var rotatedReview = new EngineeringRunEvidence(review, reviewed with { ProviderDispatch = rotatedBinding }, true, false,
            reviewReceipt.Evidence.EvidenceReference);
        Require(rotatedReview.ConfirmsGeneratedStage(parent, rotatingCheckpoint, "review") &&
            !rotatedReview.ConfirmsGeneratedStage(parent, checkpoint, "review") &&
            !(rotatedReview with { Current = reviewed with
            {
                ProviderDispatch = rotatedBinding with { StableBuildRoute = new string('e', 64) }
            } }).ConfirmsGeneratedStage(parent, rotatingCheckpoint, "review"),
            "a rotated sender epoch needs the exact account-bound route and cannot replace legacy qualification matching");
        var ready = new SchedulingSnapshot([new(capacity, 0, 0)], [parent, author, review], [], [authorReceipt, reviewReceipt])
        {
            Clarifications = [checkpoint, authored, reviewed],
            AcceptedBuildStageJobs = [author.Work.Id, review.Work.Id]
        };
        var unavailable = new SchedulingTransaction(ready with { AcceptedBuildStageJobs = [author.Work.Id] }, now);
        Require(Acquire(unavailable).Reason == SchedulingReason.PolicyDenied, "verification waits for the accepted independent review");
        var available = new SchedulingTransaction(ready, now);
        var verificationLease = Acquire(available).Job;
        Require(verificationLease?.State == ScheduledState.Leased &&
            available.Snapshot.Reservations is [{ AccountId: var account, Held: 1 }] && account == capacity.Id,
            "verification leases only its local slot with no inference accounts configured");
        var completion = new SchedulingMutation.CompleteIntentBuild(verificationLease!, checkpoint.Id,
            "t04-candidate:" + digest, author.DispatchId!.Value, review.DispatchId!.Value, null, true, binding, () => true);
        var completedVerification = completion.Apply(available);
        Require(completedVerification is { Status: SchedulingStatus.Applied, Job.TerminalConfirmed: true } &&
            available.Snapshot.Reservations.All(row => row.Held == 0) &&
            available.Snapshot.Settlements.Any(row => row.Evidence.EvidenceReference == "t04-candidate:" + digest),
            $"successful local verification settles its slot and records the exact candidate ({completedVerification.Status}/{completedVerification.Reason})");
        var failed = new SchedulingTransaction(ready, now);
        var failedResult = (completion with { Job = Acquire(failed).Job!, Passed = false }).Apply(failed);
        Require(failedResult is { Status: SchedulingStatus.Denied, Reason: SchedulingReason.WorkUnavailable, Job.TerminalConfirmed: true } &&
            failed.Snapshot.Settlements.Any(row => row.Evidence.EvidenceReference == "v02-verification-failed:" + digest),
            "a definite verification failure stays distinct from an accepted candidate");
        // With a sealed round and a verification claim left, the same failure returns the run to its author.
        var claims = ready with { Jobs = [parent with { Work = work with { MaximumClaims = execution.MaximumVerificationClaims() } }, author, review] };
        var failure = new BuildVerificationFailure(0, digest, author.DispatchId.Value, review.DispatchId.Value, "check build: Failed (exit 1)\n");
        var returned = new SchedulingTransaction(claims, now);
        var returnedResult = (completion with { Job = Acquire(returned).Job!, Passed = false, RevisionRequest = failure }).Apply(returned);
        Require(returnedResult is { Status: SchedulingStatus.Applied, Job: { State: ScheduledState.Queued, TerminalConfirmed: false,
                Lease: null, DispatchId: null, Reason: SchedulingReason.None } } &&
            returned.Snapshot.Reservations.All(row => row.Held == 0) && returned.Snapshot.Accounts.All(row => row.Reserved == 0) &&
            returned.Snapshot.Settlements.Length == ready.Settlements.Length,
            "failed checks with a round left release the local slot and record no candidate");
        var lastClaim = claims with { Jobs = [parent with { Work = work with { MaximumClaims = 1 } }, author, review] };
        foreach (var (invalid, passed, snapshot) in new[]
                 {
                     (failure, true, claims), (failure with { Ordinal = 1 }, false, claims),
                     (failure with { AuthorDispatch = Guid.NewGuid() }, false, claims),
                     (failure with { ReviewDispatch = Guid.NewGuid() }, false, claims), (failure with { Report = "" }, false, claims),
                     (failure, false, lastClaim)
                 })
        {
            var refused = new SchedulingTransaction(snapshot, now);
            var lease = Acquire(refused).Job!;
            Require((completion with { Job = lease, Passed = passed, RevisionRequest = invalid }).Apply(refused) is
                    { Status: SchedulingStatus.Denied } && refused.Snapshot.Jobs.Single(job => job.Work.Id == run).State == ScheduledState.Leased,
                "a failure of another round, dispatch or claim budget never returns the run");
        }
        var busyJob = work with { Id = Guid.NewGuid(), WorkReference = "other-verification" };
        var busyLease = new LeaseIdentity(busyJob.Id, "other", Guid.NewGuid(), 1);
        var competing = new SchedulingTransaction(ready with
        {
            Accounts = [new(capacity, 0, 1)],
            Jobs = [.. ready.Jobs, new(busyJob, ScheduledState.Leased, now, now, 1, 2, busyLease, now.AddMinutes(1))],
            Reservations = [new(busyJob.Id, 1, capacity.Id, 1, 1, null)]
        }, now);
        Require(Acquire(competing) is { Status: SchedulingStatus.Deferred, Reason: SchedulingReason.CapacityExhausted,
            RefusedResource.Kind: ResourceKind.LocalComputeSlots }, "occupied verification slots defer another verifier");

        SchedulingResult Acquire(SchedulingTransaction tx)
        {
            var command = new SchedulingMutation.Acquire(run, "verification", Guid.NewGuid(), TimeSpan.FromMinutes(1));
            typeof(SchedulingMutation.Acquire).GetProperty(nameof(SchedulingMutation.Acquire.EngineeringIntent))!
                .SetValue(command, binding);
            return command.Apply(tx);
        }

        (ScheduledJob Job, ClarificationEvent Event, RecordedSettlement Receipt) SettledStage(string role)
        {
            var id = Guid.NewGuid();
            var dispatch = Guid.NewGuid();
            var stage = work with { Id = id, WorkReference = $"v02-stage:{run:N}:{checkpoint.Id:N}:{role}:{digest}",
                Funding = ExecutionFunding.Subscription, Resources = [new(new(ResourceKind.OutputTokens), 16)] };
            var lease = new LeaseIdentity(id, role, Guid.NewGuid(), 1);
            var stageInputs = new ScheduledStepInputs(new(1, EngineeringStageGraph.QualifiedStageRevision(digest, id, role),
                role, WorkflowMode.Analyze, [], []), intent.DirectAuthority(), role, [])
            {
                BuildAttempt = BuildStageAttempt.First(run, role, digest), EngineeringPolicyDigest = digest,
                ContextReceipt = new(1, source.Digest, digest, route.Model, route.ProviderId, role, new(1024, 1024, 16, 1), [], digest)
            };
            var job = new ScheduledJob(stage, ScheduledState.Completed, now, null, 1, 3, lease, now.AddMinutes(1),
                dispatch, TerminalConfirmed: true, Governed: true);
            var recorded = new ClarificationEvent(Guid.NewGuid(), id, 2, ClarificationEventKind.Dispatched, now, actor, stageInputs, [])
                { ProviderDispatch = new(workspace, actor, id, dispatch, 1, route.ProviderId, route.Model,
                    ExecutionFunding.Subscription, digest, null, digest, digest) };
            return (job, recorded, new(new(Guid.NewGuid(), id, true, [], $"execution:{dispatch:N}"), now));
        }
    }

    [UnsupportedOSPlatform("windows")]
    private static void CheckConfiguredPolicy(BuildExecutionPolicy execution)
    {
        var directory = Path.Combine(Environment.CurrentDirectory, "diagnostics", "v02", $"build-policy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var workspace = Guid.NewGuid();
            var project = Guid.NewGuid();
            var actor = Guid.NewGuid();
            var id = Guid.NewGuid();
            var profile = new JsonObject
            {
                ["id"] = id.ToString(), ["workspace"] = workspace.ToString(), ["project"] = project.ToString(),
                ["repository"] = Guid.NewGuid().ToString(), ["sourceKind"] = "local-directory",
                ["sourcePolicy"] = new string('b', 64), ["executionPolicy"] = new string('c', 64),
                ["principals"] = new JsonArray(actor.ToString())
            };
            var pin = new JsonObject { ["version"] = 1, ["policies"] = new JsonArray(profile) };
            var path = Path.Combine(directory, "profiles.json");
            var legacy = Load();
            profile["buildPolicy"] = JsonNode.Parse(execution.CanonicalBytes());
            var configured = Load();
            Require(legacy.BuildPolicy is null && configured.BuildPolicy == execution && configured.Binding != legacy.Binding,
                "versioned Build configuration is bound to the operator profile digest");
            profile["buildPolicy"]!["maximumOutputTokensPerAttempt"] = int.MaxValue;
            try { Load(); }
            catch (InvalidDataException) { return; }
            Require(false, "profile loading must reject an unsupported operational ceiling");

            EngineeringProfilePolicy Load()
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(pin.ToJsonString());
                File.WriteAllBytes(path, bytes);
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                return EngineeringProfilePolicies.Load(path, Convert.ToHexStringLower(SHA256.HashData(bytes)))
                    .ResolvePolicy(workspace, project, actor, id) ?? throw new InvalidOperationException("Fixture profile unavailable.");
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void CheckUncertainOccupancy(DateTimeOffset now)
    {
        var run = Guid.NewGuid();
        var task = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var occupancy = new ResourceKey(ResourceKind.ConcurrentExecutions);
        var metered = new ResourceKey(ResourceKind.MonetarySpend, "USD");
        var slot = new CapacityDefinition(Guid.NewGuid(), CapacityScope.Global, null, occupancy, 1);
        var ceiling = new CapacityDefinition(Guid.NewGuid(), CapacityScope.Global, null, metered, 10);
        var digest = new string('a', 64);
        var reference = $"v02-stage:{run:N}:{Guid.NewGuid():N}:review:{digest}";
        var work = new ScheduledWork(jobId, "fixture", task.ToString("D"), null, reference, "revision",
            ExecutionFunding.MeteredMonetary, [new(occupancy, 1), new(metered, 3)], now);
        var lease = new LeaseIdentity(work.Id, "worker", Guid.NewGuid(), 1);
        var job = new ScheduledJob(work, ScheduledState.Dispatching, now, null, 1, 2, lease, now.AddSeconds(30),
            Guid.NewGuid(), Governed: true);
        var inputs = new ScheduledStepInputs(null, new(new(Guid.NewGuid().ToString("D"), task.ToString("D"), "revision"),
            actor, actor, []), work.Id.ToString("N"), []);
        var initial = new SchedulingSnapshot([new(slot, 0, 1), new(ceiling, 0, 3)], [job],
            [new(work.Id, 1, slot.Id, 1, 1, null), new(work.Id, 1, ceiling.Id, 3, 3, null)], []);
        SchedulingSnapshot WithAttempt(BuildStageAttempt? attempt) => initial with
        {
            Clarifications = [new(Guid.NewGuid(), jobId, 1, ClarificationEventKind.Registered, now, actor,
                inputs with { BuildAttempt = attempt }, [])]
        };
        var uncertain = new SettlementEvidence(Guid.NewGuid(), jobId, false, [], "fixture-uncertain");
        var attempt = BuildStageAttempt.First(run, "review", digest)!;
        var zeroUsage = typeof(ScheduledExecution).GetMethod("CanSettleWithoutProviderReceipt",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        bool ZeroUsageProven(BuildStageAttempt? stage, ExecutionFunding funding, int localStarts) =>
            (bool)zeroUsage.Invoke(null, [stage, funding, localStarts])!;
        Require(!ZeroUsageProven(attempt, ExecutionFunding.Subscription, 0) &&
            !ZeroUsageProven(attempt, ExecutionFunding.MeteredMonetary, 0) &&
            !ZeroUsageProven(attempt, ExecutionFunding.PrepaidMonetaryCredit, 0) &&
            ZeroUsageProven(attempt, ExecutionFunding.Local, 0) &&
            ZeroUsageProven(null, ExecutionFunding.Subscription, 0) &&
            !ZeroUsageProven(attempt, ExecutionFunding.Local, 1),
            "zero Worker acknowledgements cannot establish zero use for a durable remote Build attempt");
        var modern = new SchedulingTransaction(WithAttempt(attempt), now);
        Require(modern.Settle(lease, uncertain).Job?.State == ScheduledState.ReconciliationRequired, "unknown review stays unsettled");
        Require(modern.Snapshot.Reservations.Single(row => row.AccountId == slot.Id).Held == 0 &&
            modern.Snapshot.Reservations.Single(row => row.AccountId == ceiling.Id) is { Held: 3, Actual: null },
            "uncertainty releases only local occupancy");
        var terminal = new SettlementEvidence(Guid.NewGuid(), jobId, true, [new(metered, 2)], "fixture-isolated-provider-receipt");
        Require(modern.Reconcile(terminal).Job?.State == ScheduledState.Completed &&
            modern.Reconcile(terminal).Status == SchedulingStatus.AlreadyApplied &&
            modern.Snapshot.Accounts.Single(account => account.Definition.Id == ceiling.Id) is { Consumed: 2, Reserved: 0 },
            "an exact late receipt settles metered consumption once");

        var legacy = new SchedulingTransaction(WithAttempt(null), now.AddSeconds(31));
        Require(legacy.Recover() == 1 && legacy.Snapshot.Reservations.All(row => row.Held == row.Reserved && row.Actual is null),
            "legacy recovery preserves historical holds");
        var expired = new SchedulingTransaction(WithAttempt(attempt), now.AddSeconds(31));
        Require(expired.Recover() == 1 && expired.Snapshot.Reservations.Single(row => row.AccountId == slot.Id).Held == 0 &&
            expired.Snapshot.Reservations.Single(row => row.AccountId == ceiling.Id) is { Held: 3, Actual: null },
            "lease expiry preserves consumption and releases occupancy for a recorded new attempt");
        var mismatched = new SchedulingTransaction(WithAttempt(attempt with { InputDigest = new string('b', 64) }),
            now.AddSeconds(31));
        Require(mismatched.Recover() == 1 && mismatched.Snapshot.Reservations.All(row => row.Held == row.Reserved),
            "a mismatched attempt cannot release occupancy");

        var tokens = new ResourceKey(ResourceKind.OutputTokens);
        var tokenCeiling = ceiling with { Resource = tokens };
        var scope = WithAttempt(attempt);
        var committed = new ProviderDispatchBinding(Guid.Parse(inputs.Authority.Scope.Workspace), actor, jobId, job.DispatchId!.Value,
            lease.Epoch, work.ProviderId, "fixture-model", ExecutionFunding.Subscription, digest, null, work.WorkVersion,
            SchedulingTransaction.ComputeReservationDigest([(slot.Id, occupancy, 1), (tokenCeiling.Id, tokens, 3)]))
            { PersonalProviderManagedSubscription = true };
        var subscription = WithAttempt(attempt) with
        {
            Accounts = [new(slot, 0, 1), new(tokenCeiling, 0, 3)],
            Jobs = [job with { Work = work with { Funding = ExecutionFunding.Subscription,
                Resources = [new(occupancy, 1), new(tokens, 3)] } }],
            Clarifications = [.. scope.Clarifications, new(Guid.NewGuid(), jobId, job.Version, ClarificationEventKind.Dispatched,
                now, actor, inputs with { BuildAttempt = attempt }, []) { ProviderDispatch = committed, RetainsEngineeringOutput = true }]
        };
        var assumed = new SchedulingTransaction(subscription, now.AddSeconds(31));
        Require(assumed.Recover() == 1 && assumed.Snapshot.Reservations.Single(row => row.AccountId == slot.Id).Held == 0 &&
            assumed.Snapshot.Reservations.Single(row => row.AccountId == ceiling.Id) is
                { Held: 0, Actual: null, SettlementBasis: BuildSettlementBasis.AssumedCeiling } &&
            assumed.Snapshot.Accounts.Single(account => account.Definition.Id == ceiling.Id) is
                { Consumed: 0, Reserved: 0, AssumedCeilingExposure: 3, EffectiveCommitted: 3 },
            "uncertain subscription tokens move into assumed exposure without reporting usage");
        var reopened = new SchedulingTransaction(assumed.Snapshot, now.AddSeconds(32));
        var reported = terminal with { Observations = [new(tokens, 2)] };
        Require(reopened.Reconcile(reported).Job?.State == ScheduledState.Completed &&
            reopened.Reconcile(reported).Status == SchedulingStatus.AlreadyApplied &&
            reopened.Snapshot.Accounts.Single(account => account.Definition.Id == ceiling.Id) is
                { Consumed: 2, Reserved: 0, AssumedCeilingExposure: 0, EffectiveCommitted: 2 },
            "late reported usage replaces assumed exposure once");

        var recovered = new AuthoritativeProviderOutcome(committed, committed.Dispatch, ProviderTerminalOutcome.Succeeded,
            [new(tokens, 2)]) { RetainedEngineeringOutputVerified = true };
        var constructor = typeof(SchedulingMutation.RecordProviderOutcome).GetConstructors(
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Single(candidate => candidate.GetParameters()[0].ParameterType == typeof(AuthoritativeProviderOutcome));
        SchedulingResult Record(SchedulingTransaction transaction, AuthoritativeProviderOutcome received) =>
            ((SchedulingMutation.RecordProviderOutcome)constructor.Invoke([received])).Apply(transaction);
        var verification = typeof(DurableScheduling).GetMethod("ValidProviderObservation",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        Require((bool)verification.Invoke(null, [committed, recovered])!, "an exact personal subscription receipt can attest retained output");
        var reconciliation = new SchedulingTransaction(assumed.Snapshot, now.AddSeconds(32));
        Require(Record(reconciliation, recovered with { Dispatch = committed with { LeaseEpoch = 2 } }).Status == SchedulingStatus.Conflict &&
            Record(reconciliation, recovered).Job?.State == ScheduledState.Completed &&
            Record(reconciliation, recovered).Status == SchedulingStatus.AlreadyApplied &&
            reconciliation.Snapshot.Accounts.Single(account => account.Definition.Id == ceiling.Id) is
                { Consumed: 2, Reserved: 0, AssumedCeilingExposure: 0, EffectiveCommitted: 2 },
            "the trusted personal subscription journal settles only the original attempt and replaces assumed tokens once");
        var outputLimited = recovered with
        {
            Outcome = ProviderTerminalOutcome.Failed, RetainedEngineeringOutputVerified = false, OutputLimitExceeded = true
        };
        var exhausted = new SchedulingTransaction(assumed.Snapshot, now.AddSeconds(32));
        Require((bool)verification.Invoke(null, [committed, outputLimited])! &&
            Record(exhausted, outputLimited).Job is { TerminalConfirmed: true } &&
            exhausted.Snapshot.Settlements.Any(row => row.Evidence.EvidenceReference.StartsWith("build-output-limit:", StringComparison.Ordinal)),
            "terminal output-limit evidence settles reported usage and retains the exact refusal for restart");

        var notSent = new AuthoritativeProviderOutcome(committed, committed.Dispatch, ProviderTerminalOutcome.Failed, [])
            { SenderAttestedNotSent = true };
        var proven = new SchedulingTransaction(assumed.Snapshot, now.AddSeconds(32));
        Require(!(bool)verification.Invoke(null, [committed, notSent with { Observations = [new(tokens, 0)] }])! &&
            Record(proven, notSent with { Dispatch = committed with { LeaseEpoch = 2 } }).Status == SchedulingStatus.Conflict &&
            Record(proven, notSent).Job is { State: ScheduledState.Completed, TerminalConfirmed: true } &&
            Record(proven, notSent).Status == SchedulingStatus.AlreadyApplied &&
            Record(proven, recovered).Status == SchedulingStatus.Conflict &&
            proven.Snapshot.Reservations.Single(row => row.AccountId == ceiling.Id) is { Actual: 0, Held: 0 } &&
            proven.Snapshot.Settlements.Any(row => row.Evidence.EvidenceReference == $"build-not-sent:{committed.Dispatch:N}"),
            "only exact replayable sender non-send evidence replaces assumed exposure without accepting a result");
        var historical = new SchedulingTransaction(assumed.Snapshot with
        {
            Clarifications = [.. assumed.Snapshot.Clarifications.Select(item => item with { Inputs = item.Inputs with { BuildAttempt = null } })]
        }, now.AddSeconds(32));
        Require(Record(historical, notSent).Status == SchedulingStatus.Conflict &&
            historical.Snapshot.Reservations.Single(row => row.AccountId == ceiling.Id) is
                { Actual: null, SettlementBasis: BuildSettlementBasis.AssumedCeiling },
            "sender non-send disposition cannot alter an untyped historical attempt");
    }

    private static void Require(bool valid, string check)
    {
        if (!valid) throw new InvalidOperationException($"Build lifecycle check failed: {check}.");
    }
}
