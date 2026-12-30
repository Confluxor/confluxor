using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;
using Confluxor.Worker.Workflows;

// A Build that another worker already continues, or that waits for the checks of another Build, is in progress and never refused.
if (OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("Private candidate storage and the contained check lock require a POSIX host.");
    return 77;
}
var count = 0;
var root = Directory.CreateTempSubdirectory("confluxor-busy-").FullName;
if (OperatingSystem.IsMacOS() && root.StartsWith("/var/", StringComparison.Ordinal)) root = "/private" + root;
try
{
    await ConcurrentContinuations();
    await ContainedChecks();
    await SingleAuthorBuilds();
    await StockContainedCheck();
    await ScheduledBuild();
}
finally { Directory.Delete(root, recursive: true); }
Console.WriteLine($"V08 busy Build worker: {count} passed, 0 failed, 0 skipped.");
return 0;

async Task ConcurrentContinuations()
{
    var build = await SourceBuild.CreateAsync(root);
    using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));

    // The background worker runs the final check of this Build while the user's own request arrives.
    var run = await build.SubmitAsync();
    var held = build.Verifier.HoldCall(2);
    var background = build.ContinueAsync(run, limit.Token);
    if (await Task.WhenAny(held.Started.Task, background) == background)
        throw new InvalidOperationException("The Build ended before its final check: " + await background);
    var request = await build.ContinueAsync(run, limit.Token);
    Check(request is { Status: SchedulingStatus.Deferred, Job: { State: ScheduledState.Leased } leased } && leased.Work.Id == run,
        "a Build that another worker is checking is in progress for a second request");
    held.Release.SetResult();
    Check((await background).Job?.State == ScheduledState.Completed && build.Job(run).Claims == 1 && build.Stages(run).Length == 2 &&
        (await build.ContinueAsync(run, limit.Token)).Status == SchedulingStatus.AlreadyApplied,
        "the second request added no claim or stage, and the Build finished once");

    // Another worker claims the author stage after this worker read it as queued.
    run = await build.SubmitAsync();
    ScheduledJob? stolen = null;
    var raced = await build.ContinueAsync(run, limit.Token, () =>
    {
        if (stolen is null && !build.Store.InTransition && build.Stages(run).SingleOrDefault(job => job.State == ScheduledState.Queued) is { } author)
            stolen = new DurableScheduling(build.Store).AcquireAsync(author.Work.Id, "another-worker", Guid.NewGuid(),
                TimeSpan.FromMinutes(1)).GetAwaiter().GetResult().Job;
        return true;
    });
    Check(stolen?.State == ScheduledState.Leased && raced is { Status: SchedulingStatus.Deferred, Job: { State: ScheduledState.Queued } parent } &&
        parent.Work.Id == run && build.Stages(run).Single() is { Claims: 1, DispatchId: null },
        "a stage that another worker claims first leaves the Build in progress");

    // The checks of a different Build are running.
    run = await build.SubmitAsync();
    build.Verifier.OtherBuildIsChecking = true;
    var waiting = await build.ContinueAsync(run, limit.Token);
    Check(waiting is { Status: SchedulingStatus.Deferred, Job.State: ScheduledState.Queued } && build.Job(run) is
        { State: ScheduledState.Queued, Claims: 0 } && !build.Store.Snapshot.Reservations.Any(row => row.JobId == run && row.Held != 0),
        "a Build that waits for the checks of another Build keeps its claims and holds nothing");
    build.Verifier.OtherBuildIsChecking = false;
    Check((await build.ContinueAsync(run, limit.Token)).Job?.State == ScheduledState.Completed && build.Job(run).Claims == 1 &&
        build.Stages(run) is { Length: 2 } stages && stages.All(stage => stage.Claims == 1),
        "the waiting Build then finishes with its first claim and without repeating a stage");
    Check(build.Verifier is { Reservations: 2, UsedReservations: 2, ReleasedReservations: 2 },
        "each finished Build ran its final check under one reservation and released it");

    // Repeating the submission or the request while the Build waits must not repeat any work.
    run = await build.SubmitAsync();
    build.Verifier.OtherBuildIsChecking = true;
    await build.ContinueAsync(run, limit.Token);
    var before = build.Store.Snapshot;
    var repeats = new[] { await build.ContinueAsync(run, limit.Token), await build.ContinueAsync(run, limit.Token) };
    Check(await build.RepeatSubmissionAsync(run) is { Status: SchedulingStatus.AlreadyApplied, Job: { State: ScheduledState.Queued } again } &&
        again.Work.Id == run && repeats.All(result => result is { Status: SchedulingStatus.Deferred, Job.State: ScheduledState.Queued }) &&
        build.Store.Snapshot is var after && after.Jobs.SequenceEqual(before.Jobs) && after.Accounts.SequenceEqual(before.Accounts) &&
        after.Settlements.Length == before.Settlements.Length,
        "repeated submissions of a waiting Build add no Build, stage, claim or charge");

    // The Worker restarts while the Build waits. Nobody asks for the Build again.
    build.Restart();
    await build.WorkerTurnsAsync(run);
    var stillWaiting = build.Job(run) is { State: ScheduledState.Queued, Claims: 0 };
    build.Verifier.OtherBuildIsChecking = false;
    await build.WorkerTurnsAsync(run);
    Check(stillWaiting && build.Job(run) is { State: ScheduledState.Completed, Claims: 1 } && build.Stages(run).Length == 2,
        "a waiting Build survives a restart and the background worker finishes it without another request");

    run = await build.SubmitAsync();
    build.Verifier.OtherBuildIsChecking = true;
    await build.ContinueAsync(run, limit.Token);
    var stranger = await build.CancelAsync(run, Guid.NewGuid());
    var cancelled = await build.CancelAsync(run);
    build.Verifier.OtherBuildIsChecking = false;
    var checks = build.Verifier.Calls;
    await build.WorkerTurnsAsync(run);
    Check(stranger.Status == SchedulingStatus.NotFound && cancelled is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Cancelled } &&
        (await build.ContinueAsync(run, limit.Token)).Status == SchedulingStatus.Denied && build.Verifier.Calls == checks &&
        build.Job(run) is { State: ScheduledState.Cancelled, Claims: 0 },
        "a waiting Build can be cancelled by its requester only, and is not checked afterwards");

    // Another worker claims or finishes this Build while the request already works from an earlier read. The points are
    // spread over the time before the request claims the Build itself.
    foreach (var finishes in new[] { false, true })
    {
        var points = 0;
        for (var point = 2; ; point += 3)
        {
            var questions = 0;
            bool? tookOver = null;
            await WaitingBuildAsync();
            var answer = await build.ContinueAsync(run, limit.Token, () =>
            {
                if (++questions < point || tookOver.HasValue || build.Store.InTransition) return true;
                tookOver = (finishes ? build.ContinueAsync(run, limit.Token) : new DurableScheduling(build.Store).AcquireAsync(run,
                    "another-worker", Guid.NewGuid(), TimeSpan.FromMinutes(1))).GetAwaiter().GetResult().Status == SchedulingStatus.Applied;
                return true;
            });
            if (tookOver != true) break;
            points++;
            if (!(finishes ? answer is { Status: SchedulingStatus.AlreadyApplied, Job.State: ScheduledState.Completed }
                : answer is { Status: SchedulingStatus.Deferred, Job.State: ScheduledState.Leased }) || build.Job(run).Claims != 1)
                throw new InvalidOperationException($"Point {point}: {answer.Status}/{answer.Reason}/{answer.Job?.State}.");
        }
        Check(points >= 3, finishes ? "a request that read the Build before another worker finished it reports the result"
            : "a request that read the Build before another worker claimed it reports work in progress");
    }

    async Task WaitingBuildAsync()
    {
        run = await build.SubmitAsync();
        build.Verifier.OtherBuildIsChecking = true;
        await build.ContinueAsync(run, limit.Token);
        build.Verifier.OtherBuildIsChecking = false;
    }

    // The final answer stays a refusal once the checks of a Build really failed.
    run = await build.SubmitAsync();
    build.Verifier.Fails = true;
    var failed = await build.ContinueAsync(run, limit.Token);
    var repeated = await build.ContinueAsync(run, limit.Token);
    Check(failed.Status == SchedulingStatus.Denied && repeated.Status == SchedulingStatus.Denied && build.Job(run) is
        { State: ScheduledState.Completed, Reason: SchedulingReason.WorkUnavailable }, "a Build whose checks failed is still refused");
}

