using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Confluxor.Cli;
using Confluxor.Worker.WorkSources;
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
using Confluxor.Core.Observability;
using Confluxor.Core.Persistence;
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
    "confluxor-journey-" + Guid.NewGuid().ToString("N"));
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
    // Match the scheduling transaction's finite UTC microsecond clock contract.
    var fixtureNow = DateTimeOffset.UtcNow;
    var store = new FixtureStore { Now = fixtureNow.AddTicks(-(fixtureNow.Ticks % TimeSpan.TicksPerMicrosecond)) };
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
    var builder = WebApplication.CreateBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.ConfigureKestrel(options => { options.Limits.MaxRequestBodySize = 0; options.Listen(IPAddress.Loopback, 0); });
    await using var app = builder.Build();
    var tokens = new JourneyIdentity(requester, store.Now);
    var identity = new ManagementIdentity(new ScopedApiIdentity(tokens,
        new(TimeSpan.FromMinutes(5), CryptoRequirement.Classical, CryptoRequirement.Classical), new FixtureClock(store.Now)),
        [tokens], "fixture-api");
    var managementAssembly = typeof(ManagementHost).Assembly;
    managementAssembly.GetType("Confluxor.Worker.Management.EngineeringWorkflowApi")!.GetMethod("Map")!
        .Invoke(null, [app, workflow, identity, (Func<HttpContext, CryptoEvidence>)(_ => CryptoEvidence.VerifiedClassical), CancellationToken.None]);
    managementAssembly.GetType("Confluxor.Worker.Management.WorkspaceApi")!.GetMethod("Map", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
        .Invoke(null, [app, store, identity, (Func<HttpContext, CryptoEvidence>)(_ => CryptoEvidence.VerifiedClassical)]);
    WorkspaceClientApi.Map(app, store, identity, _ => CryptoEvidence.VerifiedClassical);
    new ClarificationApi(store, requireMembership: true).Map(app, _ => CryptoEvidence.VerifiedClassical, identity);
    BacklogApi.Map(app, store, new WorkSourceBacklog(store, [], new FixtureClock(store.Now)), identity,
        _ => CryptoEvidence.VerifiedClassical, new FixtureClock(store.Now));
    var recoveryJourney = await ReceiptRecoveryJourney.MapAsync(app, identity, requester, workspace, store);
    await app.StartAsync();
    var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    using var transport = new LocalTransport(new(address));
    using var cliHttp = new HttpClient(transport);
    using var text = new StringWriter();
    var cli = new EngineerClient(cliHttp, new("https://management.fixture/"), text);
    cli.SignIn(tokens.Bearer);
    Check(await cli.SelectWorkspaceAsync(workspace));
    Check(await cli.ExecuteAsync(["task", "list"], true, true) == 0);
    using var portal = new HttpClient { BaseAddress = new(address), Timeout = TimeSpan.FromSeconds(15) };
    portal.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Bearer);
    string Root(Guid selected) => $"/api/v1/workspaces/{selected:D}";
    await recoveryJourney.CheckAsync(cli, portal);
    var runPath = Root(workspace) + $"/backlog/{task.Id:D}/runs/{run:D}";
    Check((await portal.GetAsync(Root(workspace) + "/members")).StatusCode == HttpStatusCode.NotFound);
    Check((await portal.GetAsync(Root(Guid.NewGuid()) + "/questions")).StatusCode == HttpStatusCode.NotFound);
    Check(await cli.ExecuteAsync(["run", "start", task.Id.ToString(), run.ToString(), "Build"], true, true) == 3);
    Check(store.Snapshot.Jobs.Single().State == ScheduledState.AwaitingClarification && store.Snapshot.DraftIntents.IsEmpty);
    text.GetStringBuilder().Clear();
    Check(await cli.ExecuteAsync(["questions", "list"], true, true) == 0);
    using var listed = JsonDocument.Parse(text.ToString());
    var cliQuestion = listed.RootElement.GetProperty("data")[0];
    using var portalQuestions = JsonDocument.Parse(await portal.GetStringAsync(Root(workspace) + "/questions"));
    var portalQuestion = portalQuestions.RootElement[0];
    Check(cliQuestion.GetProperty("id").GetGuid() == portalQuestion.GetProperty("id").GetGuid());
    using var bytes = new MemoryStream();
    using (var writer = new Utf8JsonWriter(bytes))
    {
        writer.WriteStartObject(); writer.WriteNumber("version", portalQuestion.GetProperty("version").GetInt64());
        writer.WritePropertyName("scope"); portalQuestion.GetProperty("scope").WriteTo(writer);
        writer.WritePropertyName("values"); writer.WriteStartObject(); writer.WriteString("acceptance", "yes");
        writer.WriteEndObject(); writer.WriteEndObject();
    }
    using var answer = new ByteArrayContent(bytes.ToArray()); answer.Headers.ContentType = new("application/json");
    Check((await portal.PostAsync($"/api/v1/runs/{run:D}/clarification/answer", answer)).StatusCode == HttpStatusCode.NoContent);
    Check(store.Snapshot.DraftIntents.IsEmpty);
    var continued = await cli.ExecuteAsync(["run", "continue", task.Id.ToString(), run.ToString()], true, true);
    Check(continued is 0 or 3 && store.Snapshot.Jobs.Single().State == ScheduledState.Completed);
    Check(await cli.ExecuteAsync(["run", "history", task.Id.ToString(), run.ToString()], true, true) == 0);
    using var manifestResponse = JsonDocument.Parse(await portal.GetStringAsync(runPath + "/candidate/publication"));
    var seal = manifestResponse.RootElement.GetProperty("digest").GetString()!;
    Check(manifestResponse.RootElement.GetProperty("manifest").GetProperty("git").GetProperty("candidateCommit").GetString() == candidateId);
    Check(await cli.ExecuteAsync(["candidate", "publish", task.Id.ToString(), run.ToString(), seal], true, true) == 4 && publisher.Calls == 0);
    Check(await cli.ExecuteAsync(["candidate", "approve", task.Id.ToString(), run.ToString()], true, true) == 5 && store.Snapshot.DraftIntents.IsEmpty);
    text.GetStringBuilder().Clear();
    var approval = await cli.ExecuteAsync(["candidate", "approve", task.Id.ToString(), run.ToString()], false, true,
        _ => { Check(text.ToString().Contains("example.txt", StringComparison.Ordinal) && text.ToString().Contains(seal, StringComparison.Ordinal)); return Task.FromResult<string?>(seal); });
    Check(approval == 3 && store.Snapshot.DraftIntents.Single().Digest == seal);
    // A separate restored fixture loses the acknowledgement of its create claim before the remote POST.
    var abandonedClaim = new FixtureStore { Snapshot = store.Snapshot, Now = store.Now, Fault = PublicationFault.AfterClaimCommit };
    var uncalled = new ApprovalFixturePublisher();
    var resumed = new EngineeringWorkflowService(abandonedClaim, new FixtureExecutionPersistence(), registry, estimate,
        workflowPlans, new FixtureClock(store.Now), execution, backend, bindings, uncalled);
    try
    {
        await resumed.PublishApprovedAsync(workspace, task.Id, requester, run, seal, default);
        throw new InvalidOperationException("Synthetic create-claim interruption did not fire.");
    }
    catch (IOException) { }
    if (abandonedClaim.Snapshot.DraftEvents is not [{ Receipt: null }] || uncalled.Calls != 0 ||
        (await resumed.PublishApprovedAsync(workspace, task.Id, requester, run, seal, default)).State != DraftPublishState.Retry ||
        uncalled.Calls != 0 || uncalled.Lookups != 1)
        throw new InvalidOperationException("A claim without acknowledgement cannot authorize another create.");
    Console.WriteLine("PASS interrupted publication claim retained without a new external attempt.");
    // Remote create succeeded. First lose local receipt persistence, then lose its commit acknowledgement on reconciliation.
    var publishPath = runPath + $"/candidate/publication/{seal}/publish";
    store.Fault = PublicationFault.BeforeReceiptCommit;
    if ((await portal.PostAsync(publishPath, null)).StatusCode != HttpStatusCode.InternalServerError ||
        store.Snapshot.DraftEvents is not [{ Receipt: null }] || publisher.Calls != 1)
        throw new InvalidOperationException("Uncommitted receipt must retain its durable claim.");
    store.Fault = PublicationFault.AfterReceiptCommit;
    if ((await portal.PostAsync(publishPath, null)).StatusCode != HttpStatusCode.InternalServerError ||
        store.Snapshot.DraftEvents.Count(e => e.Receipt is not null) != 1 || publisher.Calls != 1 || publisher.Lookups != 1)
        throw new InvalidOperationException("Unacknowledged receipt must commit once after lookup-only recovery.");
    Console.WriteLine("PASS direct publication recovery before and after receipt commit.");
    Check(await cli.ExecuteAsync(["candidate", "publish", task.Id.ToString(), run.ToString(), seal], true, true) == 0);
    Check((await portal.PostAsync(runPath + $"/candidate/publication/{seal}/publish", null)).StatusCode == HttpStatusCode.OK);
    Check(publisher.Calls == 1 && store.Snapshot.DraftEvents.Length == 2 && store.Snapshot.DraftEvents.Count(e => e.Receipt is not null) == 1);
    var balance = await portal.GetStringAsync(Root(workspace) + "/balance");
    text.GetStringBuilder().Clear(); Check(await cli.ExecuteAsync(["balance"], true, true) == 0);
    using var cliBalance = JsonDocument.Parse(text.ToString()); using var portalBalance = JsonDocument.Parse(balance);
    Check(JsonElement.DeepEquals(cliBalance.RootElement.GetProperty("data"), portalBalance.RootElement));
    await store.TransactAsync(tx => tx.ChangeMembership(workspace, admin, requester,
        tx.FindMembership(workspace, requester)!.Revision, MembershipChange.Disable));
    Check((await portal.PostAsync(runPath + "/continue", null)).StatusCode == HttpStatusCode.NotFound);
    Check(await cli.ExecuteAsync(["run", "continue", task.Id.ToString(), run.ToString()], true, true) == 2);
    tokens.Revoked = true;
    Check(await cli.ExecuteAsync(["balance"], true, true) == 5 && !cli.IsSignedIn && cli.Workspace == Guid.Empty);
    Check(!text.ToString().Contains(tokens.Bearer, StringComparison.Ordinal));
    await app.StopAsync();
    Console.WriteLine($"T06 journey checks: {checks} passed, 0 failed, 0 skipped.");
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
    if (!value) throw new InvalidOperationException($"T06 journey failure at line {line}.");
}

