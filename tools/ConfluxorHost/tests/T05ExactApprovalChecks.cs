#!/usr/bin/env dotnet
#:sdk Microsoft.NET.Sdk.Web
#:property PublishAot=false
#:include ../../../src/Confluxor.Worker/Management/EngineeringWorkflowApi.cs
#:include ../../../src/Confluxor.Worker/Management/WorkspaceResponse.cs
#:include ../../../src/Confluxor.Worker/Management/BoundedResponseHandoff.cs
#:project ../../../src/Confluxor.Worker/Confluxor.Worker.csproj
#:include ../../../tests/Confluxor.Workflows.Tests/WorkflowFixtures.cs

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

if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
{
    Console.WriteLine("Git and private file-store fixture requires Linux or macOS.");
    return;
}
var git = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
    .Select(dir => Path.Combine(dir, "git")).First(File.Exists);
var root = Path.Combine(OperatingSystem.IsMacOS() ? "/private/tmp" : Path.GetTempPath(),
    "confluxor-approval-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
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
    var publisher = new ApprovalFixturePublisher();
    var workflow = new EngineeringWorkflowService(store, new FixtureExecutionPersistence(), registry, estimate,
        workflowPlans, new FixtureClock(store.Now), execution, backend, bindings, publisher);
    Check((await workflow.SubmitAsync(workspace, task.Id, requester, run, WorkflowMode.Build, default)).Job?.State == ScheduledState.AwaitingClarification);
    var question = store.Snapshot.Clarifications.Last(e => e.JobId == run);
    Check((await store.TransactAsync(tx => tx.AnswerQuestion(run, question.Version, question.Inputs.Authority.Scope,
        requester, new Dictionary<string, string> { ["acceptance"] = "yes" }))).Status == SchedulingStatus.Applied);
    Check(store.Snapshot.DraftIntents.IsEmpty);
    Check((await workflow.ContinueAsync(workspace, task.Id, requester, run, default)).Status.Job?.State == ScheduledState.Completed);
    var manifest = await workflow.PrepareDraftAsync(workspace, task.Id, requester, run, default);
    Check(manifest?.Git.CandidateCommit == candidateId && manifest.Git.BaseCommit == baseId);
    var seal = manifest!.Seal();
    Check(store.Snapshot.DraftIntents.IsEmpty);
    Check(await workflow.PrepareDraftAsync(workspace, task.Id, admin, run, default) is null);
    Check(await workflow.PrepareDraftAsync(Guid.NewGuid(), task.Id, requester, run, default) is null);
    var proposal = workflowPlans.Proposals[run];
    workflowPlans.Proposals[run] = proposal with { Step = step with { RequiredChecks = Set("unit", "missing") } };
    Check((await Approve(seal)).Status == SchedulingStatus.Conflict);
    workflowPlans.Proposals[run] = proposal;
    Check((await Approve(new string('0', 64))).Status == SchedulingStatus.Conflict);
    Git("--git-dir", mirror, "update-ref", "refs/heads/main", candidateId);
    Check((await Approve(seal)).Status == SchedulingStatus.Conflict);
    Git("--git-dir", mirror, "update-ref", "refs/heads/main", baseId);
    Git("-C", working, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
        "commit", "-q", "--amend", "-m", "same content, different commit");
    Git("--git-dir", mirror, "fetch", "-q", working, "+HEAD:" + candidateRef);
    var replacement = await workflow.PrepareDraftAsync(workspace, task.Id, requester, run, default);
    Check(replacement is not null && replacement.Seal() != seal && (await Approve(seal)).Status == SchedulingStatus.Conflict);
    File.WriteAllText(Path.Combine(working, "extra.txt"), "unreviewed");
    Git("-C", working, "add", "extra.txt");
    Git("-C", working, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "commit", "-q", "--amend", "--no-edit");
    Git("--git-dir", mirror, "fetch", "-q", working, "+HEAD:" + candidateRef);
    Check((await Approve(seal)).Status == SchedulingStatus.Conflict && store.Snapshot.DraftIntents.IsEmpty);
    Git("--git-dir", mirror, "update-ref", candidateRef, candidateId);
    await using var app = WebApplication.CreateBuilder().Build();
    var tokens = new ApprovalTestIdentity(requester, store.Now);
    var identity = new ManagementIdentity(new ScopedApiIdentity(tokens,
        new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), new FixtureClock(store.Now)),
        [tokens], "fixture-api");
    EngineeringWorkflowApi.Map(app, workflow, identity, _ => CryptoEvidence.VerifiedClassical);
    var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToArray();
    async Task<(int Status, string Body)> Request(string suffix, string bearer, string? reviewed = null, Guid? requestedWorkspace = null)
    {
        var route = routes.Single(r => r.RoutePattern.RawText!.EndsWith(suffix, StringComparison.Ordinal));
        var context = new DefaultHttpContext { RequestServices = app.Services };
        context.Request.RouteValues = new() { ["workspace"] = (requestedWorkspace ?? workspace).ToString(), ["task"] = task.Id.ToString(),
            ["run"] = run.ToString(), ["digest"] = reviewed };
        context.Request.Method = reviewed is null ? "GET" : "POST";
        context.Request.Headers.Authorization = "Bearer " + bearer;
        using var body = new MemoryStream();
        context.Response.Body = body;
        await route.RequestDelegate!(context);
        return (context.Response.StatusCode, System.Text.Encoding.UTF8.GetString(body.ToArray()));
    }
    var viewed = await Request("/candidate/publication", "approve");
    Check(viewed.Status == 200 && JsonDocument.Parse(viewed.Body).RootElement.GetProperty("digest").GetString() == seal);
    Check((await Request("/candidate/review", "review")).Body.Contains("example.txt"));
    Check((await Request("/{digest}/approve", "review", seal)).Status == 401);
    Check((await Request("/{digest}/approve", "approve", new string('0', 64))).Status == 409);
    Check(store.Snapshot.DraftIntents.IsEmpty);
    Check((await Request("/{digest}/publish", "approve", seal)).Status == 409 && publisher.Calls == 0);
    var results = await Task.WhenAll(Approve(seal), Approve(seal));
    Check(results.Count(r => r.Status == SchedulingStatus.Applied) == 1 &&
        results.Count(r => r.Status == SchedulingStatus.AlreadyApplied) == 1);
    Check((await Request("/{digest}/approve", "approve", seal)).Status == 202);
    Check((await Request("/{digest}/publish", "review", seal)).Status == 401);
    Check((await Request("/{digest}/publish", "approve", seal, Guid.NewGuid())).Status == 409 && publisher.Calls == 0);
    foreach (var unbound in new DraftPublishResult[]
    {
        new(DraftPublishState.Published),
        new(DraftPublishState.Retry, new(17, 3, "https://fixture.invalid/pr/3", "draft")),
        new(DraftPublishState.Published, new(17, 3, "https://fixture.invalid/pr/3", "draft"))
    })
    {
        publisher.Unbound = unbound;
        Check((await Request("/{digest}/publish", "approve", seal)).Status == 409 && store.Snapshot.DraftEvents.IsEmpty);
    }
    publisher.Unbound = null;
    publisher.BeforeEffect = () => tokens.Trusted = false;
    var withdrawn = await Request("/{digest}/publish", "approve", seal);
    Check(withdrawn.Status == 401 && !withdrawn.Body.Contains("github.com") &&
        publisher.Calls == 0 && store.Snapshot.DraftEvents.IsEmpty);
    publisher.BeforeEffect = null;
    tokens.Trusted = true;
    Check((await Request("/{digest}/reconcile", "approve", seal)).Status == 409 && publisher.Lookups == 0);
    Check((await Request("/{digest}/publish", "approve", seal)).Status == 200);
    Check((await Request("/{digest}/publish", "approve", seal)).Status == 200 && publisher.Calls == 1);
    Check(store.Snapshot.DraftEvents.Length == 2 && store.Snapshot.DraftEvents.Count(e => e.Receipt is not null) == 1);
    // Rebuild the interrupted acknowledged-claim state from the captured journal before delivery of the receipt.
    var receipt = store.Snapshot.DraftEvents.Single(e => e.Receipt is not null).Receipt!;
    store.Snapshot = store.Snapshot with { DraftEvents = [store.Snapshot.DraftEvents.Single(e => e.Receipt is null)] };
    Check((await Request("/{digest}/reconcile", "review", seal)).Status == 401 && publisher.Lookups == 0);
    Check((await Request("/{digest}/reconcile", "approve", seal, Guid.NewGuid())).Status == 409 && publisher.Lookups == 0);
    Check((await Request("/{digest}/reconcile", "approve", seal)).Status == 503 && publisher.Lookups == 1 &&
        store.Snapshot.DraftEvents.Length == 1 && publisher.Calls == 1);
    Git("--git-dir", mirror, "update-ref", "refs/heads/main", candidateId);
    publisher.Observed = receipt;
    publisher.AfterObservation = () => tokens.Trusted = false;
    var lateWithdrawal = await Request("/{digest}/reconcile", "approve", seal);
    Check(lateWithdrawal.Status == 401 && !lateWithdrawal.Body.Contains(receipt.Url) && publisher.Lookups == 2 &&
        store.Snapshot.DraftEvents.Length == 2 && publisher.Calls == 1);
    publisher.AfterObservation = null;
    tokens.Trusted = true;

    Check((await Request("/{digest}/reconcile", "approve", seal)).Status == 200 && publisher.Lookups == 2);

    Check((await Request("/{digest}/publish", "approve", seal)).Status == 409 && publisher.Calls == 1);
    Git("--git-dir", mirror, "update-ref", "refs/heads/main", baseId);
    var stored = store.Snapshot.DraftIntents.Single();
    var decoded = JsonSerializer.Deserialize(JsonSerializer.Serialize(stored, ApprovalFixtureJson.Default.DraftPublicationIntent),
        ApprovalFixtureJson.Default.DraftPublicationIntent);
    Check(decoded?.Manifest.Seal() == seal && decoded.Manifest.Reviewer == requester);
    Check(Git("--git-dir", mirror, "for-each-ref", "--format=%(refname)", "refs/heads") == "refs/heads/main");
    store.Now = store.Now.AddDays(2);
    Check((await Approve(seal)).Status == SchedulingStatus.Conflict);
    store.Now = store.Now.AddDays(-2);
    Check((await Request("/candidate/review", "review")).Status == 200);
    Check(await store.TransactAsync(tx => tx.ChangeMembership(workspace, admin, requester, 2,
        MembershipChange.Disable) == SchedulingStatus.Applied, default));
    Check((await Request("/{digest}/reconcile", "approve", seal)).Status == 409);
    Check(await store.TransactAsync(tx => tx.ChangeMembership(workspace, admin, requester, 3,
        MembershipChange.Invite) == SchedulingStatus.Applied && tx.ChangeMembership(workspace, requester, requester, 4,
        MembershipChange.Accept) == SchedulingStatus.Applied, default));
    Check((await Request("/{digest}/reconcile", "approve", seal)).Status == 409 && publisher.Lookups == 2);
    var historicalReview = await Request("/candidate/review", "review");
    Check(historicalReview.Status == 404 && !historicalReview.Body.Contains("example.txt"));
    Console.WriteLine("PASS exact Git binding, reviewer, stale approval, unreviewed path, concurrent replay, and expired authority.");
    Task<SchedulingResult> Approve(string value) =>
        workflow.ApproveDraftAsync(workspace, task.Id, requester, run, value, default);
    void Commit(string message) => Git("-C", working, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
        "commit", "-qm", message);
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

