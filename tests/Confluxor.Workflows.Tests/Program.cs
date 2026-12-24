using System.Collections.Immutable;
using System.Net;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Workflows;

if (args is ["--build-lifecycle"])
{
    BuildLifecycleChecks.Run();
    return;
}

if (args is ["--source-equivalence"])
{
    await SourceEquivalenceChecks.RunAsync();
    return;
}

if (args is ["--monetary-invocation"])
{
    await MonetaryInvocationChecks.RunAsync();
    return;
}

if (args is ["--docker-lifecycle"])
{
    Check(DockerContainment.UsesIsolatedLaunchSpec());
    await DockerContainment.SyntheticLauncherAsync();
    return;
}

if (args is ["--build-draft-lifecycle"])
{
    await BuildDraftLifecycleChecks.RunAsync();
    return;
}

if (args is ["--reject-https-peer", var evidenceFile, var rootKey, var address])
{
    await QualifiedTlsJourney.RejectPeerAsync(evidenceFile, rootKey, address);
    return;
}
if (args is ["--qualified-telemetry", "on" or "off", var profileCatalog, var profileAuthority, var profileEndpoint])
{
    await TelemetryProfileProbe.RunAsync(args[1], profileCatalog, profileAuthority, profileEndpoint);
    return;
}
if (args is ["--qualified-https", var catalog, var authority, var endpoint])
{
    await QualifiedTlsJourney.RunAsync(catalog, authority, endpoint);
    return;
}
if (args is ["--chatgpt-oauth-trust-configuration"])
{
    ChatGptOAuthTrustChecks.Run();
    return;
}
if (args is ["--chatgpt-oauth-public-discovery"])
{
    await ChatGptOAuthTrustChecks.PublicDiscovery();
    return;
}
if (args is ["--chatgpt-oauth-revocation-fixture", var uri, var root, var crls, var expected])
{
    await ChatGptOAuthTrustChecks.Fixture(uri, root, crls, expected);
    return;
}
if (args is ["--subscription-timed-transfer-fixture", var timedUri, var timedRoot, var timedCrls, var timedSeconds, var timedExpected])
{
    await SubscriptionTimedTransferChecks.Fixture(timedUri, timedRoot, timedCrls, timedSeconds, timedExpected);
    return;
}
if (args is ["--subscription-request-bound-fixture", var boundUri, var boundRoot, var boundCrls, var boundBytes, var boundMaximum, var boundExpected])
{
    await SubscriptionTimedTransferChecks.RequestBound(boundUri, boundRoot, boundCrls, int.Parse(boundBytes), int.Parse(boundMaximum), boundExpected);
    return;
}
if (args is ["--chatgpt-oauth-reauthorization"])
{
    await ChatGptOAuthReauthorizationChecks.RunAsync();
    return;
}
if (args is ["--chatgpt-oauth-audience"])
{
    ChatGptOAuthAudienceChecks.Run();
    return;
}
if (args is ["--chatgpt-oauth-diagnostics"])
{
    await ChatGptOAuthDiagnosticChecks.RunAsync();
    return;
}
if (args is ["--native-provider-contracts"])
{
    await QualifiedGatewayChecks.RunAsync();
    await NativeProviderChecks.RunAsync();
    return;
}
if (args is ["--docker-containment", var executable, var socket, var config, var image])
{
    await DockerContainment.RunAsync(executable, socket, config, image);
    return;
}
if (args is ["--local-manifest-delivery"] && OperatingSystem.IsMacOS())
{
    await LocalManifestDeliveryChecks.RunAsync();
    return;
}
Check(args.Length == 0 && DockerContainment.UsesIsolatedLaunchSpec());
if (OperatingSystem.IsMacOS()) await LocalManifestDeliveryChecks.RunAsync();
await DockerContainment.SyntheticLauncherAsync();
BuildLifecycleChecks.Run();
RetiredOutputLimitChecks.Run();
CompactRevisionChecks.Run();
await BuildDraftLifecycleChecks.RunAsync();
GeneratedBuildChecks.Run();
OperationalDriftChecks.Run();
await AppleFoundationModelsChecks.RunAsync();
await QualifiedGatewayChecks.RunAsync();
await NativeProviderChecks.RunAsync();
await SourceProposalChecks.RunAsync();
await MonetaryInvocationChecks.RunAsync();
await EngineeringCapacityChecks.RunAsync();
await WorkspaceFundingChecks.RunAsync();
await StockCatalogChecks.RunAsync();
await AdmissionAndRecovery();
await Converse();
Console.WriteLine("PASS Workflows scenarios completed");