sealed class FixtureEstimate : IEngineeringWorkflowEstimate
{
    public MemberUsageQuote? Quote { get; set; }
    public MemberUsageQuote? Find(ScheduledWork work) => Quote;
}

enum PublicationFault { None, AfterClaimCommit, BeforeReceiptCommit, AfterReceiptCommit }

sealed class FixtureStore : IAtomicSchedulingStorage, IReconciliationDecisionStore, IWorkspaceResponseDelivery, IEngineeringPresentationReader, IWorkspaceRunPresentationReader, IWorkspaceResourceObservations
{
    private readonly SemaphoreSlim authority = new(1);
    private long schedulerVersion;
    private readonly List<OperationalEvent> decisions = [];
    private readonly List<(Guid Request, Guid Actor, string Digest, GovernanceOutcome Outcome)> disclosures = [];

    private long presentationVersion;
    private EngineeringPresentationRows? Presentation(Guid workspace, Guid task, Guid actor, Guid run, EngineeringPresentationKind kind)
    {
        var transaction = new SchedulingTransaction(Snapshot, Now);
        var current = transaction.ResolveBacklogAuthority(workspace, task, actor);
        var job = Snapshot.Jobs.SingleOrDefault(item => item.Work.Id == run);
        var checkpoint = Snapshot.Clarifications.LastOrDefault(item => item.JobId == run);
        var accepted = Snapshot.Settlements.Where(item => item.Evidence.JobId == run && item.Evidence.TerminalConfirmed &&
            item.Evidence.EvidenceReference.StartsWith("t04-candidate:", StringComparison.Ordinal)).Take(2).ToArray();
        if (kind != EngineeringPresentationKind.Graph && accepted.Length != 1) return null;
        var binding = EngineeringPresentationBinding.Authorize(workspace,task,actor,run,kind,presentationVersion,current,
            job,checkpoint,transaction.FindMembership(workspace,actor),accepted.FirstOrDefault()?.Evidence.EvidenceReference,Now);
        return binding == null || current == null ? null : new(binding,current,Snapshot);
    }

