using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Management;
using Confluxor.Worker.Workflows;

/// <summary>
/// Local Builds without stages: the production catalog, source capture, offline author, contained backend and check lock, over
/// in-memory records. Every request and every worker step is an explicit call.
/// </summary>
sealed class SingleAuthorBuild
{
    private readonly string root, catalogFile, buildFile, buildPin, profileFile, profilePin;
    private readonly Guid workspace, project, profile;
    private EngineeringProfilePolicies policies = null!;
    private EngineeringWorkflowService service = null!;
    private StockEngineeringCatalog catalog = null!;
    private LocalDirectorySourceCapture capture = null!;

    internal Guid Owner { get; }
    internal LocalBuildStore Store { get; }
    internal SyntheticEngine Engine { get; }
    internal string PolicyFile => buildFile;

    internal SingleAuthorBuild(string directory, int version)
    {
        root = Directory.CreateDirectory(directory, SyntheticEngine.Private).FullName;
        (workspace, project, profile, Owner) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Engine = new(Folder("engine"));
        Store = new(workspace, Owner);
        var git = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(Path.IsPathFullyQualified)
            .Select(path => Path.Combine(path, "git")).First(File.Exists);
        const string source = "src/ranges.py";
        Directory.CreateDirectory(Path.Combine(Folder("source"), "src"), SyntheticEngine.Private);
        File.WriteAllText(Path.Combine(root, "source", source), "def in_window(value, lower, upper):\n    return lower < value < upper\n");

        catalogFile = Path.Combine(root, "catalog.json");
        var settings = JsonSerializer.SerializeToUtf8Bytes(new StockEngineeringSettings(2, StockEngineeringCatalog.RehearsalProvider,
            workspace, Guid.NewGuid(), "fixture", "repo", Folder("history.git"), git, new string('a', 40), [source], [], [],
            Folder("results")), StockEngineeringJson.Default.StockEngineeringSettings);
        File.WriteAllBytes(catalogFile, settings);
        var repository = Guid.NewGuid();
        var (_, sourcePin) = Pin("source-policies", new { version = 1, repository, directory = Path.Combine(root, "source"), files = new[] { source } });
        var verification = Engine.Configuration("/bin/sh", "-eu", "-c", "exit 0");
        var (recipient, model) = (StockEngineeringCatalog.RehearsalProvider, "deterministic-rehearsal-v1");
        var pinned = Convert.ToHexStringLower(SHA256.HashData(settings));
        (buildFile, buildPin) = version == 1
            ? Pin("build", new { version, catalog = pinned, recipient, model, funding = "local", maximumUsd = 0, writablePath = source, verification })
            : Pin("build", new { version, catalog = pinned, recipient, model, funding = "local", maximumUsd = 0, writablePaths = new[] { source }, verification });
        (profileFile, profilePin) = Pin("profiles", new { version = 1, policies = new[] { new { id = profile, workspace, project, repository,
            sourceKind = "local-directory", sourcePolicy = sourcePin, executionPolicy = buildPin, principals = new[] { Owner } } } });
        Restart();
    }

    /// <summary>A new Worker process: only the records and the files on disk remain.</summary>
    internal void Restart()
    {
        policies = EngineeringProfilePolicies.Load(profileFile, profilePin);
        catalog = StockEngineeringCatalog.Load(catalogFile, Store, Store.Clock);
        var registry = new ProviderRegistry();
        catalog.Register(registry);
        capture = new(Path.Combine(root, "source-policies"), Folder("captured"));
        catalog.ConfigureLocalBuild(buildFile, buildPin, capture, Store, Store, policies, registry);
        service = new(Store, Store.Executions, registry, catalog, catalog, Store.Clock, controls: catalog.Controls,
            outputs: new FileEngineeringCandidateStore(catalog.OutputDirectory, workspace));
    }

    internal async Task<(EngineeringRunIntent Intent, EngineeringSourceBaseline Source)> CaptureAsync()
    {
        var policy = policies.ResolvePolicy(workspace, project, Owner, profile)!;
        var intent = new EngineeringRunIntent(workspace, Owner, Guid.NewGuid(), project, Guid.NewGuid(), 1, Guid.NewGuid(), "revision-1",
            false, Guid.NewGuid(), WorkflowMode.Build, policy, new string('c', 64));
        return (intent, await capture.CaptureAsync(intent, _ => Task.FromResult(true), default) ??
            throw new InvalidOperationException("The source was not captured."));
    }

