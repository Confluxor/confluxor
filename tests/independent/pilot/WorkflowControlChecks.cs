using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Confluxor.Worker.Management;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

var checks = 0;
if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
{
    Console.WriteLine("Git and private file-store fixture requires Linux or macOS.");
    return;
}
var git = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
    .Select(dir => Path.Combine(dir, "git")).First(File.Exists);
var root = Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetTempPath(),
    "confluxor-controls-" + Guid.NewGuid().ToString("N"));
if (!OperatingSystem.IsWindows()) Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
try
{
    var working = Path.Combine(root, "working");
    var mirror = Path.Combine(root, "mirror.git");
    Git("init", "-q", "-b", "main", working);
    var sourcePath = Path.Combine(working, "example.txt");
    File.WriteAllText(sourcePath, "old");
    Git("-C", working, "add", "example.txt");
    Commit("base");
    var baseId = Git("-C", working, "rev-parse", "HEAD");
    Git("clone", "-q", "--bare", working, mirror);
    File.WriteAllText(sourcePath, "new");
    Git("-C", working, "add", "example.txt");
    Commit("candidate");
    var candidateId = Git("-C", working, "rev-parse", "HEAD");
    var run = Guid.NewGuid();
    var candidateRef = "refs/orchestrix/candidates/" + run.ToString("N");
    Git("--git-dir", mirror, "fetch", "-q", working, "HEAD:" + candidateRef);

    Check(Confluxor.Persistence.PostgreSql.Migrations.MigrationCatalog.LoadEmbedded().Migrations.Where(m => m.Id <= 35).TakeLast(28).Select(m => m.Id).SequenceEqual(new long[] { 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35 }));
    Check(Confluxor.Persistence.PostgreSql.Migrations.MigrationCatalog.LoadEmbedded(
        Confluxor.Persistence.PostgreSql.PostgreSqlMigrationLineage.PortableV1).Migrations.Where(m => m.Id <= 1035).TakeLast(28).Select(m => m.Id).SequenceEqual(new long[] { 1008, 1009, 1010, 1011, 1012, 1013, 1014, 1015, 1016, 1017, 1018, 1019, 1020, 1021, 1022, 1023, 1024, 1025, 1026, 1027, 1028, 1029, 1030, 1031, 1032, 1033, 1034, 1035 }));
    var store = new FixtureStore();
    var scheduler = new DurableScheduling(store);
    var workspace = Guid.NewGuid();
    var admin = Guid.NewGuid();
    var requester = Guid.NewGuid();
    var source = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture");
    var output = new ResourceKey(ResourceKind.OutputTokens);
    var task = await store.TransactAsync(tx =>
    {
        Check(tx.BootstrapWorkspace(workspace, admin) == SchedulingStatus.Applied);
        Check(tx.ChangeMembership(workspace, admin, requester, 0, MembershipChange.Invite) == SchedulingStatus.Applied);
        Check(tx.ChangeMembership(workspace, requester, requester, 1, MembershipChange.Accept) == SchedulingStatus.Applied);
        Check(tx.ChangeMemberCredit(workspace, admin, requester,
            new(Guid.NewGuid(), MemberCreditChange.EnrolPilot, 10, "Synthetic fixture")) == SchedulingStatus.Applied);
        tx.ConfigureWorkSources([new(source, "fixture", TimeSpan.FromHours(1), [requester])]);
        Check(tx.ApplyWorkSourcePage(source, admin, 0, new([
            new("1", "BUG-1", "https://fixture.invalid/issues/1", store.Now, store.Now, "v1",
                "Empty input returns an error", null, "open", ["owner"])
        ]), store.Now, null) == SchedulingStatus.Applied);
        Check(tx.SetSourceMapping(source, admin, "owner", requester,
            tx.ReadWorkSource(source, admin)!.Version) == SchedulingStatus.Applied);
        var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
        foreach (var capacity in new CapacityDefinition[]
        {
            new(Guid.NewGuid(), CapacityScope.Global, null, concurrency, 4),
            new(Guid.NewGuid(), CapacityScope.Provider, "fixture", concurrency, 4),
            new(Guid.NewGuid(), CapacityScope.Global, null, output, 512)
        })
            Check(tx.Configure(capacity).Status == SchedulingStatus.Applied);
        return tx.ReadBacklog(workspace, requester, Guid.Empty, 10)!.Value.Single();
    });

    await using var registry = new ProviderRegistry();
    var capabilities = new ProviderCapabilities("fixture",
        ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, CapabilitySupport.Supported),
        CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown,
        CapabilitySupport.Unknown, CapabilitySupport.Unknown,
        ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
        ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty
            .Add(ToolIsolationGuarantee.BlocksAllToolExecution, CapabilitySupport.Supported)
            .Add(ToolIsolationGuarantee.BlocksExternalDataDisclosure, CapabilitySupport.Supported)
            .Add(ToolIsolationGuarantee.BlocksExternalSideEffects, CapabilitySupport.Supported))
        { Funding = ExecutionFunding.Local, PreventsAdditionalUsageCredits = CapabilitySupport.Supported };
    registry.Register(capabilities, enabled: true, _ =>
    {
        return Task.FromResult<IProviderCapabilitySource>(new FixtureInference(capabilities));
    });

    var work = new ScheduledWork(run, "fixture", task.Id.ToString("D"), null, "fixture", task.Revision,
        ExecutionFunding.Local, [new(output, 32)], store.Now);
    var step = new EngineeringWorkflowStep(new(1, "v1", "build", WorkflowMode.Build,
        [WorkflowBoundary.Enqueue, WorkflowBoundary.Resume, WorkflowBoundary.Dispatch, WorkflowBoundary.Retry,
         WorkflowBoundary.PreparePublication], [new("acceptance", "Apply the reviewed change?", TimeSpan.FromMinutes(20),
            [new(ContextOrigin.OwnerDecision, "question-answer")], ["yes"])]), Set("repo"), [], Set("fixture"), [], 32, 20, Set("unit"));
    var files = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add("example.txt", [.. "old"u8]);
    var job = new EngineeringBuildJob(run, task.Revision, ImmutableDictionary<string,string>.Empty.Add("repo", baseId),
        files, files.SetItem("example.txt", [.. "new"u8]), Set("unit"), TimeSpan.FromSeconds(10));
    var action = new EngineeringWorkflowAction(WorkflowMode.Build, "fixture", ExecutionMode.PureInference,
        Set("repo"), [], Set("unit"), 32, true, false) { BuildInputDigest = EngineeringBuild.InputDigest(job) };
    var workflowPlans = new FixtureWorkflowPlans(store.Now);
    workflowPlans.Proposals.Add(run, new(work, step, action, []));
    var estimate = new FixtureEstimate { Quote = new("quote", store.Now, store.Now.AddMinutes(10), 5, true) };
    var backend = new FixtureBuildBackend { Results = [new("unit", 0)] };
    var execution = new ScheduledEngineeringBuild(scheduler, backend, new FixtureBuildPlans(new(job, step, action)),
        new FileEngineeringCandidateStore(root), registry);
    var bindings = new LocalGitReviewBindings(git, [new(workspace, "repo", "42", "fixture/repo", "main", mirror, [requester])]);
    var publisher = new ControlPublisher();
    var workflow = new EngineeringWorkflowService(store, new FixtureExecutionPersistence(), registry, estimate,
        workflowPlans, new FixtureClock(store.Now), execution, backend, bindings, publisher);
    var denied = new EngineeringWorkflowService(store, new FixtureExecutionPersistence(), registry, estimate,
        workflowPlans, new FixtureClock(store.Now), execution, backend, bindings, publisher);
    denied.Controls.StopAdmission();
    Check((await denied.SubmitAsync(workspace, task.Id, requester, run, WorkflowMode.Build, default)).Reason == SchedulingReason.PolicyDeferred);
    Check(store.Snapshot.Jobs.IsEmpty && backend.Calls == 0);
    Check((await workflow.SubmitAsync(workspace, task.Id, requester, run, WorkflowMode.Build, default)).Job?.State == ScheduledState.AwaitingClarification);
    var question = store.Snapshot.Clarifications.Last(e => e.JobId == run);
    Check((await store.TransactAsync(tx => tx.AnswerQuestion(run, question.Version, question.Inputs.Authority.Scope,
        requester, new Dictionary<string, string> { ["acceptance"] = "yes" }))).Status == SchedulingStatus.Applied);
    backend.BeforeCheckpoint = () => workflow.Controls.StopDispatch();
    var frozen = await workflow.ContinueAsync(workspace, task.Id, requester, run, default);
    Check(frozen.Status.Status == SchedulingStatus.Denied && backend.Calls == 1);
    Check(store.Snapshot.Settlements.IsEmpty && store.Snapshot.Jobs.Single().State == ScheduledState.Leased);
    Check(await workflow.ReadCandidateAsync(workspace, task.Id, requester, run, default) is null);
    // Restart composition with a new stop-only control instance after safe lease recovery.
    store.Now = store.Now.AddMinutes(1);
    workflow = new(store, new FixtureExecutionPersistence(), registry, estimate, workflowPlans,
        new FixtureClock(store.Now), execution, backend, bindings, publisher);
    backend.BeforeCheckpoint = null;
    workflow.Controls.StopAdmission();
    Check((await workflow.ContinueAsync(workspace, task.Id, requester, run, default)).Status.Job?.State == ScheduledState.Completed);
    var manifest = await workflow.PrepareDraftAsync(workspace, task.Id, requester, run, default);
    Check(manifest is not null && manifest.Git.CandidateCommit == candidateId);
    Check((await workflow.ApproveDraftAsync(workspace, task.Id, requester, run, manifest!.Seal(), default)).Status == SchedulingStatus.Applied);
    workflow.Controls.StopPublication();
    Check((await workflow.PublishApprovedAsync(workspace, task.Id, requester, run, manifest.Seal(), default)).State == DraftPublishState.Unavailable);
    Check(publisher.Calls == 0 && store.Snapshot.DraftEvents.IsEmpty);
    workflow = new(store, new FixtureExecutionPersistence(), registry, estimate, workflowPlans,
        new FixtureClock(store.Now), execution, backend, bindings, publisher);
    publisher.AfterClaim = workflow.Controls.StopPublication;
    Check((await workflow.PublishApprovedAsync(workspace, task.Id, requester, run, manifest.Seal(), default)).State == DraftPublishState.Conflict);
    Check(publisher.Effects == 0 && store.Snapshot.DraftEvents.Length == 1 && store.Snapshot.DraftEvents.Single().Receipt is null);
    workflow = new(store, new FixtureExecutionPersistence(), registry, estimate, workflowPlans,
        new FixtureClock(store.Now), execution, backend, bindings, publisher);
    publisher.AfterClaim = null;
    Check((await workflow.PublishApprovedAsync(workspace, task.Id, requester, run, manifest.Seal(), default)).State == DraftPublishState.Retry);
    Check(publisher.Effects == 0 && store.Snapshot.DraftEvents.Length == 1);
    Console.WriteLine($"T07 workflow controls: {checks} passed, 0 failed, 0 skipped.");
    void Commit(string message) => Git("-C", working, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "commit", "-qm", message);
}
finally { Directory.Delete(root, recursive: true); }
string Git(params string[] args)
{
    var info = new ProcessStartInfo(git) { RedirectStandardOutput = true, UseShellExecute = false };
    foreach (var arg in args) info.ArgumentList.Add(arg);
    using var p = Process.Start(info)!;
    var output = p.StandardOutput.ReadToEnd();
    p.WaitForExit();
    if (p.ExitCode != 0) throw new Exception("Git fixture command failed.");
    return output.TrimEnd();
}

