using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;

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
        if (!OperatingSystem.IsWindows()) CheckConfiguredPolicy(policy);
        var now = DateTimeOffset.UnixEpoch.AddYears(1);
        var end = now.AddHours(1);
        var deadlines = BuildAttemptDeadlines.Create(limits, now, now.AddSeconds(3), end);
        Require(deadlines?.FinishBy == now.AddSeconds(243) && deadlines.Value.GrantExpiresAt == now.AddSeconds(253),
            "derived execution and settlement deadlines");
        Require(BuildAttemptDeadlines.Create(limits, now, now.AddSeconds(60), end) is null, "exclusive lease start boundary");
        Require(BuildAttemptDeadlines.Create(limits, now, now, now.AddSeconds(239)) is null, "insufficient run horizon");
        Require(policy.SourceCaptureBudget(now, now.AddSeconds(59)) == TimeSpan.FromSeconds(240) &&
            policy.SourceCaptureBudget(now, now.AddSeconds(60)) == TimeSpan.Zero &&
            policy.SourceCaptureCloseBy(now) == now.AddSeconds(600), "source capture uses the persisted stage and run horizons");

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
        CheckUncertainOccupancy(now);
        Console.WriteLine("PASS Build lifecycle policy and transitions");

        void Advance(BuildRunEventKind kind, BuildRunState expected, BuildStage stage, BuildReasonCode reason = BuildReasonCode.None)
        {
            run = BuildRunMachine.Next(run, new(kind, run.Stage, reason), policy, now, end)
                ?? throw new InvalidOperationException($"Missing transition for {kind}.");
            Require(run.State == expected && run.Stage == stage, $"{kind} reaches {expected}/{stage}");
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
        var subscription = WithAttempt(attempt) with
        {
            Accounts = [new(slot, 0, 1), new(tokenCeiling, 0, 3)],
            Jobs = [job with { Work = work with { Funding = ExecutionFunding.Subscription,
                Resources = [new(occupancy, 1), new(tokens, 3)] } }]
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
    }

    private static void Require(bool valid, string check)
    {
        if (!valid) throw new InvalidOperationException($"Build lifecycle check failed: {check}.");
    }
}