async Task ContainedChecks()
{
    var engine = new SyntheticEngine(Directory.CreateDirectory(Path.Combine(root, "contained"), SyntheticEngine.Private).FullName);
    EngineeringBuildJob Job(IDisposable? reservation = null)
    {
        var tree = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add("fixture.txt", [1]);
        return new(Guid.NewGuid(), "fixture", ImmutableDictionary<string, string>.Empty.Add("fixture", new string('b', 40)),
            tree, tree, ["check"], TimeSpan.FromSeconds(10)) { CheckReservation = reservation };
    }
    static bool Passed(ImmutableArray<EngineeringCheckEvidence> evidence) =>
        evidence is [{ Outcome: EngineeringCheckOutcome.Passed }];
    using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
    Func<CancellationToken, Task<bool>> current = _ => Task.FromResult(true);

    // Each worker request creates or shares a backend for the same ownership directory.
    var (first, second) = (engine.Backend(), engine.Backend());
    engine.Hold = true;
    var reservation = first.TryReserveCheck();
    var running = first.ExecuteAsync(Job(reservation), current, limit.Token);
    await engine.WaitForStartAsync(1, limit.Token);
    Check(await second.ReadyForBuildAsync(limit.Token), "a running check does not make the engine unavailable for another Build");
    Check(second.TryReserveCheck() is null, "only one Build at a time can reserve the contained checks");
    Check((await second.ExecuteAsync(Job(), current, limit.Token)).IsEmpty &&
        engine.Calls.SequenceEqual(["create", "running"]),
        "a check without the reservation starts nothing beside a running check");
    engine.Hold = false;
    Check(Passed(await running) && second.TryReserveCheck() is null, "the reserved check passes and its caller still holds the reservation");
    reservation!.Dispose();
    var refused = await second.ExecuteAsync(Job(reservation), current, limit.Token);
    using (var next = second.TryReserveCheck())
        Check(refused.IsEmpty && next is not null && Passed(await second.ExecuteAsync(Job(next), current, limit.Token)),
            "a released reservation is not reused and the next Build can reserve and pass");

    // Asking whether the engine is ready must not stop a check that starts at the same moment.
    using (var other = first.TryReserveCheck())
    {
        var questions = Task.Run(async () => { for (var i = 0; i < 5; i++) if (!await second.ReadyForBuildAsync(limit.Token)) return false; return true; });
        Check(other is not null && Passed(await first.ExecuteAsync(Job(other), current, limit.Token)) && await questions,
            "readiness questions do not disturb a starting check");
    }

    var open = Directory.CreateDirectory(Path.Combine(engine.Folder, "shared")).FullName;
    File.SetUnixFileMode(open, SyntheticEngine.Private | UnixFileMode.GroupWrite);
    var unusable = engine.Backend(open);
    using (var none = unusable.TryReserveCheck())
        Check(!await unusable.ReadyForBuildAsync(limit.Token) && none is not null &&
            (await unusable.ExecuteAsync(Job(none), current, limit.Token)).IsEmpty,
            "an ownership directory that others can write to is unavailable, not busy");
}

