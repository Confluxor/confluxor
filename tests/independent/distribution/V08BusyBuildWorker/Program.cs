using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

// A Build that another worker already continues, or that waits for the checks of another Build, is in progress and never refused.
const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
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
}
finally { Directory.Delete(root, recursive: true); }
Console.WriteLine($"V08 busy Build worker: {count} passed, 0 failed, 0 skipped.");
return 0;

async Task ConcurrentContinuations()
{
    var build = await SourceBuild.CreateAsync(root);
    using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));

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
    var directory = Directory.CreateDirectory(Path.Combine(root, "contained"), PrivateDirectory).FullName;
    var state = Directory.CreateDirectory(Path.Combine(directory, "state"), PrivateDirectory).FullName;
    var launcher = Path.Combine(directory, "synthetic-launcher");
    // The helper models the engine boundary for one container at a time. It has no socket access.
    await File.WriteAllTextAsync(launcher, """
        #!/bin/sh
        config=$2
        shift 4
        id=$(/bin/cat "$config/id")
        case "$1/$2" in
          image/inspect) echo 0 ;;
          info/*) case "$3" in *SecurityOptions*) echo "name=rootless" ;; *) echo "fixture-engine linux" ;; esac ;;
          container/create)
            test ! -f "$config/phase" || exit 98
            for argument do
              case "$argument" in --label=org.orchestrix.build.owner=*) echo "${argument#*=org.orchestrix.build.owner=}" > "$config/owner" ;; esac
            done
            echo created > "$config/phase"; echo create >> "$config/calls"; echo "$id" ;;
          container/start)
            /bin/cat >/dev/null
            echo running >> "$config/calls"
            while test -f "$config/hold"; do /bin/sleep 0.05; done
            echo exited > "$config/phase" ;;
          container/inspect) printf '%s %s %s 0 false ""\n' "$id" "$(/bin/cat "$config/owner")" "$(/bin/cat "$config/phase")" ;;
          container/ls) if test -f "$config/phase"; then echo "$id"; fi ;;
          container/rm) /bin/rm "$config/phase"; echo remove >> "$config/calls" ;;
          *) exit 97 ;;
        esac
        """);
    File.SetUnixFileMode(launcher, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    await File.WriteAllTextAsync(Path.Combine(directory, "id"), new string('a', 64) + "\n");
    var hold = Path.Combine(directory, "hold");
    var calls = Path.Combine(directory, "calls");
    DockerBuildBackend Backend(string ownership) => new(launcher, Path.Combine(directory, "absent.sock"), directory,
        "fixture/image@sha256:" + new string('a', 64),
        ImmutableDictionary<string, ImmutableArray<string>>.Empty.Add("check", ["/usr/bin/check"]), true, ownership, "fixture-engine");
    EngineeringBuildJob Job(IDisposable? reservation = null)
    {
        var tree = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add("fixture.txt", [1]);
        return new(Guid.NewGuid(), "fixture", ImmutableDictionary<string, string>.Empty.Add("fixture", new string('b', 40)),
            tree, tree, ["check"], TimeSpan.FromSeconds(10)) { CheckReservation = reservation };
    }
    static bool Passed(ImmutableArray<EngineeringCheckEvidence> evidence) =>
        evidence is [{ Outcome: EngineeringCheckOutcome.Passed }];
    using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
    Func<CancellationToken, Task<bool>> current = _ => Task.FromResult(true);

    // Each worker request creates or shares a backend for the same ownership directory.
    var (first, second) = (Backend(state), Backend(state));
    await File.WriteAllTextAsync(hold, "");
    var reservation = first.TryReserveCheck();
    var running = first.ExecuteAsync(Job(reservation), current, limit.Token);
    while (!File.Exists(calls) || !(await File.ReadAllLinesAsync(calls, limit.Token)).Contains("running"))
        await Task.Delay(20, limit.Token);
    Check(await second.ReadyForBuildAsync(limit.Token), "a running check does not make the engine unavailable for another Build");
    Check(second.TryReserveCheck() is null, "only one Build at a time can reserve the contained checks");
    Check((await second.ExecuteAsync(Job(), current, limit.Token)).IsEmpty &&
        (await File.ReadAllLinesAsync(calls)).SequenceEqual(["create", "running"]),
        "a check without the reservation starts nothing beside a running check");
    File.Delete(hold);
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

    var open = Directory.CreateDirectory(Path.Combine(directory, "shared"), PrivateDirectory | UnixFileMode.GroupWrite).FullName;
    File.SetUnixFileMode(open, PrivateDirectory | UnixFileMode.GroupWrite);
    var unusable = Backend(open);
    using (var none = unusable.TryReserveCheck())
        Check(!await unusable.ReadyForBuildAsync(limit.Token) && none is not null &&
            (await unusable.ExecuteAsync(Job(none), current, limit.Token)).IsEmpty,
            "an ownership directory that others can write to is unavailable, not busy");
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
    private readonly EngineeringWorkflowService service;
    private readonly Guid workspace, task, owner;

    internal FixtureStore Store { get; }
    internal HeldVerifier Verifier { get; }

    private SourceBuild(FixtureStore store, HeldVerifier verifier, EngineeringWorkflowService service, Guid workspace, Guid task, Guid owner)
    {
        (Store, Verifier, this.service) = (store, verifier, service);
        (this.workspace, this.task, this.owner) = (workspace, task, owner);
    }

    internal static async Task<SourceBuild> CreateAsync(string root)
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
        await File.WriteAllTextAsync(settings, new JsonObject
        {
            ["version"] = 2, ["profile"] = "offline-rehearsal", ["workspace"] = workspace.ToString(),
            ["connection"] = source.Connection.ToString(), ["container"] = source.Container, ["repository"] = "repo",
            ["bareRepository"] = bare, ["gitExecutable"] = git, ["baseRevision"] = Git("-C", checkout, "rev-parse", "HEAD"),
            ["readPaths"] = new JsonArray(path), ["writablePaths"] = new JsonArray(path), ["checks"] = new JsonArray("source-sha256"),
            ["expectedSourceSha256"] = new JsonObject { [path] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expected))) },
            ["outputDirectory"] = output
        }.ToJsonString());
        var catalog = StockEngineeringCatalog.Load(settings, store, clock);
        var registry = new ProviderRegistry();
        catalog.Register(registry);
        var artifacts = new FileEngineeringCandidateStore(output);
        var verifier = new HeldVerifier((IPureSourceBuildVerifier)catalog.Verifier!);
        return new(store, verifier, new(store, new FixtureExecutionPersistence(), registry, catalog, catalog, clock,
            backend: verifier, outputs: artifacts, generatedCandidates: artifacts), workspace, task, owner);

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

    internal ScheduledJob Job(Guid run) => Store.Snapshot.Jobs.Single(job => job.Work.Id == run);

    internal ScheduledJob[] Stages(Guid run) => [.. Store.Snapshot.Jobs.Where(job =>
        job.Work.WorkReference.StartsWith($"v02-stage:{run:N}:", StringComparison.Ordinal))];
}

/// <summary>The production source verifier behind a check limit of one Build, with a call that a test can hold open.</summary>
sealed class HeldVerifier(IPureSourceBuildVerifier inner) : IPureSourceBuildVerifier
{
    private (int Call, Hold Gate)? held;
    private int calls;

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

sealed class FixtureStore : IAtomicSchedulingStorage, IDispatchHandoffStorage
{
    private readonly Lock gate = new();
    internal DateTimeOffset Now { get; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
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