static ImmutableHashSet<string> Set(params string[] values) => values.ToImmutableHashSet(StringComparer.Ordinal);

void Check(bool value, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
{
    checks++;
    if (!value) throw new InvalidOperationException($"T07 workflow control failure at line {line}.");
}

sealed class FixtureEstimate : IEngineeringWorkflowEstimate
{
    public MemberUsageQuote? Quote { get; set; }
    public MemberUsageQuote? Find(ScheduledWork work) => Quote;
}

sealed class FixtureStore : IAtomicSchedulingStorage
{
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public SchedulingSnapshot Snapshot { get; set; } = SchedulingSnapshot.Empty;
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        lock (this)
        {
            var transaction = new SchedulingTransaction(Snapshot, Now);
            var result = transition(transaction);
            Snapshot = transaction.Snapshot;
            return Task.FromResult(result);
        }
    }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(Snapshot);
}

sealed class FixtureBuildBackend : IEngineeringBuildBackend
{
    public Action? BeforeCheckpoint;
    public int Calls;
    public bool ContainmentApproved { get; set; } = true;
    public ImmutableArray<EngineeringCheckEvidence> Results { get; set; } = [];
    public bool SupportsChecks(ImmutableHashSet<string> checks) => checks.All(name => name is "unit" or "integration");
    public async Task<ImmutableArray<EngineeringCheckEvidence>> ExecuteAsync(EngineeringBuildJob job,
        Func<CancellationToken, Task<bool>> checkpoint, CancellationToken cancellationToken)
    {
        Calls++; BeforeCheckpoint?.Invoke();
        if (!await checkpoint(cancellationToken)) return [];
        return Results;
    }
}