    public async Task<EngineeringPresentationRows?> ReadPresentationRowsAsync(Guid workspace,Guid task,Guid actor,Guid run,
        EngineeringPresentationKind kind,CancellationToken token)
    {
        await authority.WaitAsync(token);
        try { return Presentation(workspace,task,actor,run,kind); }
        finally { authority.Release(); }
    }

    private WorkspaceRunPresentation? ReadClientRun(Guid workspace, Guid task, Guid actor, Guid run, bool history)
    {
        var tx = new SchedulingTransaction(Snapshot, Now);
        if (!tx.IsActiveMember(workspace,actor) || tx.ReadBacklogItem(workspace,actor,task) is not {Issue:not null} item)
            return null;
        var job = Snapshot.Jobs.SingleOrDefault(j => j.Work.Id==run);
        var source = Snapshot.WorkSources.Single(s=>s.Registration.Key==item.Source);
        if (job is not {Governed:true} || job.Work.WorkReference.StartsWith("v02-stage:",StringComparison.Ordinal)) return null;
        var events = Snapshot.Clarifications.Where(e=>e.JobId==run).OrderBy(e=>e.Version).ToArray();
        if (events.Length==0) return null;
        var settlements = Snapshot.Settlements.Where(s=>s.Evidence.JobId==run).Select(s=>s.Evidence.EvidenceReference).ToArray();
        var status = new WorkspaceRunEvidence(job,events[0].Inputs,item,
            job.State==ScheduledState.Completed && settlements.Any(s=>s.StartsWith("v02-invalid-output:",StringComparison.Ordinal)),
            job.State==ScheduledState.Completed && job.Reason==SchedulingReason.WorkUnavailable &&
            settlements.Any(s=>s.StartsWith("v02-verification-failed:",StringComparison.Ordinal))) {FreshUntil=source.Checkpoint.FreshUntil};
        var grant = WorkspaceRunObservation.Bind(workspace,task,actor,run,status,history ? events[^1].Version : null);
        return grant==null ? null : new(grant,status,history ?
            [.. events.Select(e=>new WorkspaceRunHistoryEvent(e.Id,e.Version,e.Kind,e.RecordedAt,e.Actor,e.Inputs.Authority.Scope.Revision))] : []);
    }