static async Task AdmissionAndRecovery()
{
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
    var acquisitions = 0;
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
        acquisitions++;
        return Task.FromResult<IProviderCapabilitySource>(new FixtureInference(capabilities));
    });
    var estimate = new FixtureEstimate();
    var backend = new FixtureBuildBackend();
    var admission = new EngineeringWorkflowAdmission(scheduler, registry, estimate, backend);
    var workflowPlans = new FixtureWorkflowPlans(store.Now);
    var workflow = new EngineeringWorkflowService(store, new FixtureExecutionPersistence(), registry, estimate,
        workflowPlans, new FixtureClock(store.Now));
    var scope = new StepInputScope(workspace.ToString("D"), task.Id.ToString("D"), task.Revision);
    var bases = ImmutableDictionary<string, string>.Empty.Add("repo", new string('a', 40));
    var baseFiles = ImmutableDictionary<string, ImmutableArray<byte>>.Empty.Add("src/example.cs", [0]);
    var fixedFiles = baseFiles.SetItem("src/example.cs", [1]);
    EngineeringBuildJob? buildJob = null;
    var runs = new List<(ScheduledWork Work, EngineeringWorkflowStep Step, EngineeringWorkflowAction Action)>();
    foreach (var mode in Enum.GetValues<WorkflowMode>())
    {
        var work = new ScheduledWork(Guid.NewGuid(), "fixture", scope.Task, null, "fixture", scope.Revision,
            ExecutionFunding.Local, [new(output, 32)], store.Now);
        var rule = new StepInputRequirement(mode == WorkflowMode.Assist ? "engineer-direction" : "acceptance",
            "Should empty input be accepted?", TimeSpan.FromMinutes(20), [new(ContextOrigin.OwnerDecision, "question-answer")], ["yes"]);
        var step = new EngineeringWorkflowStep(new(1, "profile-v1", mode.ToString(), mode,
            [WorkflowBoundary.Enqueue, WorkflowBoundary.Resume, WorkflowBoundary.Dispatch, WorkflowBoundary.Retry, WorkflowBoundary.PreparePublication], [rule]),
            Set("repo"), ImmutableHashSet<ManagedToolGrant>.Empty, Set("fixture"),
            ImmutableHashSet<ToolIsolationGuarantee>.Empty, 32, 20, Set("unit"));
        var action = new EngineeringWorkflowAction(mode, "fixture", ExecutionMode.PureInference, Set("repo"),
            ImmutableHashSet<ManagedToolGrant>.Empty, mode == WorkflowMode.Build ? Set("unit") : Set(),
            32, mode == WorkflowMode.Build, false);
        if (mode == WorkflowMode.Build)
        {
            buildJob = new(work.Id, task.Revision, bases, baseFiles, fixedFiles, Set("unit"), TimeSpan.FromSeconds(10));
            action = action with { BuildInputDigest = EngineeringBuild.InputDigest(buildJob) };
        }
        runs.Add((work, step, action));
        workflowPlans.Proposals.Add(work.Id, new(work, step, action, []));

        estimate.Quote = new("fixture-v1", store.Now, store.Now.AddMinutes(10), 5, true);
        Check((await admission.EnqueueAsync(workspace, task.Id, requester, work, step,
            action with { Mode = mode == WorkflowMode.Build ? WorkflowMode.Analyze : WorkflowMode.Build }, [])).Status ==
            SchedulingStatus.Denied);
        var submission = mode == WorkflowMode.Build
            ? await admission.EnqueueAsync(workspace, task.Id, requester, work, step, action, [])
            : await workflow.SubmitAsync(workspace, task.Id, requester, work.Id, mode, default);
        Check(submission.Job?.State == ScheduledState.AwaitingClarification);
    }

    const string analysis = """
        {"findings":["Empty input fails"],"breakdown":["Parse the empty value"],"reproduction":["Submit empty input"],
         "acceptance":["Empty input returns success"],"risks":["Validation drift"],
         "automationVersusAssistance":"Automate input checks and ask an engineer about compatibility."}
        """;
    const string assistance = """{"nextAction":"Confirm compatibility before changing empty input","risks":[]}""";
    Check(EngineeringModeOutput.Parse(WorkflowMode.Analyze, analysis) is EngineeringModeOutput.Analysis);
    Check(EngineeringModeOutput.Parse(WorkflowMode.Assist, assistance) is EngineeringModeOutput.Assistance);
    Check(EngineeringModeOutput.Parse(WorkflowMode.Analyze, assistance) is null);
    Check(EngineeringModeOutput.Parse(WorkflowMode.Assist, analysis) is null);
    Check(EngineeringModeOutput.Parse(WorkflowMode.Build, analysis) is null);
    Check(EngineeringModeOutput.Parse(WorkflowMode.Assist,
        """{"nextAction":"fixture","risks":[],"edits":["bad"]}""") is null);

    var build = runs.Single(run => run.Action.Mode == WorkflowMode.Build);
    var analyze = runs.Single(run => run.Action.Mode == WorkflowMode.Analyze);
    Check((await admission.EnqueueAsync(workspace, task.Id, requester, analyze.Work, build.Step, build.Action, [])).Status ==
        SchedulingStatus.Conflict);
    var buildQuestion = (await scheduler.ReadAsync()).Clarifications.Last(e => e.JobId == build.Work.Id);
    Check((await store.TransactAsync(tx => tx.AnswerQuestion(build.Work.Id, buildQuestion.Version, scope, admin,
        new Dictionary<string, string> { ["acceptance"] = "yes" }))).Status == SchedulingStatus.Denied);
    Check((await store.TransactAsync(tx => tx.AnswerQuestion(build.Work.Id, buildQuestion.Version, scope, requester,
        new Dictionary<string, string> { ["acceptance"] = "yes" }))).Status == SchedulingStatus.Applied);
    Check((await scheduler.ReadAsync()).Jobs.Count(job => job.State == ScheduledState.AwaitingClarification) == 2);
    await GeneratedBuildChecks.CheckPumpFairnessAsync(store, build.Work.Id, analyze.Work.Id, requester, estimate, workflowPlans);
    await GeneratedBuildChecks.CheckParentFenceAsync(store, build.Work, analyze.Step, analyze.Action, estimate,
        registry, workspace, task.Id, requester);
    var assist = runs.Single(run => run.Action.Mode == WorkflowMode.Assist);
    var assistQuestion = (await scheduler.ReadAsync()).Clarifications.Last(e => e.JobId == assist.Work.Id);
    Check((await store.TransactAsync(tx => tx.AnswerQuestion(assist.Work.Id, assistQuestion.Version, scope, requester,
        new Dictionary<string, string> { ["engineer-direction"] = "yes" }))).Status == SchedulingStatus.Applied);
    var savedDirection = (await scheduler.ReadAsync()).Clarifications.Last(e => e.JobId == assist.Work.Id);
    Check(savedDirection.Kind == ClarificationEventKind.Answered && savedDirection.Actor == requester &&
        savedDirection.Inputs.Evidence.Single().Provenance.ContentVersion == assistQuestion.Id.ToString("N"));
    Check((await scheduler.ReadAsync()).Jobs.Single(job => job.Work.Id == analyze.Work.Id).State ==
        ScheduledState.AwaitingClarification);


    async Task<SchedulingResult> AdmitBuild(EngineeringWorkflowAction action, ScheduledWork work) =>
        await admission.EnqueueAsync(workspace, task.Id, requester, work, build.Step, action, []);
    var denied = build.Work with { Id = Guid.NewGuid() };
    backend.ContainmentApproved = false;
    Check((await AdmitBuild(build.Action, denied)).Status == SchedulingStatus.Denied);
    backend.ContainmentApproved = true;
    Check((await AdmitBuild(build.Action with { Egress = Set("unexpected") }, denied)).Status == SchedulingStatus.Denied);
    Check((await AdmitBuild(build.Action with { Publishes = true }, denied)).Status == SchedulingStatus.Denied);
    Check((await admission.EnqueueAsync(workspace, task.Id, requester, denied,
        build.Step with { InferenceRecipients = Set() }, build.Action, [])).Status == SchedulingStatus.Denied);
    Check((await AdmitBuild(build.Action, denied with { ProviderId = "unapproved" })).Status == SchedulingStatus.Denied);
    estimate.Quote = null;
    Check((await AdmitBuild(build.Action, denied)).Reason == SchedulingReason.MissingEstimate);
    Check((await scheduler.ReadAsync()).Jobs.All(job => job.Work.Id != denied.Id) && acquisitions == 0);

    var lease = await scheduler.AcquireAsync(build.Work.Id, "fixture-worker", Guid.NewGuid(), TimeSpan.FromMinutes(1));
    Check(lease.Status == SchedulingStatus.Applied);
    Check(await store.TransactAsync(tx => tx.ReadMemberCredit(workspace, requester, requester)) is { ReservedUsd: 5 });
    var lowCredit = new MemberCreditCommand(Guid.NewGuid(), MemberCreditChange.SetCeiling, 4, "Synthetic fixture");
    Check(await store.TransactAsync(tx => tx.ChangeMemberCredit(workspace, admin, requester, lowCredit)) ==
        SchedulingStatus.Applied);
    store = new FixtureStore { Now = store.Now.AddMinutes(2), Snapshot = await scheduler.ReadAsync() };
    scheduler = new DurableScheduling(store);
    Check(await scheduler.RecoverAsync() == 1);
    Check((await scheduler.ReadAsync()).Jobs.Single(job => job.Work.Id == build.Work.Id).State == ScheduledState.Queued);
    Check((await scheduler.AcquireAsync(build.Work.Id, "fixture-worker", Guid.NewGuid(), TimeSpan.FromMinutes(1))).Reason ==
        SchedulingReason.CapacityExhausted);
    Check((await scheduler.ReadAsync()).Reservations.All(row => row.Held == 0) && acquisitions == 0);

    var job = buildJob ?? throw new InvalidOperationException("Build fixture is missing.");
    var plans = new FixtureBuildPlans(new(job, build.Step, build.Action));
    var candidates = new FixtureCandidates();
    var execution = new ScheduledEngineeringBuild(scheduler, backend, plans, candidates, registry);
    Check((await execution.RunAsync(build.Work, "fixture-worker", default)).Reason == SchedulingReason.NotEligible);
    Check(backend.Invocations == 0 && candidates.Candidate is null);

    var liftCeiling = lowCredit with { Operation = Guid.NewGuid(), Usd = null };
    Check(await store.TransactAsync(tx => tx.ChangeMemberCredit(workspace, admin, requester, liftCeiling)) ==
        SchedulingStatus.Applied);
    var invalid = job with { CandidateFiles = fixedFiles.Add("../outside", [0]) };
    Check(await EngineeringBuild.RunAsync(backend, invalid, _ => Task.FromResult(true), default) is null);
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    Check(await EngineeringBuild.RunAsync(backend, job, _ => Task.FromResult(true), cancelled.Token) is null);
    Check(await EngineeringBuild.RunAsync(backend, job, _ => Task.FromResult(false), default) is null);
    Check(backend.Invocations == 0);
    using var midRun = new CancellationTokenSource();
    backend.AfterStart = midRun.Cancel;
    try
    {
        await EngineeringBuild.RunAsync(backend, job, _ => Task.FromResult(true), midRun.Token);
        Check(false);
    }
    catch (OperationCanceledException) when (midRun.IsCancellationRequested) { }
    backend.AfterStart = null;

    plans.Current = false;
    Check((await execution.RunAsync(build.Work, "fixture-worker", default)).Reason == SchedulingReason.WorkUnavailable);
    plans.Current = true;
    var original = plans.Plan;
    plans.Plan = original with { Job = job with { BaseRevisions = job.BaseRevisions.SetItem("repo", new string('b', 40)) } };
    Check((await execution.RunAsync(build.Work, "fixture-worker", default)).Reason == SchedulingReason.WorkUnavailable);
    plans.Plan = original;
    var checkpointCalls = 0;
    Check(await EngineeringBuild.RunAsync(backend, job, _ => Task.FromResult(++checkpointCalls < 3), default) is null);
    backend.Results = [new("unit", 1)];
    var completed = await execution.RunAsync(build.Work, "fixture-worker", default);
    Check(completed is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Completed });
    var accepted = await candidates.ReadAcceptedAsync(await scheduler.ReadAsync(), job.Run, default);
    Check(accepted is not null && accepted.ChangedFiles.SequenceEqual(["src/example.cs"]) &&
        accepted.RevisionsMatch(job.Run, job.TaskRevision, job.BaseRevisions) &&
        accepted.Checks.Single().Outcome == EngineeringCheckOutcome.Failed && !accepted.RequiredChecksPassed(job.Checks));
    var completedCheckpoint = (await scheduler.ReadAsync()).Clarifications.Last(entry => entry.JobId == job.Run);
    Check(!await store.TransactAsync(tx => tx.CanPreparePublication(job.Run, completed.Job!.Version,
        completedCheckpoint.Inputs, requester)));
    Check(acquisitions == 0);

    var incomplete = await EngineeringBuild.RunAsync(backend,
        job with { Checks = Set("unit", "integration") }, _ => Task.FromResult(true), default);
    Check(incomplete?.Checks.Single(check => check.Name == "integration").Outcome == EngineeringCheckOutcome.Incomplete);
    Check(incomplete?.RequiredChecksPassed(Set("integration")) == false);

    var candidate = EngineeringCandidate.Capture(build.Work.Id, task.Revision, bases, ["src/example.cs"],
        "abc"u8, [new("unit", 1), new("integration", null)], []);
    Check(candidate.DiffDigest == "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD");
    Check(candidate.RevisionsMatch(build.Work.Id, task.Revision, bases));
    Check(!candidate.RevisionsMatch(build.Work.Id, "superseded", bases));
    Check(!candidate.RevisionsMatch(build.Work.Id, task.Revision, bases.SetItem("repo", "base-v2")));
    Check(candidate.Checks[0].Outcome == EngineeringCheckOutcome.Failed);
    Check(candidate.Checks[1].Outcome == EngineeringCheckOutcome.Incomplete);
    Check(!candidate.RequiredChecksPassed(Set("unit")) && !candidate.RequiredChecksPassed(Set("integration")));

    var resumed = new EngineeringWorkflowService(store, new FixtureExecutionPersistence(), registry, estimate,
        workflowPlans, new FixtureClock(store.Now));
    var noAuthority = await resumed.ContinueAsync(workspace, task.Id, admin, assist.Work.Id, default);
    Check(noAuthority.Status.Status == SchedulingStatus.NotFound && acquisitions == 0);
    workflowPlans.ObservedAt = store.Now;
    workflowPlans.AssistOutput = assistance;
    workflowPlans.AnalyzeOutput = analysis;
    var assistanceRun = await resumed.ContinueAsync(workspace, task.Id, requester, assist.Work.Id, default);
    Check(assistanceRun.Output is EngineeringModeOutput.Assistance && acquisitions == 1);
    var stillPaused = await resumed.ContinueAsync(workspace, task.Id, requester, analyze.Work.Id, default);
    Check(stillPaused.Output is null && stillPaused.Status.Job?.State == ScheduledState.AwaitingClarification);
    var analyzeQuestion = (await scheduler.ReadAsync()).Clarifications.Last(e => e.JobId == analyze.Work.Id);
    Check((await store.TransactAsync(tx => tx.AnswerQuestion(analyze.Work.Id, analyzeQuestion.Version, scope,
        requester, new Dictionary<string, string> { ["acceptance"] = "yes" }))).Status == SchedulingStatus.Applied);
    var analysisRun = await resumed.ContinueAsync(workspace, task.Id, requester, analyze.Work.Id, default);
    Check(analysisRun.Output is EngineeringModeOutput.Analysis && acquisitions == 1);

    var cancelledRun = Guid.NewGuid();
    var cancelledWork = analyze.Work with { Id = cancelledRun };
    workflowPlans.Proposals.Add(cancelledRun, new(cancelledWork, analyze.Step, analyze.Action, []));
    estimate.Quote = new("fixture-v1", store.Now, store.Now.AddMinutes(10), 5, true);
    Check((await resumed.SubmitAsync(workspace, task.Id, requester, cancelledRun, WorkflowMode.Analyze, default))
        .Job?.State == ScheduledState.AwaitingClarification);
    Check((await resumed.CancelAsync(workspace, task.Id, admin, cancelledRun, default)).Status == SchedulingStatus.NotFound);
    Check((await resumed.CancelAsync(workspace, task.Id, requester, cancelledRun, default)).Job?.State == ScheduledState.Cancelled);
    Check((await resumed.ContinueAsync(workspace, task.Id, requester, cancelledRun, default)).Output is null &&
        acquisitions == 1);
}