static void Check(bool value, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
{
    if (!value) throw new InvalidOperationException($"T05 fixture failure at line {line}.");
}

sealed class FixtureEstimate : IEngineeringWorkflowEstimate
{
    public MemberUsageQuote? Quote { get; set; }
    public MemberUsageQuote? Find(ScheduledWork work) => Quote;
}

sealed class FixtureStore : IAtomicSchedulingStorage, IEngineeringPresentationReader, IWorkspaceResponseDelivery
{
    private readonly SemaphoreSlim authority = new(1);
    private readonly List<(Guid Request, Guid Actor, string Digest, string Outcome)> disclosures = [];
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public SchedulingSnapshot Snapshot { get; set; } = SchedulingSnapshot.Empty;
    public async Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default)
    {
        await authority.WaitAsync(token);
        try
        {
            var transaction = new SchedulingTransaction(Snapshot, Now);
            var result = transition(transaction);
            Snapshot = transaction.Snapshot;
            return result;
        }
        finally { authority.Release(); }
    }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(Snapshot);

    private EngineeringPresentationRows? Presentation(Guid workspace, Guid task, Guid actor, Guid run, EngineeringPresentationKind kind)
    {
        var transaction = new SchedulingTransaction(Snapshot, Now);
        var current = transaction.ResolveBacklogAuthority(workspace, task, actor);
        var job = Snapshot.Jobs.SingleOrDefault(item => item.Work.Id == run);
        var checkpoint = Snapshot.Clarifications.LastOrDefault(item => item.JobId == run);
        var receipts = Snapshot.Settlements.Where(item => item.Evidence.JobId == run && item.Evidence.TerminalConfirmed &&
            item.Evidence.EvidenceReference.StartsWith("t04-candidate:", StringComparison.Ordinal)).Take(2).ToArray();
        if (kind is not (EngineeringPresentationKind.Candidate or EngineeringPresentationKind.PublicationManifest or EngineeringPresentationKind.Review) ||
            receipts.Length != 1 || job == null || current == null) return null;
        var source = Snapshot.WorkSources.SingleOrDefault(item => item.Registration.Key == transaction.ReadBacklogItem(workspace,actor,task)?.Source);
        if (source?.Checkpoint.FreshUntil is not { } expiry || expiry <= Now) return null;
        var binding = EngineeringPresentationBinding.Authorize(workspace,task,actor,run,kind,job.Version,current,job,checkpoint,
            transaction.FindMembership(workspace,actor),receipts[0].Evidence.EvidenceReference,Now,expiry);
        return binding == null ? null : new(binding,current,Snapshot);
    }

    public async Task<EngineeringPresentationRows?> ReadPresentationRowsAsync(Guid workspace, Guid task, Guid actor, Guid run,
        EngineeringPresentationKind kind, CancellationToken token)
    {
        await authority.WaitAsync(token);
        try { return Presentation(workspace,task,actor,run,kind); }
        finally { authority.Release(); }
    }

    public async Task<SchedulingStatus> DeliverCheckedResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> bytes,
        Func<bool> currentIdentity, Func<Func<bool>,CancellationToken,Task> write, CancellationToken token)
    {
        await authority.WaitAsync(token);
        try
        {
            var request = Guid.NewGuid();
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.Span));
            void Record(string outcome) => disclosures.Add((request,actor,digest,outcome));
            Record("Unconfirmed");
            bool Current() => currentIdentity() && projection is WorkspaceProjection.EngineeringRead read &&
                Presentation(read.Binding.Workspace,read.Binding.TaskId,actor,read.Binding.Run,read.Binding.Kind)?.Binding == read.Binding &&
                projection.WithinValidity(Now,TimeSpan.Zero);
            if (!Current()) { Record("Denied"); return SchedulingStatus.Denied; }
            Record("Allowed");
            await write(Current,token);
            Record("Resolved");
            return SchedulingStatus.Applied;
        }
        finally { authority.Release(); }
    }

    public Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection, ReadOnlyMemory<byte> bytes,
        Func<bool> currentIdentity, Func<CancellationToken,Task> write, CancellationToken token) =>
        DeliverCheckedResponseAsync(actor,projection,bytes,currentIdentity,(_,ct)=>write(ct),token);
}