// A single author settles before the checks, so no queued job is left while its Build waits.
async Task SingleAuthorBuilds()
{
    using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
    static bool Waits(SchedulingResult result) => result is { Status: SchedulingStatus.Deferred, Reason: SchedulingReason.CapacityExhausted } &&
        EngineeringWorkflowApi.ReplyState(result) == "Queued";
    foreach (var version in new[] { 1, 2 })
    {
        var build = new SingleAuthorBuild(Path.Combine(root, "single-" + version), version);
        var run = await build.CaptureAsync();
        using (build.Engine.Backend().TryReserveCheck())
        {
            var accepted = await build.ExecuteAsync(run, limit.Token);
            await build.WorkerTurnAsync();
            Check(Waits(accepted) && build.Job(run.Intent) is { State: ScheduledState.Completed, Claims: 1 } && build.Engine.Started == 0 &&
                await build.ReadOutcomeAsync(run.Intent) is null,
                $"a version {version} Build without stages is accepted and waits for the checks of another Build");
        }
        var settled = build.Job(run.Intent);
        await build.WorkerTurnAsync();
        Check(await build.ReadOutcomeAsync(run.Intent) is { } outcome && outcome.AuthorDispatch == settled.DispatchId &&
            outcome.Checks is [{ Outcome: EngineeringCheckOutcome.Passed }] && build.Job(run.Intent) == settled && build.Engine.Started == 1,
            $"the background worker finishes the waiting version {version} Build without another request");
        await build.WorkerTurnAsync(600);
        Check((await build.ExecuteAsync(run, limit.Token)).Status == SchedulingStatus.AlreadyApplied && build.Engine.Started == 1 &&
            !build.Store.Outstanding(run.Intent.Run), $"the finished version {version} Build is reported and not checked again");
    }

    var single = new SingleAuthorBuild(Path.Combine(root, "single"), 1);
    var direct = await single.CaptureAsync();
    Check(await single.ExecuteAsync(direct, limit.Token) is { Status: SchedulingStatus.Applied, Job: null } && single.Engine.Started == 1 &&
        !single.Store.Outstanding(direct.Intent.Run) && (await single.CancelAsync(direct.Intent)).Status == SchedulingStatus.Conflict,
        "without another Build, the request itself still returns the outcome, which cannot be cancelled afterwards");

    // Repeated submissions and requests.
    var waiting = await single.CaptureAsync();
    var other = single.Engine.Backend().TryReserveCheck();
    await single.ExecuteAsync(waiting, limit.Token);
    var before = single.Store.Snapshot;
    var repeats = new[] { await single.ExecuteAsync(waiting, limit.Token), await single.ExecuteAsync(waiting, limit.Token) };
    Check(repeats.All(Waits) && single.Store.Snapshot is var after && after.Jobs.SequenceEqual(before.Jobs) &&
        after.Accounts.SequenceEqual(before.Accounts) && after.Settlements.SequenceEqual(before.Settlements),
        "repeated requests for a waiting single-author Build add no Build, dispatch or charge");

    // Restart while waiting.
    single.Restart();
    await single.WorkerTurnAsync();
    var stillWaiting = single.Engine.Started == 1 && single.Store.Outstanding(waiting.Intent.Run);
    other!.Dispose();
    await single.WorkerTurnAsync();
    Check(stillWaiting && await single.ReadOutcomeAsync(waiting.Intent) is not null && single.Engine.Started == 2,
        "a waiting single-author Build survives a restart");

    // The Worker stops during the check itself, and a second request sees that check as running.
    var interrupted = await single.CaptureAsync();
    single.Engine.Hold = true;
    using (var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token))
    {
        var request = single.ExecuteAsync(interrupted, stop.Token);
        await single.Engine.WaitForStartAsync(3, limit.Token);
        var second = await single.ExecuteAsync(interrupted, limit.Token);
        Check(second.Status == SchedulingStatus.Deferred && EngineeringWorkflowApi.ReplyState(second) == "Verifying" &&
            (await single.CancelAsync(interrupted.Intent)).Status == SchedulingStatus.Conflict,
            "a request during the check itself is told that the check is running");
        stop.Cancel();
        try { await request; } catch (OperationCanceledException) { }
    }
    single.Engine.Hold = false;
    single.Restart();
    await single.WorkerTurnAsync();
    var early = await single.ReadOutcomeAsync(interrupted.Intent);
    await single.WorkerTurnAsync(180);
    Check(early is null && await single.ReadOutcomeAsync(interrupted.Intent) is not null && single.Job(interrupted.Intent).Claims == 1,
        "a check that a stopping Worker interrupted is repeated after the restart, without a new dispatch");

    // Cancellation.
    var unwanted = await single.CaptureAsync();
    var started = single.Engine.Started;
    SchedulingResult stranger, cancelled, again;
    using (single.Engine.Backend().TryReserveCheck())
    {
        await single.ExecuteAsync(unwanted, limit.Token);
        // A Build policy that changes meanwhile must not leave a Build that can neither continue nor be cancelled.
        File.Move(single.PolicyFile, single.PolicyFile + ".withdrawn");
        stranger = await single.CancelAsync(unwanted.Intent, Guid.NewGuid());
        cancelled = await single.CancelAsync(unwanted.Intent);
        again = await single.CancelAsync(unwanted.Intent);
        File.Move(single.PolicyFile + ".withdrawn", single.PolicyFile);
    }
    Check(stranger.Status == SchedulingStatus.NotFound && cancelled.Status == SchedulingStatus.Applied &&
        again.Status == SchedulingStatus.AlreadyApplied && EngineeringWorkflowApi.ReplyState(cancelled) == "Cancelled" &&
        EngineeringWorkflowApi.ReplyState(again) == "Cancelled", "a waiting single-author Build can be cancelled by its requester only");
    await single.WorkerTurnAsync(600);
    Check((await single.ExecuteAsync(unwanted, limit.Token)).Status == SchedulingStatus.Denied && single.Engine.Started == started &&
        await single.ReadOutcomeAsync(unwanted.Intent) is null, "a cancelled single-author Build is not checked, also not on request");

    // Authority and policy are checked again before the Build continues.
    var guarded = await single.CaptureAsync();
    using (single.Engine.Backend().TryReserveCheck()) await single.ExecuteAsync(guarded, limit.Token);
    single.Store.Authorized = false;
    await single.WorkerTurnAsync();
    var refused = await single.ExecuteAsync(guarded, limit.Token);
    single.Store.Authorized = true;
    File.Move(single.PolicyFile, single.PolicyFile + ".withdrawn");
    await single.WorkerTurnAsync();
    var withheld = single.Engine.Started == started && refused.Status == SchedulingStatus.Denied;
    File.Move(single.PolicyFile + ".withdrawn", single.PolicyFile);
    await single.WorkerTurnAsync();
    Check(withheld && single.Engine.Started == started + 1 && await single.ReadOutcomeAsync(guarded.Intent) is not null,
        "a waiting Build continues only under its current authority and Build policy");

    // A check that really fails stays a refusal.
    var broken = await single.CaptureAsync();
    single.Engine.ExitCode = 1;
    using (single.Engine.Backend().TryReserveCheck()) await single.ExecuteAsync(broken, limit.Token);
    await single.WorkerTurnAsync();
    single.Engine.ExitCode = 0;
    await single.WorkerTurnAsync(600);
    var failed = await single.ExecuteAsync(broken, limit.Token);
    Check(failed is { Status: SchedulingStatus.Denied, Reason: SchedulingReason.WorkUnavailable } && single.Engine.Started == started + 2 &&
        !single.Store.Outstanding(broken.Intent.Run) && await single.ReadOutcomeAsync(broken.Intent) is null,
        "a waiting Build whose checks then fail is refused and not repeated");
}