    /// <summary>What one `execute` request does: admission, then one continuation.</summary>
    internal async Task<SchedulingResult> ExecuteAsync((EngineeringRunIntent Intent, EngineeringSourceBaseline Source) build,
        CancellationToken token = default)
    {
        var admitted = await service.SubmitIntentAsync(build.Intent, build.Source, binding =>
            policies.ResolvePolicy(workspace, project, Owner, binding.Policy) is { } policy && policy.Binding == binding ? policy : null,
            () => true, token);
        return admitted.Status is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied
            ? (await service.ContinueAsync(workspace, build.Intent.Task, Owner, build.Intent.Run, token, () => true)).Status : admitted;
    }

    /// <summary>One turn of the background worker, some time later.</summary>
    internal async Task WorkerTurnAsync(double secondsLater = 3)
    {
        Store.Advance(TimeSpan.FromSeconds(secondsLater));
        await service.RunNextEngineeringAsync(default);
    }

    internal Task<SchedulingResult> CancelAsync(EngineeringRunIntent intent, Guid? principal = null) =>
        service.CancelAsync(workspace, intent.Task, principal ?? Owner, intent.Run, () => true, default);

    /// <summary>The verified candidate that a review reads, or null while there is none.</summary>
    internal async Task<EngineeringCandidate?> ReadOutcomeAsync(EngineeringRunIntent intent) =>
        (await catalog.ReadLocalVerifiedBuildAsync(intent, default))?.Candidate;

    internal ScheduledJob Job(EngineeringRunIntent intent) => Store.Snapshot.Jobs.Single(job => job.Work.Id == intent.Run);

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(root, name), SyntheticEngine.Private).FullName;

    private (string File, string Digest) Pin<T>(string folder, T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var file = Path.Combine(Folder(folder), digest + ".json");
        File.WriteAllBytes(file, bytes);
        return (file, digest);
    }
}

/// <summary>Models the engine boundary for one container at a time. It has no socket access.</summary>
sealed class SyntheticEngine
{
    internal const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private readonly string launcher;

    internal SyntheticEngine(string directory)
    {
        Folder = directory;
        State = Directory.CreateDirectory(Path.Combine(directory, "state"), Private).FullName;
        launcher = Path.Combine(directory, "synthetic-launcher");
        File.WriteAllText(launcher, """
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
              container/inspect) printf '%s %s %s %s false ""\n' "$id" "$(/bin/cat "$config/owner")" "$(/bin/cat "$config/phase")" "$(/bin/cat "$config/exit")" ;;
              container/ls) if test -f "$config/phase"; then echo "$id"; fi ;;
              container/rm) /bin/rm "$config/phase"; echo remove >> "$config/calls" ;;
              *) exit 97 ;;
            esac
            """);
        File.SetUnixFileMode(launcher, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        File.WriteAllText(Path.Combine(directory, "id"), new string('a', 64) + "\n");
        ExitCode = 0;
    }

    internal string Folder { get; }
    internal string State { get; }
    internal int ExitCode { set => File.WriteAllText(Path.Combine(Folder, "exit"), value + "\n"); }
    internal string[] Calls => File.Exists(Path.Combine(Folder, "calls")) ? File.ReadAllLines(Path.Combine(Folder, "calls")) : [];
    internal int Started => Calls.Count(call => call == "running");

    /// <summary>A started check runs until it is released.</summary>
    internal bool Hold
    {
        set
        {
            if (value) File.WriteAllText(Path.Combine(Folder, "hold"), "");
            else File.Delete(Path.Combine(Folder, "hold"));
        }
    }

    internal BuildBackendConfiguration Configuration(params string[] command) => new("docker", launcher,
        Path.Combine(Folder, "absent.sock"), Folder, "fixture/image@sha256:" + new string('a', 64),
        ImmutableDictionary<string, ImmutableArray<string>>.Empty.Add("check", [.. command]), true)
        { OwnershipDirectory = State, EngineId = "fixture-engine" };

    internal DockerBuildBackend Backend(string? ownership = null) =>
        (DockerBuildBackend)(Configuration("/usr/bin/check") with { OwnershipDirectory = ownership ?? State }).CreateBackend()!;

    internal async Task WaitForStartAsync(int started, CancellationToken token)
    {
        while (Started < started) await Task.Delay(20, token);
    }
}

/// <summary>
/// In-memory records with the contracts that PostgreSQL implements for local Builds. Eligibility uses the production rules.
/// The clock never goes back and can be moved forward.
/// </summary>
sealed class LocalBuildStore : FixtureStore, IEligibleSchedulingReader, IEngineeringSchedulingReads, IEngineeringIntentScheduling,
    IEngineeringRunSourceStore, IBuildVerificationQueue
{
    private sealed record Row(Guid Dispatch, DateTimeOffset? NextAttempt, bool? Verified = null, string? Reference = null);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Row> rows = new();
    private readonly Guid workspace, owner;

    internal LocalBuildStore(Guid workspace, Guid owner)
    {
        (this.workspace, this.owner) = (workspace, owner);
        TransactAsync(tx =>
        {
            tx.BootstrapWorkspace(workspace, owner);
            tx.ChangeMemberCredit(workspace, owner, owner, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 10, "Offline"));
            foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
            foreach (var resource in new[] { ResourceKind.ConcurrentExecutions, ResourceKind.OutputTokens })
                tx.Configure(new(Guid.NewGuid(), scope, scope == CapacityScope.Global ? null : StockEngineeringCatalog.RehearsalProvider,
                    new(resource), resource == ResourceKind.OutputTokens ? 1000000 : 10));
            return true;
        }).GetAwaiter().GetResult();
    }