sealed class FixtureBuildBackend : IEngineeringBuildBackend
{
    public bool ContainmentApproved { get; set; } = true;
    public ImmutableArray<EngineeringCheckEvidence> Results { get; set; } = [];
    public bool SupportsChecks(ImmutableHashSet<string> checks) => checks.All(name => name is "unit" or "integration");
    public async Task<ImmutableArray<EngineeringCheckEvidence>> ExecuteAsync(EngineeringBuildJob job,
        Func<CancellationToken, Task<bool>> checkpoint, CancellationToken cancellationToken)
    {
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


sealed class ApprovalTestIdentity(Guid principal, DateTimeOffset now) : IApiIdentityLinks, IApiIssuerAdapter
{
    public bool Trusted { get; set; } = true;
    public string Issuer => "fixture-issuer";
    public ApiIdentityLink? FindVerified(string issuer, string subject) => issuer == Issuer && subject == "owner"
        ? new(principal, ApiIdentityKind.User) : null;

    public VerifiedApiToken? VerifyAccessToken(string bearer) => Trusted && bearer is ("approve" or "review")
        ? new(Issuer, "owner", "fixture-api", [bearer == "approve" ? "workflow:approve-publication" : "workflow:review"],
            now, now, now.AddMinutes(2), CryptoEvidence.VerifiedClassical) : null;
}

[JsonSerializable(typeof(DraftPublicationIntent))]
internal partial class ApprovalFixtureJson : JsonSerializerContext;

sealed class ApprovalFixturePublisher : IDraftPublisher, IDraftPublicationLookup
{
    public Action? BeforeEffect;
    public Action? AfterObservation;
    public int Calls;
    public DraftPublishResult? Unbound;
    public int Lookups;
    public PublishedDraft? Observed;
    public async Task<DraftPublishResult> LookupAsync(DraftPublicationIntent intent, Func<CancellationToken, Task<bool>> authorized,
        CancellationToken token)
    {
        if (!await authorized(token)) throw new Exception("Lookup lost workspace authority");
        Lookups++;
        AfterObservation?.Invoke();
        return Observed is null ? new(DraftPublishState.Retry) : new(DraftPublishState.Published, Observed);
    }
    public async Task<DraftPublishResult> PublishAsync(DraftPublicationIntent intent,
        Func<CancellationToken, Task<bool>> stillApproved, Func<CancellationToken, Task<bool>> claimCreate,
        CancellationToken token, bool reconcileOnly = false)
    {
        if (Unbound is not null) return Unbound;
        BeforeEffect?.Invoke();
        if (!await stillApproved(token)) return new(DraftPublishState.Conflict);
        Calls++;
        if (reconcileOnly || !await claimCreate(token))
            throw new Exception("Fixture publication lacked fresh authority or a unique create claim");
        return new(DraftPublishState.Published, new(17, 3, "https://github.com/fixture/repo/pull/3", "draft"));
    }
}