// A stock Build runs its own contained check after the source verifier. It uses the same engine lock.
async Task StockContainedCheck()
{
    using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
    var engine = new SyntheticEngine(Directory.CreateDirectory(Path.Combine(root, "stock-engine"), SyntheticEngine.Private).FullName);
    var build = await SourceBuild.CreateAsync(Directory.CreateDirectory(Path.Combine(root, "stock"), SyntheticEngine.Private).FullName, engine);
    var run = await build.SubmitAsync();
    var other = engine.Backend().TryReserveCheck();
    var first = await build.ContinueAsync(run, limit.Token);
    other!.Dispose();
    other = null;
    // The other Build starts its checks after this one has found the engine ready.
    var second = await build.ContinueAsync(run, limit.Token, () =>
    {
        if (other is null && build.Stages(run) is { Length: 2 } stages && stages.All(stage => stage.State == ScheduledState.Completed))
            other = engine.Backend().TryReserveCheck();
        return true;
    });
    Check(new[] { first, second }.All(result => result is { Status: SchedulingStatus.Deferred, Job.State: ScheduledState.Queued }) &&
        other is not null && build.Job(run).Claims == 0 && engine.Started == 0,
        "a stock Build with its own contained check waits for the checks of another Build and keeps its claims");
    other!.Dispose();
    Check((await build.ContinueAsync(run, limit.Token)).Job?.State == ScheduledState.Completed && build.Job(run).Claims == 1 && engine.Started == 1,
        "the stock Build then runs its contained check once under its own reservation");
}