    internal MovingClock Clock { get; } = new();
    internal FixtureExecutionPersistence Executions { get; } = new();
    internal override DateTimeOffset Now => Clock.GetUtcNow();
    internal void Advance(TimeSpan time) => Clock.Advance(time);

    /// <summary>Whether the project, profile, membership and source of these Builds are still authorized.</summary>
    internal bool Authorized { get; set; } = true;

    /// <summary>Whether a worker still has outstanding checks to find for this run.</summary>
    internal bool Outstanding(Guid run) => rows.TryGetValue(run, out var row) && row is { Verified: null, NextAttempt: not null };

    public Task<ImmutableArray<EligibleSchedulingCandidate>> ReadEligibleCandidatesAsync(bool engineering, int? limit, CancellationToken token)
    {
        var (snapshot, now) = (Snapshot, Now);
        var members = snapshot.MembershipEvents.GroupBy(entry => entry.Membership.Principal).Select(group => group.Last().Membership).ToImmutableArray();
        return Task.FromResult(snapshot.Jobs.Select(job => (Job: job, Checkpoint: snapshot.Clarifications.LastOrDefault(entry => entry.JobId == job.Work.Id)))
            .Where(item => Authorized && new JobAuthorityEvidence(item.Job, item.Checkpoint, null, null, true, members, null) is var evidence &&
                (item.Job.State == ScheduledState.Completed
                    ? Outstanding(item.Job.Work.Id) && rows[item.Job.Work.Id].NextAttempt <= now && SchedulingTransaction.MayResumeBuildVerification(evidence, now)
                    : SchedulingTransaction.IsDueAndAuthorized(evidence, now)))
            .Select(item => new EligibleSchedulingCandidate(item.Job, item.Checkpoint)).ToImmutableArray());
    }

    public Task<bool> QueueLocalBuildVerificationAsync(EngineeringIntentExecution binding, Guid dispatch, TimeSpan? retryAfter, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (retryAfter is not null && !Authorized) return Task.FromResult(false);
        var row = rows.AddOrUpdate(binding.Intent.Run, _ => new(dispatch, Now + retryAfter),
            (_, row) => row.Verified is null ? row with { NextAttempt = Now + retryAfter } : row);
        return Task.FromResult(row.Verified != false);
    }

    public Task CompleteLocalBuildVerificationAsync(EngineeringIntentExecution binding, Guid dispatch, string? candidateReference, CancellationToken token)
    {
        if (rows.TryGetValue(binding.Intent.Run, out var row) && row.Verified is null)
            rows[binding.Intent.Run] = row with { Verified = candidateReference is not null, Reference = candidateReference, NextAttempt = Now };
        return Task.CompletedTask;
    }