    public async Task<WorkspaceRunPresentation?> ReadWorkspaceRunPresentationAsync(Guid workspace, Guid task, Guid actor, Guid run,
        bool history, CancellationToken token)
    {
        await authority.WaitAsync(token);
        try { return ReadClientRun(workspace,task,actor,run,history); }
        finally { authority.Release(); }
    }

    public async Task<ReconciliationDecisionResult> DecideReconciliationAsync(ReconciliationDecision decision, ExecutionRecord? receipt,
        Func<bool> currentIdentity, CancellationToken token)
    {
        await authority.WaitAsync(token);
        try
        {
            var transaction = new SchedulingTransaction(Snapshot, Now);
            var result = decision.Evaluate(transaction, currentIdentity(), receipt);
            if (result.MembershipRevision.HasValue && !currentIdentity())
            {
                result = new(new(SchedulingStatus.NotFound));
            }
            else
            {
                Snapshot = transaction.Snapshot;
            }
            decisions.Add(decision.Evidence(result, Now));
            return result;
        }
        finally { authority.Release(); }
    }

    public async Task<WorkspaceResourceObservation<T>> ObserveWorkspaceResourceAsync<T>(
        Func<SchedulingTransaction, WorkspaceResourceValue<T>?> project, CancellationToken token)
    {
        await authority.WaitAsync(token);
        try { return new(schedulerVersion, project(new SchedulingTransaction(Snapshot, Now))); }
        finally { authority.Release(); }
    }