sealed class FixtureBuildPlans(EngineeringBuildPlan plan) : IEngineeringBuildPlans
{
    public bool Current { get; set; } = true;
    public EngineeringBuildPlan Plan { get; set; } = plan;
    public Task<EngineeringBuildPlan?> ResolveAsync(ScheduledWork work, CancellationToken token) =>
        Task.FromResult<EngineeringBuildPlan?>(work.Id == Plan.Job.Run ? Plan : null);
    public Task<bool> IsCurrentAsync(EngineeringBuildJob job, CancellationToken token) => Task.FromResult(Current);
}


sealed class ControlPublisher : IDraftPublisher
{
    public Action? AfterClaim;
    public int Calls, Effects;
    public async Task<DraftPublishResult> PublishAsync(DraftPublicationIntent intent,
        Func<CancellationToken, Task<bool>> stillApproved, Func<CancellationToken, Task<bool>> claimCreate,
        CancellationToken token, bool reconcileOnly = false)
    {
        Calls++;
        if (reconcileOnly) return new(DraftPublishState.Retry);
        if (!await stillApproved(token)) return new(DraftPublishState.Conflict);
        if (!await claimCreate(token)) return new(DraftPublishState.Retry);
        AfterClaim?.Invoke();
        if (!await stillApproved(token)) return new(DraftPublishState.Conflict);
        Effects++;
        return new(DraftPublishState.Published, new(17, 3, "https://github.com/fixture/repo/pull/3", "draft"));
    }
}