    public Task<SchedulingStatus> CancelBuildVerificationAsync(EngineeringIntentExecution binding, Guid dispatch, CancellationToken token)
    {
        if (!rows.TryGetValue(binding.Intent.Run, out var row) || row is not ({ Verified: null } or { Verified: false, NextAttempt: null }))
            return Task.FromResult(SchedulingStatus.Conflict);
        rows[binding.Intent.Run] = row with { Verified = false, NextAttempt = null };
        return Task.FromResult(row.Verified is null ? SchedulingStatus.Applied : SchedulingStatus.AlreadyApplied);
    }

    public Task<EngineeringRunEvidence> ReadEngineeringRunAsync(Guid run, CancellationToken token) =>
        Task.FromResult(EngineeringRunEvidence.FromSnapshot(Snapshot, run));
    public Task<SchedulingResult> RegisterEngineeringIntentAsync(SchedulingMutation.RegisterEngineeringIntent mutation, CancellationToken token) =>
        TransactAsync(mutation.ApplyVerified, token);
    public Task<bool> IsEngineeringIntentCurrentAsync(EngineeringRunIntent intent, EngineeringSourceBaseline source, CancellationToken token) =>
        Task.FromResult(Authorized && intent.Workspace == workspace && intent.Principal == owner);
    public Task<string?> ReadEngineeringIntentPromptAsync(EngineeringRunIntent intent, EngineeringSourceBaseline source, CancellationToken token) =>
        Task.FromResult<string?>("""{"path":"src/ranges.py","function":"in_window","operation":"include-lower-bound"}""");

    // The Build path under test never uses these.
    public Task<PriorEngineeringStage?> ReadPriorStageAsync(string referencePrefix, CancellationToken token) => throw new NotSupportedException();
    public Task<(Guid Dispatch, WorkflowMode Mode)?> ReadAuthorizedOutputAsync(Guid workspace, Guid task, Guid requester, Guid run,
        CancellationToken token) => throw new NotSupportedException();
    public Task<bool> EngineeringSourceBaselinesAvailableAsync(CancellationToken token) => throw new NotSupportedException();
    public Task<EngineeringSourceAcquisition?> ReadEngineeringSourceAcquisitionAsync(Guid workspace, Guid principal, Guid operation,
        Func<Guid, EngineeringProfileBinding, EngineeringProfilePolicy?> resolvePolicy, Func<bool> currentAuthority,
        CancellationToken token) => throw new NotSupportedException();
    public Task<T?> WithEngineeringLocalDeliveryAuthorityAsync<T>(EngineeringRunIntent intent, EngineeringSourceBaseline baseline,
        Func<Guid, EngineeringProfileBinding, EngineeringProfilePolicy?> resolve, Func<bool> current,
        Func<CancellationToken, Task<T>> effect, CancellationToken token) where T : class => throw new NotSupportedException();
    public Task<EngineeringSourceBaseline?> SealEngineeringSourceAsync(EngineeringRunIntent intent, EngineeringSourceBaseline captured,
        Func<Guid, EngineeringProfileBinding, EngineeringProfilePolicy?> resolvePolicy, Func<bool> currentAuthority,
        CancellationToken token) => throw new NotSupportedException();
    public Task<bool> EngineeringRunIntentsAvailableAsync(CancellationToken token) => throw new NotSupportedException();
    public Task<EngineeringRunIntentResult> CreateEngineeringRunIntentAsync(Guid workspace, Guid principal,
        EngineeringRunIntentRequest request, Func<EngineeringProfileBinding, EngineeringProfilePolicy?> resolvePolicy,
        Func<bool> currentAuthority, CancellationToken token) => throw new NotSupportedException();
    public Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> payload,
        Func<bool> currentIdentity, Func<CancellationToken, Task> beginWrite, CancellationToken token) => throw new NotSupportedException();
}

/// <summary>Starts slightly after the real time, because captured sources carry that, and never goes back.</summary>
sealed class MovingClock : TimeProvider
{
    private readonly DateTimeOffset start = DateTimeOffset.UtcNow.AddMinutes(1);
    private readonly long started = Stopwatch.GetTimestamp();
    private long advanced;

    internal void Advance(TimeSpan time) => Interlocked.Add(ref advanced, time.Ticks);

    public override DateTimeOffset GetUtcNow()
    {
        var now = start + Stopwatch.GetElapsedTime(started) + TimeSpan.FromTicks(Interlocked.Read(ref advanced));
        return new(now.Ticks - now.Ticks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);
    }
}