async Task ScheduledBuild()
{
    var store = new FixtureStore();
    var (workspace, owner) = (Guid.NewGuid(), Guid.NewGuid());
    var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
    var task = await store.TransactAsync(tx =>
    {
        tx.BootstrapWorkspace(workspace, owner);
        tx.ChangeMemberCredit(workspace, owner, owner, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 10, "Offline"));
        foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
        foreach (var resource in new[] { ResourceKind.ConcurrentExecutions, ResourceKind.OutputTokens })
            tx.Configure(new(Guid.NewGuid(), scope, scope == CapacityScope.Global ? null : StockEngineeringCatalog.RehearsalProvider,
                new(resource), 1000));
        tx.ConfigureWorkSources([new(source, "fixture", TimeSpan.FromHours(1), [owner])]);
        tx.ApplyWorkSourcePage(source, owner, 0, new([new("1", "BUG-1", "https://fixture.invalid/1", store.Now, store.Now, "v1",
            "Fixture", null, "open", ["owner"])]), store.Now, null);
        tx.SetSourceMapping(source, owner, "owner", owner, tx.ReadWorkSource(source, owner)!.Version);
        return tx.ReadBacklog(workspace, owner, Guid.Empty, 1)!.Value.Single();
    });
    const string provider = StockEngineeringCatalog.RehearsalProvider;
    var registry = new ProviderRegistry();
    OfflineEngineeringProvider.Register(registry);
    var tree = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add("src/example.cs", [0]);
    var work = new ScheduledWork(Guid.NewGuid(), provider, task.Id.ToString("D"), null, "fixture", task.Revision, ExecutionFunding.Local,
        [new(new(ResourceKind.OutputTokens), 32)], store.Now);
    var job = new EngineeringBuildJob(work.Id, task.Revision, ImmutableDictionary<string, string>.Empty.Add("repo", new string('a', 40)),
        tree, tree.SetItem("src/example.cs", [1]), ["check"], TimeSpan.FromSeconds(10));
    var step = new EngineeringWorkflowStep(new(1, "profile-v1", "Build", WorkflowMode.Build,
        [WorkflowBoundary.Enqueue, WorkflowBoundary.Resume, WorkflowBoundary.Dispatch, WorkflowBoundary.Retry],
        [new("acceptance", "Continue?", TimeSpan.FromMinutes(20), [new(ContextOrigin.OwnerDecision, "question-answer")], ["yes"])]),
        ["repo"], [], [provider], [], 32, 5, ["check"]);
    var action = new EngineeringWorkflowAction(WorkflowMode.Build, provider, ExecutionMode.PureInference, ["repo"], [], ["check"], 32, true, false)
        { BuildInputDigest = EngineeringBuild.InputDigest(job) };
    var engine = new SyntheticEngine(Directory.CreateDirectory(Path.Combine(root, "scheduled"), SyntheticEngine.Private).FullName);
    var backend = engine.Backend();
    var scheduler = new DurableScheduling(store);
    var admitted = await new EngineeringWorkflowAdmission(scheduler, registry, new LocalEstimate(), backend)
        .EnqueueAsync(workspace, task.Id, owner, work, step, action, []);
    var question = store.Snapshot.Clarifications.Last();
    var answered = await store.TransactAsync(tx => tx.AnswerQuestion(work.Id, question.Version, question.Inputs.Authority.Scope, owner,
        new Dictionary<string, string> { ["acceptance"] = "yes" }));
    if (admitted.Job?.State != ScheduledState.AwaitingClarification || answered.Job?.State != ScheduledState.Queued)
        throw new InvalidOperationException($"The scheduled Build was not admitted: {admitted.Status}/{admitted.Reason}/{answered.Status}.");
    var build = new ScheduledEngineeringBuild(scheduler, backend, new LocalPlan(new(job, step, action)), new LocalCandidates(), registry);
    SchedulingResult waiting;
    using (engine.Backend().TryReserveCheck()) waiting = await build.RunAsync(work, "worker", default);
    var kept = store.Snapshot.Jobs.Single();
    var finished = await build.RunAsync(work, "worker", default);
    Check(waiting is { Status: SchedulingStatus.Deferred, Job.State: ScheduledState.Queued } && kept is { State: ScheduledState.Queued, Claims: 0 } &&
        finished.Job is { State: ScheduledState.Completed, Claims: 1 } && engine.Started == 1,
        "a scheduled Build waits for the checks of another Build and then finishes with its first claim");
}