    public async Task<SchedulingStatus> DeliverWorkspaceResponseAsync(Guid actor, WorkspaceProjection projection,
        ReadOnlyMemory<byte> bytes, Func<bool> currentIdentity, Func<CancellationToken, Task> write, CancellationToken token)
    {
        var request = Guid.NewGuid();
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.Span));
        await authority.WaitAsync(token);
        try
        {
            void Record(GovernanceOutcome outcome) => disclosures.Add((request,actor,digest,outcome));
            Record(GovernanceOutcome.Unconfirmed);
            var transaction = new SchedulingTransaction(Snapshot, Now);
            var status = SchedulingStatus.Denied;
            switch (projection)
            {
                case WorkspaceProjection.SchedulerResource or WorkspaceProjection.Finance:
                    status = T06WorkspaceProjection.Validate(transaction, actor, projection, schedulerVersion);
                    break;
                case WorkspaceProjection.RegisteredRun registered:
                    var view=registered.View;
                    var currentRun=ReadClientRun(view.Workspace,view.TaskId,actor,view.Run,view.HistoryVersion.HasValue);
                    if (currentRun!=null) status=currentRun.Grant==view ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
                    break;
                case WorkspaceProjection.EngineeringRead read:
                    var expected = read.Binding;
                    var presented = Presentation(expected.Workspace,expected.TaskId,actor,expected.Run,expected.Kind);
                    if (presented != null)
                        status = presented.Binding == expected ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
                    break;
                case WorkspaceProjection.Membership self:
                    var membership = transaction.FindMembership(self.View.Workspace,actor);
                    if (self.View.Principal == actor && membership is {Status:MembershipStatus.Active or MembershipStatus.Invited})
                        status = membership == self.View ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
                    break;
                case WorkspaceProjection.ReconciliationPage page:
                    var listing = new ReconciliationDecision(request,page.Workspace,actor,Guid.Empty,Guid.Empty,0,
                        ReconciliationPhase.CaseDisclosure,page.After,page.Limit).Evaluate(transaction,currentIdentity(),null);
                    if (listing.Cases is { } rows)
                        status = rows.SequenceEqual(page.Rows) ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
                    break;
                case WorkspaceProjection.ReconciliationReceipt resolved:
                    var terminal = new ReconciliationDecision(request,resolved.Workspace,actor,resolved.Job,resolved.Dispatch,
                        resolved.Version,ReconciliationPhase.ResultDisclosure).Evaluate(transaction,currentIdentity(),null);
                    if (terminal.Resolution.Status == SchedulingStatus.AlreadyApplied)
                        status = terminal.Resolution.State == resolved.State ? SchedulingStatus.Applied : SchedulingStatus.Conflict;
                    break;
            }
            if (!currentIdentity()) status = SchedulingStatus.Denied;
            if (status != SchedulingStatus.Applied)
            {
                Record(status == SchedulingStatus.Conflict ? GovernanceOutcome.Conflict : GovernanceOutcome.Denied);
                return status;
            }
            Record(GovernanceOutcome.Allowed);
            await write(token);
            Record(GovernanceOutcome.Resolved);
            return SchedulingStatus.Applied;
        }
        finally { authority.Release(); }
    }


    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public PublicationFault Fault { get; set; }
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;
    public SchedulingSnapshot Snapshot
    {
        get => snapshot;
        set
        {
            if (!snapshot.Jobs.SequenceEqual(value.Jobs) || !snapshot.Reservations.SequenceEqual(value.Reservations) ||
                !snapshot.Accounts.SequenceEqual(value.Accounts) || !snapshot.Settlements.SequenceEqual(value.Settlements) ||
                !snapshot.Clarifications.SequenceEqual(value.Clarifications) || !snapshot.WorkSources.SequenceEqual(value.WorkSources) ||
                !snapshot.MembershipEvents.SequenceEqual(value.MembershipEvents)) presentationVersion++;
            if (snapshot != value) schedulerVersion++;
            snapshot = value;
        }
    }
    public async Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default)
    {
        await authority.WaitAsync(token);
        try
        {
            var transaction = new SchedulingTransaction(Snapshot, Now);
            var result = transition(transaction);
            var next = transaction.Snapshot;
            if (Fault != PublicationFault.None && next.DraftEvents.Length > Snapshot.DraftEvents.Length &&
                (next.DraftEvents[^1].Receipt is null) == (Fault == PublicationFault.AfterClaimCommit))
            {
                var fault = Fault;
                Fault = PublicationFault.None;
                if (fault != PublicationFault.BeforeReceiptCommit) Snapshot = next;
                throw new IOException("Synthetic publication commit interruption.");
            }
            Snapshot = next;
            return result;
        }
        finally { authority.Release(); }
    }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(Snapshot);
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