static async Task Converse()
{
    const string model = "fixture.text-v1:0";
    var attempts = 0;
    using var provider = new BedrockConverseProvider("us-east-1", model, 32, 12, TimeSpan.FromSeconds(5),
        new FixtureTransport(async (request, token) =>
        {
            attempts++;
            Check(request.Method == HttpMethod.Post);
            Check(request.RequestUri!.Host == "bedrock-runtime.us-east-1.amazonaws.com");
            Check(Uri.UnescapeDataString(request.RequestUri.AbsolutePath) == "/model/" + model + "/converse");
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Check(body.RootElement.GetProperty("inferenceConfig").GetProperty("maxTokens").GetInt32() == 12);
            Check(!body.RootElement.TryGetProperty("toolConfig", out _));
            return new(HttpStatusCode.OK) { Content = new StringContent("""
                {"output":{"message":{"role":"assistant","content":[{"text":"Synthetic result"}]}},
                 "stopReason":"end_turn","usage":{"inputTokens":7,"outputTokens":3,"totalTokens":10}}
                """) };
        }));
    var result = await provider.ExecuteAsync(ExecutionRequest.ForPureInference("synthetic", model));
    Check(result is { Status: ExecutionStatus.Succeeded, Usage.TotalTokens: 10,
        SessionId: null, AdditionalUsageCreditsConsumed: null });
    Check(provider.Capabilities is { Funding: ExecutionFunding.MeteredMonetary,
        MonetaryCostReporting: CapabilitySupport.Unknown });
    Check((await provider.ExecuteAsync(new("fixture", model, null, null))).Status ==
        ExecutionStatus.UnsupportedExecutionMode);
    Check((await provider.ExecuteAsync(ExecutionRequest.ForPureInference("fixture", "other"))).Status ==
        ExecutionStatus.PolicyUnavailable);
    Check((await provider.ExecuteAsync(ExecutionRequest.ForPureInference(new string('é', 17), model))).Status ==
        ExecutionStatus.PolicyUnavailable && attempts == 1);

    using var denied = new BedrockConverseProvider("us-east-1", model, 32, 12, TimeSpan.FromSeconds(5),
        new FixtureTransport((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
        { Content = new StringContent("synthetic diagnostic payload") })));
    Check(await denied.ExecuteAsync(ExecutionRequest.ForPureInference("fixture", model)) is
        { Status: ExecutionStatus.AuthenticationUnavailable, FinalResponse: null, Usage: null });
    using var overflow = new BedrockConverseProvider("us-east-1", model, 32, 12, TimeSpan.FromSeconds(5),
        new FixtureTransport((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {"output":{"message":{"role":"assistant","content":[{"text":"Too many tokens"}]}},
                 "stopReason":"end_turn","usage":{"inputTokens":7,"outputTokens":13,"totalTokens":20}}
                """)
        })));
    Check(await overflow.ExecuteAsync(ExecutionRequest.ForPureInference("fixture", model)) is
        { Status: ExecutionStatus.InvalidOutput, FinalResponse: null });
    using var timeout = new BedrockConverseProvider("us-east-1", model, 32, 12, TimeSpan.FromSeconds(5),
        new FixtureTransport(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        }));
    Check((await timeout.ExecuteAsync(ExecutionRequest.ForPureInference("fixture", model,
        TimeSpan.FromMilliseconds(25)))).Status == ExecutionStatus.TimedOut);
}

static ImmutableHashSet<string> Set(params string[] values) => values.ToImmutableHashSet(StringComparer.Ordinal);

static void Check(bool value, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
{
    if (!value) throw new InvalidOperationException($"T04 fixture failure at line {line}.");
}

sealed class FixtureEstimate : IEngineeringWorkflowEstimate
{
    public MemberUsageQuote? Quote { get; set; }
    public MemberUsageQuote? Find(ScheduledWork work) => Quote;
}

sealed class FixtureStore : IAtomicSchedulingStorage, IDispatchHandoffStorage
{
    private readonly object transactionGate = new();
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public SchedulingSnapshot Snapshot { get; set; } = SchedulingSnapshot.Empty;
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        lock (transactionGate)
        {
            var transaction = new SchedulingTransaction(Snapshot, Now);
            var result = transition(transaction);
            Snapshot = transaction.Snapshot;
            return Task.FromResult(result);
        }
    }
    public Task<Task<T>?> BeginDispatchHandoffAsync<T>(LeaseIdentity lease, Guid dispatch,
        Func<CancellationToken, Task<T>> begin, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (transactionGate)
        {
            token.ThrowIfCancellationRequested();
            var authority = new SchedulingTransaction(Snapshot, Now);
            return Task.FromResult(authority.MayBeginProviderHandoff(lease, dispatch) ? begin(token) : null);
        }
    }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default)
    {
        lock (transactionGate) return Task.FromResult(Snapshot);
    }
}

sealed class FixtureTransport(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        send(request, cancellationToken);
}


sealed class FixtureBuildBackend : IEngineeringBuildBackend
{
    public bool ContainmentApproved { get; set; } = true;
    public int Invocations { get; private set; }
    public Action? AfterStart { get; set; }
    public ImmutableArray<EngineeringCheckEvidence> Results { get; set; } = [];
    public bool SupportsChecks(ImmutableHashSet<string> checks) => checks.All(name => name is "unit" or "integration");
    public async Task<ImmutableArray<EngineeringCheckEvidence>> ExecuteAsync(EngineeringBuildJob job,
        Func<CancellationToken, Task<bool>> checkpoint, CancellationToken cancellationToken)
    {
        if (!await checkpoint(cancellationToken)) return [];
        Invocations++;
        AfterStart?.Invoke();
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

sealed class FixtureCandidates : IEngineeringCandidateStore
{
    public EngineeringCandidate? Candidate { get; private set; }
    public Task<string> StageAsync(EngineeringCandidate candidate, CancellationToken token)
    {
        Candidate = candidate;
        return Task.FromResult("t04-candidate:fixture");
    }

    public Task<EngineeringCandidate?> ReadAcceptedAsync(SchedulingSnapshot snapshot, Guid run, CancellationToken token) =>
        Task.FromResult(snapshot.Settlements.Any(row => row.Evidence.JobId == run &&
            row.Evidence.EvidenceReference == "t04-candidate:fixture") ? Candidate : null);
}