void Check(bool passed, string name)
{
    if (!passed) throw new InvalidOperationException(name);
    count++;
    Console.WriteLine("PASS " + name);
}

/// <summary>The production Build services with the offline provider, a real Git object store and an in-memory scheduler.</summary>
sealed class SourceBuild
{
    private EngineeringWorkflowService service;
    private readonly Func<HeldVerifier, EngineeringWorkflowService> start;
    private readonly Guid workspace, task, owner;

    internal FixtureStore Store { get; }
    internal HeldVerifier Verifier { get; }

    private SourceBuild(FixtureStore store, HeldVerifier verifier, Func<HeldVerifier, EngineeringWorkflowService> start, Guid workspace, Guid task, Guid owner)
    {
        (Store, Verifier, this.start, service) = (store, verifier, start, start(verifier));
        (this.workspace, this.task, this.owner) = (workspace, task, owner);
    }

    internal static async Task<SourceBuild> CreateAsync(string root, SyntheticEngine? engine = null)
    {
        const string path = "src/ranges.py", function = "in_window";
        var git = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(Path.IsPathFullyQualified)
            .Select(directory => Path.Combine(directory, "git")).First(File.Exists);
        var checkout = Path.Combine(root, "working");
        Git("init", "-q", "--template=", checkout);
        Directory.CreateDirectory(Path.Combine(checkout, "src"));
        await File.WriteAllTextAsync(Path.Combine(checkout, path), $"def {function}(value, lower, upper):\n    return lower < value < upper\n");
        Git("-C", checkout, "add", path);
        Git("-C", checkout, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "commit", "-qm", "fixture");
        var bare = Path.Combine(root, "history.git");
        Git("clone", "--bare", "--template=", "-q", checkout, bare);

        var store = new FixtureStore();
        var clock = new FixtureClock(store.Now);
        var (workspace, owner) = (Guid.NewGuid(), Guid.NewGuid());
        var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
        var ticket = new JsonObject { ["operation"] = "include-lower-bound", ["path"] = path, ["function"] = function };
        var task = await store.TransactAsync(tx =>
        {
            tx.BootstrapWorkspace(workspace, owner);
            tx.ChangeMemberCredit(workspace, owner, owner, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 10, "Offline"));
            foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
            foreach (var resource in new[] { ResourceKind.ConcurrentExecutions, ResourceKind.OutputTokens })
                tx.Configure(new(Guid.NewGuid(), scope, scope == CapacityScope.Global ? null : StockEngineeringCatalog.RehearsalProvider,
                    new(resource), resource == ResourceKind.OutputTokens ? 1000000 : 10));
            tx.ConfigureWorkSources([new(source, "synthetic", TimeSpan.FromHours(1), [owner])]);
            tx.ApplyWorkSourcePage(source, owner, 0, new([new("1", "RANGE-1", "https://fixture.invalid/1", store.Now, store.Now, "rev",
                "Include the lower bound", ticket.ToJsonString(), "open", ["owner"])]), store.Now, null);
            tx.SetSourceMapping(source, owner, "owner", owner, tx.ReadWorkSource(source, owner)!.Version);
            return tx.ReadBacklog(workspace, owner, Guid.Empty, 1)!.Value.Single().Id;
        });
        var expected = $"def {function}(value, lower, upper):\n    return lower <= value < upper\n";
        var output = Directory.CreateDirectory(Path.Combine(root, "results"),
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;
        var settings = Path.Combine(root, "catalog.json");
        var configuration = new JsonObject
        {
            ["version"] = 2, ["profile"] = "offline-rehearsal", ["workspace"] = workspace.ToString(),
            ["connection"] = source.Connection.ToString(), ["container"] = source.Container, ["repository"] = "repo",
            ["bareRepository"] = bare, ["gitExecutable"] = git, ["baseRevision"] = Git("-C", checkout, "rev-parse", "HEAD"),
            ["readPaths"] = new JsonArray(path), ["writablePaths"] = new JsonArray(path), ["checks"] = new JsonArray("source-sha256"),
            ["expectedSourceSha256"] = new JsonObject { [path] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expected))) },
            ["outputDirectory"] = output
        };
        if (engine is not null)
            configuration["dockerExecutableBuild"] = JsonSerializer.SerializeToNode(
                engine.Configuration("/usr/bin/python3", "-I", "-B", "-c", "pass"), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await File.WriteAllTextAsync(settings, configuration.ToJsonString());
        var executions = new FixtureExecutionPersistence();
        var inner = (IPureSourceBuildVerifier)StockEngineeringCatalog.Load(settings, store, clock).Verifier!;
        return new(store, new HeldVerifier(inner), verifier =>
        {
            var catalog = StockEngineeringCatalog.Load(settings, store, clock);
            var registry = new ProviderRegistry();
            catalog.Register(registry);
            var artifacts = new FileEngineeringCandidateStore(output);
            return new(store, executions, registry, catalog, catalog, clock,
                backend: verifier, outputs: artifacts, generatedCandidates: artifacts, executableCheck: catalog.ExecutableCheck);
        }, workspace, task, owner);

        string Git(params string[] arguments)
        {
            var start = new ProcessStartInfo(git) { UseShellExecute = false, WorkingDirectory = root, RedirectStandardOutput = true };
            start.Environment.Clear();
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
            start.Environment["GIT_ALLOW_PROTOCOL"] = "file";
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var child = Process.Start(start)!;
            var text = child.StandardOutput.ReadToEnd();
            child.WaitForExit();
            return child.ExitCode == 0 ? text.TrimEnd() : throw new InvalidOperationException("Could not prepare the test Git objects.");
        }
    }

    internal async Task<Guid> SubmitAsync()
    {
        var run = Guid.NewGuid();
        Verifier.Reset();
        if ((await service.SubmitAsync(workspace, task, owner, run, WorkflowMode.Build, default)).Job?.State != ScheduledState.AwaitingClarification)
            throw new InvalidOperationException("The Build was not admitted.");
        var question = Store.Snapshot.Clarifications.Last(entry => entry.JobId == run);
        var answered = await Store.TransactAsync(tx => tx.AnswerQuestion(run, question.Version, question.Inputs.Authority.Scope, owner,
            new Dictionary<string, string> { ["acceptance"] = "regression" }));
        return answered.Status == SchedulingStatus.Applied ? run : throw new InvalidOperationException("The Build question was not answered.");
    }

    internal async Task<SchedulingResult> ContinueAsync(Guid run, CancellationToken token, Func<bool>? identity = null) =>
        (await service.ContinueAsync(workspace, task, owner, run, token, identity)).Status;

    internal Task<SchedulingResult> RepeatSubmissionAsync(Guid run) =>
        service.SubmitAsync(workspace, task, owner, run, WorkflowMode.Build, default);

    internal Task<SchedulingResult> CancelAsync(Guid run, Guid? principal = null) =>
        service.CancelAsync(workspace, task, principal ?? owner, run, default);

    /// <summary>A new Worker process: only the records and the files on disk remain.</summary>
    internal void Restart() => service = start(Verifier);

    /// <summary>Gives the background worker enough turns to reach this Build among the other eligible ones.</summary>
    internal async Task WorkerTurnsAsync(Guid run)
    {
        for (var turn = 0; turn <= Store.Snapshot.Jobs.Length && Job(run).State == ScheduledState.Queued; turn++)
            await service.RunNextEngineeringAsync(default);
    }

    internal ScheduledJob Job(Guid run) => Store.Snapshot.Jobs.Single(job => job.Work.Id == run);

    internal ScheduledJob[] Stages(Guid run) => [.. Store.Snapshot.Jobs.Where(job =>
        job.Work.WorkReference.StartsWith($"v02-stage:{run:N}:", StringComparison.Ordinal))];
}