sealed class ApprovalFixturePublisher : IDraftPublisher
{
    public int Calls;
    public int Lookups;
    private PublishedDraft? remote;
    public async Task<DraftPublishResult> PublishAsync(DraftPublicationIntent intent,
        Func<CancellationToken, Task<bool>> stillApproved, Func<CancellationToken, Task<bool>> claimCreate,
        CancellationToken token, bool reconcileOnly = false)
    {
        if (!await stillApproved(token)) throw new InvalidOperationException("Missing publication authority.");
        if (reconcileOnly)
        {
            Lookups++;
            return remote is null ? new(DraftPublishState.Retry) : new(DraftPublishState.Published, remote);
        }
        if (!await claimCreate(token) || remote is not null)
            throw new InvalidOperationException("Fixture publication lacked a unique create claim.");
        Calls++;
        remote = new(17, 3, "https://github.com/fixture/repo/pull/3", "draft");
        return new(DraftPublishState.Published, remote);
    }
}

sealed class JourneyIdentity(Guid principal, DateTimeOffset now) : IApiIdentityLinks, IApiIssuerAdapter
{
    public string Bearer { get; } = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    public bool Revoked;
    public string Issuer => "fixture-issuer";
    public ApiIdentityLink? FindVerified(string issuer, string subject) => !Revoked && issuer == Issuer && subject == "owner"
        ? new(principal, ApiIdentityKind.User) : null;
    public VerifiedApiToken? VerifyAccessToken(string bearer) => !Revoked && bearer == Bearer
        ? new(Issuer, "owner", "fixture-api", ["workspace:read", "workspace:admin", "workflow:run", "workflow:review", "workflow:approve-publication", "question:read", "question:answer"], now, now, now.AddMinutes(2), CryptoEvidence.VerifiedClassical) : null;
}

// Test-only forwarding: exercise real HTTP handlers while production CLI retains HTTPS-only origins.
// This does not claim TLS acceptance; synthetic transport evidence is injected at the API boundary.
sealed class LocalTransport(Uri address) : HttpMessageHandler
{
    private readonly HttpMessageInvoker inner = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        request.RequestUri = new Uri(address, request.RequestUri!.PathAndQuery);
        return inner.SendAsync(request, token);
    }
    protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
}