/// <summary>The production source verifier behind a check limit of one Build, with a call that a test can hold open.</summary>
sealed class HeldVerifier(IPureSourceBuildVerifier inner) : IPureSourceBuildVerifier
{
    private (int Call, Hold Gate)? held;
    private int calls;

    internal int Calls => calls;
    internal bool OtherBuildIsChecking { get; set; }
    internal bool Fails { get; set; }
    internal int Reservations { get; private set; }
    internal int UsedReservations { get; private set; }
    internal int ReleasedReservations { get; private set; }

    public bool ContainmentApproved => inner.ContainmentApproved;
    public string PolicyDigest => inner.PolicyDigest;
    public JsonObject DescribeChecks() => inner.DescribeChecks();
    public bool SupportsChecks(ImmutableHashSet<string> checks) => inner.SupportsChecks(checks);

    internal void Reset() => (calls, held, Fails) = (0, null, false);

    // Call 1 describes the candidate for the review. Call 2 is the final check under the Build's claim.
    internal Hold HoldCall(int call)
    {
        var gate = new Hold();
        held = (call, gate);
        return gate;
    }

    public IDisposable? TryReserveCheck()
    {
        if (OtherBuildIsChecking) return null;
        Reservations++;
        return new Reservation(this);
    }

    public async Task<ImmutableArray<EngineeringCheckEvidence>> ExecuteAsync(EngineeringBuildJob job,
        Func<CancellationToken, Task<bool>> checkpoint, CancellationToken token)
    {
        var call = ++calls;
        if (job.CheckReservation is Reservation { Active: true }) UsedReservations++;
        if (held is { } current && current.Call == call)
        {
            current.Gate.Started.TrySetResult();
            await current.Gate.Release.Task.WaitAsync(token);
        }
        var evidence = await inner.ExecuteAsync(job, checkpoint, token);
        return Fails ? [.. evidence.Select(check => check with { ExitCode = 1 })] : evidence;
    }

    internal sealed class Hold
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Reservation(HeldVerifier owner) : IDisposable
    {
        internal bool Active { get; private set; } = true;
        public void Dispose()
        {
            if (Active) owner.ReleasedReservations++;
            Active = false;
        }
    }
}

sealed class LocalEstimate : IEngineeringWorkflowEstimate
{
    public MemberUsageQuote? Find(ScheduledWork work) => new("fixture-v1", work.EligibleAt, work.EligibleAt.AddMinutes(10), 5, true);
}

sealed class LocalPlan(EngineeringBuildPlan plan) : IEngineeringBuildPlans
{
    public Task<EngineeringBuildPlan?> ResolveAsync(ScheduledWork work, CancellationToken token) => Task.FromResult<EngineeringBuildPlan?>(plan);
    public Task<bool> IsCurrentAsync(EngineeringBuildJob job, CancellationToken token) => Task.FromResult(true);
}

sealed class LocalCandidates : IEngineeringCandidateStore
{
    public Task<string> StageAsync(EngineeringCandidate candidate, CancellationToken token) => Task.FromResult("t04-candidate:fixture");
    public Task<EngineeringCandidate?> ReadAcceptedAsync(SchedulingSnapshot snapshot, Guid run, CancellationToken token) =>
        Task.FromResult<EngineeringCandidate?>(null);
}

class FixtureStore : IAtomicSchedulingStorage, IDispatchHandoffStorage
{
    private readonly Lock gate = new();
    internal virtual DateTimeOffset Now => new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    internal SchedulingSnapshot Snapshot { get; private set; } = SchedulingSnapshot.Empty;
    // Another worker can act between two transactions, never inside one.
    internal bool InTransition { get; private set; }

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            InTransition = true;
            try
            {
                var transaction = new SchedulingTransaction(Snapshot, Now);
                var result = transition(transaction);
                Snapshot = transaction.Snapshot;
                return Task.FromResult(result);
            }
            finally { InTransition = false; }
        }
    }

    public Task<Task<T>?> BeginDispatchHandoffAsync<T>(LeaseIdentity lease, Guid dispatch,
        Func<CancellationToken, Task<T>> begin, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
            return Task.FromResult(new SchedulingTransaction(Snapshot, Now).MayBeginProviderHandoff(lease, dispatch) ? begin(token) : null);
    }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default)
    {
        lock (gate) return Task.FromResult(Snapshot);
    }
}
