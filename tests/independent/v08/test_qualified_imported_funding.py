"""Run funded imported GitHub Builds against synthetic dedicated sender endpoints."""
from datetime import datetime, timedelta, timezone
import importlib.util
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
import re
from pathlib import Path
import signal
import ssl
import subprocess
import threading
import time
import traceback
import unittest
from unittest.mock import patch
import uuid

spec = importlib.util.spec_from_file_location("qualified_imported_runtime",
    Path(__file__).with_name("test_qualified_imported_runtime.py"))
local = importlib.util.module_from_spec(spec)
spec.loader.exec_module(local)

wire = local.wire
journey = local.journey
AMOUNT = 0.025

# Reuse the GitHub, Git, Docker, PostgreSQL and export driver from the local
# test. Only the synthetic source permission, funded setup and stop point differ.
DRIVER = local.DRIVER_SOURCE.replace(
    'if (!WorkSourceConfiguration.SelectMacTlsBackend(Environment.GetEnvironmentVariable))',
    'AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);\n'
    'if (!WorkSourceConfiguration.SelectMacTlsBackend(Environment.GetEnvironmentVariable))',
).replace(
    'catalog.EnableQualifiedSourceFixture();',
    '''
// Test-only permission for the synthetic Git origin. Production's fixture
// entry point continues to require exclusively zero-cost loopback providers.
typeof(StockEngineeringCatalog).GetField("qualifiedSourceFixture",
    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(catalog, true);
''',
).replace(
    'catalog.Register(registry, null, artifacts);',
    'catalog.Register(registry, null, artifacts, store, Guid.Parse(Env("FIXTURE_DEPLOYMENT")));',
).replace(
    'Guid.NewGuid(), "Qualified fixture",',
    'Guid.NewGuid(), $"Qualified fixture {Guid.NewGuid():N}",',
).replace(
    'var recovery = catalog.ConfigureLocalBuild',
    '''var draftArtifacts = new StockDraftArtifacts(catalog, artifacts);
using var publisher = Environment.GetEnvironmentVariable("FIXTURE_PUBLICATION_FILE") is { } publicationFile
    ? StockDraftPublication.Create(publicationFile, Env("FIXTURE_PUBLICATION_SHA256"), catalog, draftArtifacts, null,
        rehearsalDatabase: true) : null;
var recovery = catalog.ConfigureLocalBuild''',
).replace(
    'controls: catalog.Controls, outputs: outputs);',
    'controls: catalog.Controls, outputs: outputs, publisher: publisher, gitReviews: publisher is null ? null : draftArtifacts);',
).replace(
    'static bool Current() => true;',
    '''static bool Current() => Environment.GetEnvironmentVariable("FIXTURE_PUBLICATION_WITHDRAWN_FILE") is not { } withdrawn ||
    !File.Exists(withdrawn);''',
).replace(
    'var reviewed = await catalog.ReadLocalVerifiedBuildAsync',
    '''if (action == "verify-no-draft")
{
    var intent = acquisition.Intent;
    Require(await workflow.PrepareDraftAsync(workspaceId, intent.Task, actor, intent.Run, ct) is null,
        "a candidate without passing local verification cannot prepare a draft");
    var approval = await workflow.ApproveDraftAsync(workspaceId, intent.Task, actor, intent.Run, new string('A', 64), Current, ct);
    Require(approval.Status is SchedulingStatus.Denied or SchedulingStatus.Conflict or SchedulingStatus.NotFound,
        "a candidate without passing local verification cannot acquire publication approval");
    return 0;
}
if (action is "manifest" or "approve-draft" or "publish-draft" or "reconcile-draft")
{
    Require(publisher is not null, "load the pinned synthetic SCM publisher");
    if (Environment.GetEnvironmentVariable("FIXTURE_STOP_PUBLICATION") == "1")
        catalog.Controls.StopPublication();
    var intent = acquisition.Intent;
    if (action == "manifest")
    {
        var manifest = await workflow.PrepareDraftAsync(workspaceId, intent.Task, actor, intent.Run, ct);
        Require(manifest is not null, "materialize the exact independently verified candidate");
        Console.WriteLine(JsonSerializer.Serialize(new { Digest = manifest!.Seal(), manifest.Git.CandidateCommit,
            manifest.Git.CandidateTree }));
    }
    else
    {
        var digest = Env("FIXTURE_REVIEWED_DRAFT");
        if (action == "approve-draft")
        {
            var approval = await workflow.ApproveDraftAsync(workspaceId, intent.Task, actor, intent.Run, digest, Current, ct);
            Console.WriteLine(JsonSerializer.Serialize(new { Status = approval.Status.ToString() }));
        }
        else
        {
            var result = action == "publish-draft"
                ? await workflow.PublishApprovedAsync(workspaceId, intent.Task, actor, intent.Run, digest, Current, ct)
                : await workflow.ReconcilePublicationAsync(workspaceId, intent.Task, actor, intent.Run, digest, Current, ct);
            var state = await store.ReadBuildStageClockAsync(intent, ct);
            Console.WriteLine(JsonSerializer.Serialize(new { Status = result.State.ToString(), Lifecycle = state?.State.ToString(),
                Reason = result.BuildReason?.ToString() }));
        }
    }
    return 0;
}
var reviewed = await catalog.ReadLocalVerifiedBuildAsync''',
).replace(
    'var profile = await store.SaveEngineeringCodeProfileAsync',
    '''
    if (Environment.GetEnvironmentVariable("FIXTURE_LIFECYCLE") == "1")
    {
        var localSlot = await store.TransactAsync(tx => tx.Configure(new(Guid.Parse("918621be-031d-46b7-8160-6b083552acb1"), CapacityScope.Global,
            null, new(ResourceKind.LocalComputeSlots), 1)), ct);
        Require(localSlot.Status is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied,
            "configure an independent installation verification slot");
    }
    if (Env("FIXTURE_FUNDING") == "MeteredMonetary")
    {
        var setup = await store.TransactAsync(tx => tx.Configure(new(Guid.NewGuid(), CapacityScope.Project,
            CapacityDefinition.WorkspaceFundingScope(workspaceId), new(ResourceKind.MonetarySpend, "USD"), .1m)), ct);
        Require(setup.Status == SchedulingStatus.Applied, "configure exact workspace run ceiling");
    }
    var profile = await store.SaveEngineeringCodeProfileAsync''',
).replace(
    '    var (returned, _) = await workflow.ContinueAsync',
    '''
    if (Env("FIXTURE_FUNDING") == "MeteredMonetary")
    {
        var duplicate = await SubmitCompetingBuild(task, "same-task duplicate");
        Require(duplicate is { Status: SchedulingStatus.Denied, Reason: SchedulingReason.TaskExecutionConflict,
            Job: null, RefusedResource: null }, "refuse duplicate execution independently of capacity");

        var issue = task.Issue ?? throw new InvalidOperationException("read imported issue fixture");
        var secondIssue = issue with { Id = "700002", Key = "700002" };
        var inserted = await store.TransactAsync(tx => tx.ApplyWorkSourcePage(scope, admin,
            tx.ReadWorkSource(scope, admin)!.Version, new([issue, secondIssue]), clock.GetUtcNow(), null), ct);
        Require(inserted == SchedulingStatus.Applied, "import a distinct task in the same funding scope");
        var secondTask = await store.TransactAsync(tx => tx.ReadBacklog(workspaceId, actor, Guid.Empty, 20)!
            .Value.Single(item => item.Source == scope && item.Issue?.Id == secondIssue.Id), ct);
        Require(secondTask.Id != task.Id, "use a distinct imported task");
        var refused = await SubmitCompetingBuild(secondTask, "distinct-task monetary capacity");
        Require(refused is { Status: SchedulingStatus.Denied, Reason: SchedulingReason.CapacityExhausted,
            RefusedResource.Kind: ResourceKind.MonetarySpend }, "reserve all four paid stages at admission");

        async Task<SchedulingResult> SubmitCompetingBuild(BacklogItem item, string scenario)
        {
            var competing = await store.CreateEngineeringRunIntentAsync(workspaceId, actor,
                new(Guid.NewGuid(), project, saved.Id, saved.Revision, WorkflowMode.Build, item.Id, item.Revision, null),
                Resolve, Current, ct);
            var other = competing.Intent ?? throw new InvalidOperationException($"register {scenario}");
            var otherSource = await capture.CaptureRemoteAsync(other, allowLoopbackFixture: true, _ => Task.FromResult(true), ct)
                ?? throw new InvalidOperationException($"capture {scenario}");
            var sealedOther = await store.SealEngineeringSourceAsync(other, otherSource, ResolveForProject, Current, ct)
                ?? throw new InvalidOperationException($"seal {scenario}");
            return await workflow.SubmitIntentAsync(other, sealedOther, Resolve, Current, ct);
        }
    }
    if (intent.Policy.BuildPolicy is not null) return 76; // Restart once before the first author dispatch.
    var (returned, _) = await workflow.ContinueAsync''',
).replace(
    '    throw new InvalidOperationException($"Fixture failed at author interruption',
    '''
    if (Env("FIXTURE_FUNDING") == "MeteredMonetary" && (returned.Status == SchedulingStatus.Deferred ||
        returned.Job?.State == ScheduledState.ReconciliationRequired))
        return 73; // Author debit is intentionally withheld until the next process.
    throw new InvalidOperationException($"Fixture failed at author interruption''',
).replace(
    '    await backlog.InitializeAsync(ct);',
    '''    await backlog.InitializeAsync(ct);
    if (Environment.GetEnvironmentVariable("FIXTURE_REVIEW_RECOVERY") == "1")
    {
        var promotion = await store.TransactAsync(tx => tx.ChangeMembership(workspaceId, admin, actor,
            tx.FindMembership(workspaceId, actor)!.Revision, MembershipChange.ChangeRole, WorkspaceRole.Administrator), ct);
        Require(promotion == SchedulingStatus.Applied, "enrol the synthetic requester as a recovery administrator before admission");
    }''',
).replace(
    '''    async Task<bool> Authorized(CancellationToken token) =>
        (await store.ReadEngineeringSourceAcquisitionAsync(workspaceId, actor, operation, ResolveForProject, Current, token))?.Intent == intent;
    var captureAuthority = await store.ReadEngineeringSourceAcquisitionAsync(workspaceId, actor, operation, ResolveForProject, Current, ct)
        ?? throw new InvalidOperationException("read pinned source capture authority");
    using var captureLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
    if (captureAuthority.CaptureTimeRemaining is { } captureBudget)
    {
        Require(captureBudget > TimeSpan.Zero, "source capture before its pinned deadline");
        captureLifetime.CancelAfter(captureBudget);
    }
    var captured = await capture.CaptureRemoteAsync(intent, allowLoopbackFixture: true, Authorized, captureLifetime.Token,
        captureAuthority.Instruction)
        ?? throw new InvalidOperationException("capture pinned remote Git");
    var source = await store.SealEngineeringSourceAsync(intent, captured, ResolveForProject, Current, ct)
        ?? throw new InvalidOperationException("seal pinned remote Git");''',
    '''    var capturedSource = await CaptureExactAsync(intent);
    if (Environment.GetEnvironmentVariable("FIXTURE_EXPECT_CAPTURE_TIMEOUT") == "1")
    {
        Require(capturedSource is null && (await store.ReadEngineeringSourceAcquisitionAsync(workspaceId, actor, operation,
            ResolveForProject, Current, ct)) is { Baseline: null }, "expired capture leaves no sealed source");
        return 81;
    }
    var source = capturedSource ?? throw new InvalidOperationException("Fixture failed at capture and seal pinned remote Git");''',
).replace(
    'var acquisition = await store.ReadEngineeringSourceAcquisitionAsync',
    '''if (action == "legacy-progress")
{
    var task = Guid.Parse(Env("FIXTURE_MIGRATED_TASK"));
    var run = Guid.Parse(Env("FIXTURE_MIGRATED_RUN"));
    var originalDispatch = Guid.Parse(Env("FIXTURE_MIGRATED_AUTHOR"));
    var presented = await workflow.ReadGraphPresentationAsync(workspaceId, task, actor, run, ct);
    Require(presented is { Binding.BuildVersion: 1, Value.Lifecycle: { State: "Blocked", Stage: "Author",
        ReasonCode: "LegacyStateUnclassified", RunDeadline: null, StageDeadline: null, ApprovalDeadline: null } } &&
        presented.Value.Stages.Any(stage => stage.Role == "author" && stage.TerminalConfirmed &&
            stage.Dispatch == originalDispatch && stage.Settlement is not null) &&
        await workflow.ReadGraphPresentationAsync(workspaceId, task, Guid.NewGuid(), run, ct) is null,
        "read migrated history and its original settled author through the authorized graph without a new policy");
    var continuation = await workflow.ContinueAsync(workspaceId, task, actor, run, ct, Current);
    var outsider = await workflow.ContinueAsync(workspaceId, task, Guid.NewGuid(), run, ct, Current);
    Require(continuation is { Status: { Status: SchedulingStatus.Deferred, BuildReason: BuildReasonCode.LegacyStateUnclassified },
            Output: null } && outsider.Status.BuildReason != BuildReasonCode.LegacyStateUnclassified,
        "block new execution for a migrated run without disclosing its state to an unrelated principal");
    return 0;
}
var acquisition = await store.ReadEngineeringSourceAcquisitionAsync''',
).replace(
    'var baseline = acquisition.Baseline ?? throw new InvalidOperationException("read sealed source for export");',
    '''if (action == "capture-retry")
{
    Require(acquisition.Baseline is null, "resume the same unsealed operation");
    var source = await CaptureExactAsync(acquisition.Intent);
    Require(source is not null, "retry and seal the original operation");
    var replay = await store.SealEngineeringSourceAsync(acquisition.Intent, source!, ResolveForProject, Current, ct);
    Require(replay == source, "repeat sealing retains the exact original source identity");
    Console.WriteLine(JsonSerializer.Serialize(new { Digest = source!.Digest, source.Run }));
    return 0;
}
var baseline = acquisition.Baseline ?? throw new InvalidOperationException("read sealed source for export");

async Task<EngineeringSourceBaseline?> CaptureExactAsync(EngineeringRunIntent intent)
{
    var authority = await store.ReadEngineeringSourceAcquisitionAsync(workspaceId, actor, intent.Operation, ResolveForProject, Current, ct)
        ?? throw new InvalidOperationException("read pinned source capture authority");
    async Task<bool> Authorized(CancellationToken token) =>
        (await store.ReadEngineeringSourceAcquisitionAsync(workspaceId, actor, intent.Operation, ResolveForProject, Current, token))?.Intent == intent;
    using var captureLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
    if (authority.CaptureTimeRemaining is { } captureBudget)
    {
        Require(captureBudget > TimeSpan.Zero, "source capture before its pinned deadline");
        captureLifetime.CancelAfter(captureBudget);
    }
    try
    {
        var captured = await capture.CaptureRemoteAsync(intent, allowLoopbackFixture: true, Authorized, captureLifetime.Token,
            authority.Instruction);
        return captured is null ? null : await store.SealEngineeringSourceAsync(intent, captured, ResolveForProject, Current, ct);
    }
    catch (OperationCanceledException) when (captureLifetime.IsCancellationRequested && !ct.IsCancellationRequested)
    {
        return null;
    }
}''',
).replace(
    'IEngineeringOutputStore outputs = action == "execute"',
    'IEngineeringOutputStore outputs = action is "execute" or "author" or "interrupt-settled-review"',
).replace(
    'new StopAfterSettledOutput(artifacts)',
    'new StopAfterSettledOutput(artifacts, action == "interrupt-settled-review")',
).replace(
    'sealed class StopAfterSettledOutput(IEngineeringOutputStore inner)',
    'sealed class StopAfterSettledOutput(IEngineeringOutputStore inner, bool reviewerOnly)',
).replace(
    'if (output is not null) Environment.Exit(73);',
    '''if (output is not null)
        {
            if (!reviewerOnly) Environment.Exit(73);
            using var document = JsonDocument.Parse(output);
            if (document.RootElement.TryGetProperty("disposition", out _)) Environment.Exit(83);
        }''',
).replace(
    'if (action == "resume")',
    '''if (action == "author")
{
    var intent = acquisition.Intent;
    var (returned, _) = await workflow.ContinueAsync(workspaceId, intent.Task, actor, intent.Run, ct, Current);
    if (returned.Reason == SchedulingReason.UncertainDispatch || returned.Job?.State == ScheduledState.ReconciliationRequired)
        return 78;
    throw new InvalidOperationException($"Fixture failed at author restart ({returned.Status}/{returned.Reason})");
}
if (action == "resume")''',
).replace(
    'if (action == "resume")',
    '''if (Environment.GetEnvironmentVariable("FIXTURE_VERIFY_WITHOUT_INFERENCE") is { } expiredProvider)
{
    Require(!registry.ListEnabled().Any(item => item.Capabilities.ProviderId == expiredProvider),
        "restart verification with the expired provider absent from enabled routes");
    catalog.Controls.DisableProvider(expiredProvider);
}
if (action == "resume")''',
).replace(
    'if (action == "resume")',
    '''if (action == "recover-stage")
{
    var intent = acquisition.Intent;
    var parent = await store.ReadEngineeringRunAsync(intent.Run, ct);
    var checkpoint = parent.Current ?? throw new InvalidOperationException("read exact recovery parent");
    var role = (await store.ReadBuildStageClockAsync(intent, ct))?.Stage switch
    {
        BuildStage.Author => "author",
        BuildStage.Review => "review",
        BuildStage.AuthorRevision => "author-revision",
        BuildStage.ReviewRevision => "review-revision",
        _ => throw new InvalidOperationException("find interrupted stage"),
    };
    var original = await store.ReadPriorStageAsync($"v02-stage:{intent.Run:N}:{checkpoint.Id:N}:{role}:", ct)
        ?? throw new InvalidOperationException("read original attempt");
    var predecessor = await store.ReadEngineeringRunAsync(original.Job, ct);
    Require(predecessor.Job is { State: ScheduledState.ReconciliationRequired, TerminalConfirmed: false },
        "retain the original uncertain attempt");
    var pending = predecessor.Job!;
    var attempt = predecessor.Current?.Inputs.BuildAttempt ?? throw new InvalidOperationException("read prior attempt number");
    var successor = Guid.NewGuid();
    var approval = new BuildStageRecovery(Guid.NewGuid(), actor, original.Job, pending.DispatchId!.Value,
        pending.Version, successor, checked(attempt.Number + 1), DateTimeOffset.UtcNow.AddSeconds(30));
    var (registered, _) = await workflow.ContinueAsync(workspaceId, intent.Task, actor, intent.Run, ct, Current, approval);
    Require(registered is { Status: SchedulingStatus.Applied, Job.State: ScheduledState.Queued } &&
        registered.Job.Work.Id == successor, $"register exact stage successor ({registered.Status}/{registered.Reason})");
    return 77;
}
if (action == "resume")''',
).replace(
    'if (action == "resume")',
    '''if (action == "refuse-review-commit")
{
    var intent = acquisition.Intent;
    var parent = (await store.ReadEngineeringRunAsync(intent.Run, ct)).Current
        ?? throw new InvalidOperationException("read interrupted review parent");
    var binding = parent.Inputs.EngineeringIntent ?? throw new InvalidOperationException("read exact parent binding");
    var reviewer = await store.ReadPriorStageAsync($"v02-stage:{intent.Run:N}:{parent.Id:N}:review:", ct)
        ?? throw new InvalidOperationException("read settled reviewer identity");
    var child = await store.ReadEngineeringRunAsync(reviewer.Job, ct);
    Require(child.HasExactReceipt, "read exact settled reviewer after interruption");
    var dispatch = child.Job!.DispatchId!.Value;
    var attempt = child.Current!.Inputs.BuildAttempt!;
    var response = await outputs.ReadAsync(dispatch, ct) ?? throw new InvalidOperationException("read settled reviewer result");
    using var json = JsonDocument.Parse(response);
    Require(json.RootElement.GetProperty("disposition").GetString() == "revise", "the settled reviewer requests one revision");
    var diff = json.RootElement.GetProperty("diff").GetString()!;
    Require(await store.RecordReviewAsync(new(workspaceId, intent.Task, intent.Run, dispatch, diff, "revise", 0, 0, 1), ct),
        "bind the retained review disposition before accepting the stage");
    var authorityChecks = 0;
    Require(!await store.AcceptBuildStageOutputAsync(binding, parent.Id, new(attempt, reviewer.Job, dispatch,
            Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(response)))),
        BuildRunEventKind.RevisionRequested, () => ++authorityChecks < 4, ct) && authorityChecks == 4 &&
        (await store.ReadBuildStageClockAsync(intent, ct)) is { State: BuildRunState.Reviewing, Stage: BuildStage.Review } &&
        (await store.ReadEngineeringRunAsync(intent.Run, ct)).Job is { State: ScheduledState.Queued } &&
        await store.ReadBuildStageOutputAsync(binding, BuildStage.Review, 0, ct) is null,
        "withdraw authority at commit and roll back the review output and terminal scheduling state together");
    return 84;
}
if (action is "resume" or "interrupt-settled-review")''',
).replace(
    '    if (completed is { Status: SchedulingStatus.Denied, Job.State: ScheduledState.Completed })',
    '''    if (Environment.GetEnvironmentVariable("FIXTURE_EXPECT_VERIFICATION_FAILURE") is { } verificationFailure)
    {
        var position = await store.ReadBuildStageClockAsync(intent, ct);
        Require(position is { Stage: BuildStage.Verify } &&
            (verificationFailure == "check-failed"
                ? position.Value.State == BuildRunState.Failed &&
                    completed is { Status: SchedulingStatus.Denied, Job.State: ScheduledState.Completed, Job.TerminalConfirmed: true }
                : position.Value.State == BuildRunState.Blocked && completed is { Status: SchedulingStatus.Deferred }),
            $"distinguish required failure and unusable containment ({completed.Status}/{completed.Reason}/{position?.State}/{position?.Stage})");
        return 82;
    }
    if (Environment.GetEnvironmentVariable("FIXTURE_EXPECT_REJECTION") is { } rejection)
    {
        var position = await store.ReadBuildStageClockAsync(intent, ct);
        var stage = rejection switch
        {
            "malformed-author" => BuildStage.Author,
            "same-diff" => BuildStage.AuthorRevision,
            "no-revision-budget" => BuildStage.Review,
            _ => BuildStage.ReviewRevision,
        };
        Require(completed is { Status: SchedulingStatus.Denied, Job.State: ScheduledState.Rejected } &&
            position is { State: BuildRunState.Failed } && position.Value.Stage == stage,
            $"persist terminal rejection ({completed.Status}/{completed.Reason}/{position?.State}/{position?.Stage})");
        return 80;
    }
    if (Enum.TryParse<BuildReasonCode>(Environment.GetEnvironmentVariable("FIXTURE_EXPECT_AUTHORITY_REASON"), out var expected))
    {
        var position = await store.ReadBuildStageClockAsync(intent, ct);
        var diagnostic = completed.BuildReason;
        Require(completed.Status == SchedulingStatus.Deferred && completed.Reason == SchedulingReason.PolicyDeferred &&
            diagnostic == expected && position is { Stage: BuildStage.Review, State: BuildRunState.Reviewing },
            $"preserve the review position on bounded authority refusal ({completed.Status}/{completed.Reason}/{diagnostic})");
        return 79;
    }
    if (intent.Policy.BuildPolicy is not null &&
        (completed.Reason == SchedulingReason.UncertainDispatch || completed.Job?.State == ScheduledState.ReconciliationRequired))
        return 78;
    if (intent.Policy.BuildPolicy is not null && completed.Status == SchedulingStatus.Deferred)
    {
        var stage = await store.ReadBuildStageClockAsync(intent, ct);
        Console.WriteLine($"Durable checkpoint {stage?.State}/{stage?.Stage} ({completed.Reason})");
        return 75; // A separate process reopens the same run for the next stage.
    }
    if (intent.Policy.BuildPolicy is not null && completed.Status != SchedulingStatus.Applied)
    {
        var stage = await store.ReadBuildStageClockAsync(intent, ct);
        Console.WriteLine($"Durable checkpoint {stage?.State}/{stage?.Stage} ({completed.Reason})");
    }
    if (completed is { Status: SchedulingStatus.Denied, Job.State: ScheduledState.Completed })''',
)


class FundedRuntime(local.DockerDatabase):
    @classmethod
    def prepare(cls, case):
        driver = DRIVER
        if getattr(case, "retain_expired_gateway_metadata", False):
            driver = driver.replace('var catalog = StockEngineeringCatalog.Load(', 'var catalog = StockEngineeringCatalog.LoadForInstallation(')
            driver = driver.replace('Env("CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY"));',
                                    'Env("CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY"), retainExpiredGatewayMetadata: true);')
        with patch.object(local, "DRIVER_SOURCE", driver):
            super().prepare(case)
        cls.command("dotnet", str(cls.seed), "routes", *cls.seed_args, cls.source_task, data=cls.password + "\n")


class FundedImportedBuild(local.QualifiedImportedRuntime):
    Runtime = FundedRuntime
    test_import_revise_review_verify_and_export = None
    # The recipient reads these. run_build replaces them per run; journeys that start the recipient themselves
    # (the mixed and personal workflows) interrupt nothing.
    interrupt_stage = None
    interrupted_dispatch = None
    interrupted_dispatches = ()
    interruption_count = 0
    rejection = None

    def test_subscription(self):
        self.run_build("Subscription", "fixture-subscription", 0)

    def test_metered_monetary(self):
        self.run_build("MeteredMonetary", "fixture-metered", 4 * AMOUNT)

    def configure_native_publication(self, config, env):
        peer, runtime = self.peer, self.runtime
        config.update(repository=self.repo, draftTarget=dict(repositoryId=str(peer["repositoryId"]),
            repository=peer["repository"], targetBranch="main", reviewers=[runtime.owner]))
        selection = self.local / "native-draft.json"
        pin = journey._local_policy(selection, dict(version=1, workspace=runtime.workspace,
            repositoryKey=self.repo, repositoryId=str(peer["repositoryId"]), repository=peer["repository"], targetBranch="main",
            apiTransport="classical", apiCredentialFile=peer["publicationApiCredential"], gitTransport="https-classical",
            gitHttpsCredentialFile=peer["publicationGitCredential"], gitHttpsPublicKeyPin=peer["gitPublicKeyPin"],
            ssh=None, branchContinuationApproved=True, remoteBuildsOnly=True, fixture=dict(origin=peer["uri"],
                certificatePath=peer["cert"], certificateSha256=peer["pin"])))
        env.update(FIXTURE_PUBLICATION_FILE=str(selection), FIXTURE_PUBLICATION_SHA256=pin)
        return selection

    def run_build(self, funding, provider, maximum, durable=False, interrupt_stage=None, publication=False,
                  verify_without_inference=False, expire_before_review=False, rejection=None, capture_timeout=False,
                  authority_timeout=False, repeated_author_recovery=False, verification_failure=None, legacy_progress=False,
                  publication_fault=None):
        runtime = self.runtime
        driver = runtime.root / "qualified-worker/Confluxor.Workflows.Tests.dll"
        def invoke(action, env=None):
            return runtime.command("dotnet", str(driver), action, str(runtime.port), runtime.workspace,
                                   runtime.owner, runtime.admin,
                                   data=runtime.password + "\n", env=env, expected=None)
        project_result = invoke("project")
        self.assertEqual(0, project_result.returncode)
        project, = [str(uuid.UUID(line)) for line in project_result.stdout.splitlines()
                    if re.fullmatch(r"[a-f0-9-]{36}", line)]
        peer = self.peer
        self.prepare_delivery_source()
        connection = str(uuid.uuid4())
        container = str(peer["repositoryId"])
        calls = []
        failures = []
        self.interrupt_stage = interrupt_stage
        self.interrupted_dispatch = None
        self.interrupted_dispatches = []
        self.interruption_count = 2 if repeated_author_recovery else int(interrupt_stage is not None)
        self.rejection = rejection
        endpoint, der, publish_debit = self.funded_recipient(funding, provider, calls, failures)
        env, qualification, expiry = self.funded_qualification(funding, provider, endpoint, der)
        catalog = self.local / "qualified-catalog.json"
        excluded = {"context", "jsonCheckPath", "jsonCheckProperty", "jsonCheckExpected", "draftTarget", "includePriorDraftEvidence"}
        config = {key: value for key, value in runtime.base_catalog.items() if key not in excluded}
        config.update(profile="qualified-inference", version=2,
                      checks=[], readPaths=[runtime.source_path], writablePaths=[],
                      gateways={"evidenceFiles": [str(qualification)], "runs": [], "directIntents": True})
        if publication:
            publication_credentials = [Path(peer[leaf]).read_text().strip()
                for leaf in ("publicationApiCredential", "publicationGitCredential")]
            publication_file = self.configure_native_publication(config, env)
        catalog_pin = journey._local_policy(catalog, config)
        build = self.local / "qualified-build.json"
        checker = journey._BOUNDARY_CHECK.replace(
            'exec(compile(source.read(), path, "exec"), namespace)',
            'exec(compile(source.read().split(bytes([96])*3)[1][7:], path, "exec"), namespace)')
        if verification_failure == "check-failed":
            checker = "raise SystemExit(23)"
        if verification_failure == "timeout":
            checker = "import time\ntime.sleep(30)"
        verification = dict(backend="docker", dockerExecutable=self.docker_path, dockerSocket=self.docker_socket,
                            dockerConfigDirectory=str(self.docker_config), image=journey._LOCAL_IMAGE,
                            checks={"python-boundaries": ["/usr/bin/python3", "-I", "-B", "-c", checker, local.SOURCE_PATH, "in_range"]},
                            containmentApproved=True, ownershipDirectory=str(self.local / "ownership"), engineId=self.engine_id)
        build_pin = journey._local_policy(build, dict(version=3, catalog=catalog_pin, recipient=provider,
            model=local.MODEL, funding=funding, maximumUsd=maximum, reviewImportedBuild=True, writablePaths=[local.SOURCE_PATH],
            qualifiedEvidence=env.pop("qualificationDigest"), grantExpiresAt=expiry, verification=verification))
        policy = dict(id=str(uuid.uuid4()), workspace=runtime.workspace, project=project, repository=self.repo,
                      sourceKind="remote-git", sourcePolicy=self.source_policy, executionPolicy=build_pin,
                      principals=[runtime.owner], workSourceConnection=connection, workSourceContainer=container)
        if durable:
            stage = dict(scheduleToStartSeconds=90, startToCloseSeconds=30, scheduleToCloseSeconds=130,
                         heartbeatSeconds=2, maximumAttempts=2)
            stages = [stage] * 9
            if capture_timeout:
                stages[0] = dict(stage, startToCloseSeconds=5)
            if authority_timeout:
                stages[2] = dict(stage, startToCloseSeconds=5)
            if repeated_author_recovery:
                stages[1] = dict(stage, maximumAttempts=3)
            if verification_failure == "timeout":
                stages[5] = dict(stage, startToCloseSeconds=5)
            if publication:
                stages[7] = dict(stage, startToCloseSeconds=120, scheduleToCloseSeconds=220)
                stages[8] = dict(stage, startToCloseSeconds=60, scheduleToCloseSeconds=160)
            policy["buildPolicy"] = dict(version=1, runSeconds=600, approvalSeconds=120, maximumInputBytes=229376,
                maximumOutputTokensPerAttempt=1024, maximumOutputTokensPerRun=8192 if interrupt_stage is not None else 4096,
                maximumFinalOutputBytes=8192,
                maximumStreamBytes=131072, maximumRunUsd=0, maximumDailyUsd=0,
                # Failed checks end the run only when no sealed revision round is left.
                maximumRevisionRounds=int(rejection != "no-revision-budget" and verification_failure != "check-failed"),
                stages=stages)
        profiles = dict(version=1, policies=[policy])
        profile_file = self.local / "qualified-profiles.json"
        profile_pin = journey._local_policy(profile_file, profiles)
        fixture_file = self.local / "qualified-source-fixture.json"
        fixture_pin = journey._local_policy(fixture_file, dict(version=1, origin=peer["uri"],
            certificatePath=peer["cert"], certificateSha256=peer["pin"]))
        owner, repo = peer["repository"].split("/")
        source = dict(workspace=runtime.workspace, connectionId=connection, container=container, kind="github",
                      owner=owner, repository=repo, readers=[runtime.owner], freshnessMinutes=60,
                      credential="CONFLUXOR_WORK_SOURCE_TOKEN_QUALIFIED_FIXTURE")
        prefix = "CONFLUXOR_MANAGEMENT_"
        env.update({prefix + k: v for k, v in dict(ENGINEERING_FILE=str(catalog), LOCAL_BUILD_FILE=str(build),
            LOCAL_BUILD_SHA256=build_pin, PROFILE_POLICY_FILE=str(profile_file), PROFILE_POLICY_SHA256=profile_pin,
            REMOTE_SOURCE_POLICY_DIR=str(self.local / "policies"), LOCAL_SOURCE_ARTIFACT_DIR=str(self.artifacts),
            WORK_SOURCE_FIXTURE_FILE=str(fixture_file), WORK_SOURCE_FIXTURE_SHA256=fixture_pin,
            WORK_SOURCES=json.dumps([source])).items()})
        env.update(FIXTURE_FUNDING=funding, FIXTURE_PROJECT=project, FIXTURE_POLICY=policy["id"], FIXTURE_OPERATION=str(uuid.uuid4()))
        if durable:
            env["FIXTURE_LIFECYCLE"] = "1"
        if interrupt_stage is not None:
            env["FIXTURE_REVIEW_RECOVERY"] = "1"
        env[source["credential"]] = Path(peer["workSourceCredential"]).read_text().strip()
        for key in ("PATH", "PGHOST", "PGPORT", "PGUSER", "PGDATABASE"):
            env[key] = runtime.env[key]
        env["HOME"] = str(runtime.root)
        def run(action, expected):
            result = invoke(action, env)
            if publication_fault == "transport-rejected" and action == "publish-draft":
                self.assertTrue(all(credential not in result.stdout for credential in publication_credentials),
                                "Transport diagnostics must exclude synthetic publication credentials")
            if result.returncode != expected:
                stages = [line.strip() for line in result.stdout.splitlines()
                          if "Fixture failed at " in line or line.startswith(("Work source read failure", "Durable checkpoint"))]
                stages.extend(line.group(1) for line in re.finditer(
                    r"(?m)^(?:Unhandled exception\. |\s+at )([\w.+<>]+)(?=[:(])", result.stdout))
                self.fail(f"qualified runtime exit {result.returncode} after {len(calls)} recipient calls · " + " · ".join(stages + failures))
            if expected == 75:
                return next(line for line in result.stdout.splitlines() if line.startswith("Durable checkpoint "))
            return next((line for line in result.stdout.splitlines() if line.startswith("{")), None)

        def restart_database():
            if publication:
                return
            self.docker("restart", "--time", "5", runtime.container)
            host, port = self.docker("port", runtime.container, "5432/tcp").rsplit(":", 1)
            self.assertEqual("127.0.0.1", host)
            runtime.port = int(port)
            type(runtime).port = runtime.port
            runtime.env["PGPORT"] = env["PGPORT"] = port
            for _ in range(50):
                if runtime.command("psql", "-XqAt", "-c", "SELECT 1", expected=None).returncode == 0:
                    return
                time.sleep(0.2)
            self.fail("The disposable PostgreSQL fixture did not reopen after its controlled restart")

        def uncertain_capacity(operation=None):
            dispatch = str(uuid.UUID(operation or self.interrupted_dispatch))
            result = runtime.sql("orchestrix_test", "SELECT j.state,j.terminal_confirmed,a.resource_kind,"
                "r.reserved_amount,r.held_amount,r.actual_amount,r.settlement_basis FROM orchestration.scheduled_jobs j "
                "JOIN accounting.resource_reservations r USING(job_id) "
                "JOIN accounting.capacity_accounts a USING(account_id) "
                f"WHERE j.dispatch_id='{dispatch}' ORDER BY a.resource_kind, r.account_id")
            return [row.split("|") for row in result.stdout.strip().splitlines()]

        if capture_timeout:
            ledger = """SELECT (SELECT count(*) FROM orchestration.scheduled_jobs),
                (SELECT count(*) FROM accounting.resource_reservations),
                (SELECT count(*) FROM orchestration.engineering_source_baselines)"""
            before = runtime.sql("orchestrix_test", ledger).stdout.strip()
            self.state(expireSourceAuthorityCall=True)
            env["FIXTURE_EXPECT_CAPTURE_TIMEOUT"] = "1"
            run("execute", 81)
            self.assertEqual(before, runtime.sql("orchestrix_test", ledger).stdout.strip())
            self.state(expireSourceAuthorityCall=False)
            del env["FIXTURE_EXPECT_CAPTURE_TIMEOUT"]
            reopened = json.loads(run("capture-retry", 0))
            self.assertRegex(reopened["Digest"], r"^[a-f0-9]{64}$")
            after = runtime.sql("orchestrix_test", ledger).stdout.strip().split("|")
            self.assertEqual(before.split("|")[:2], after[:2])
            self.assertEqual(int(before.split("|")[2]) + 1, int(after[2]))
            self.assertEqual([], calls, "Source capture and retry acquire no inference delivery")
            return

        def await_qualification_expiry():
            remaining = (self.qualification_status_expires - datetime.now(timezone.utc)).total_seconds()
            if remaining > 0:
                time.sleep(remaining + 0.25)

        def assert_rejected(expected_calls, expected_outcome):
            env["FIXTURE_EXPECT_REJECTION"] = rejection
            run("resume", 80)
            run("resume", 80)
            self.assertEqual(expected_calls, len(calls), "Terminal rejection creates no additional sends")
            dispatch = str(uuid.UUID(calls[-1]))
            outcome = runtime.sql("orchestrix_test", f"""
                SELECT concat_ws('|', j.outcome_class, j.terminal_confirmed,
                    count(*) FILTER (WHERE a.resource_kind=5 AND r.held_amount=0 AND r.actual_amount=160))
                FROM orchestration.scheduled_jobs j JOIN accounting.resource_reservations r USING(job_id)
                JOIN accounting.capacity_accounts a USING(account_id)
                WHERE j.dispatch_id='{dispatch}' GROUP BY j.outcome_class, j.terminal_confirmed
                """).stdout.strip()
            self.assertEqual([str(expected_outcome), "t"], outcome.split("|")[:2])
            self.assertGreaterEqual(int(outcome.split("|")[2]), 2, "Known usage remains settled")
            effects = runtime.sql("orchestrix_test", """
                SELECT (SELECT count(*) FROM orchestration.engineering_stage_outputs WHERE stage>=6),
                       (SELECT count(*) FROM orchestration.draft_publication_intents)
                """).stdout.strip()
            self.assertEqual("0|0", effects, "Rejected work creates no verification result or draft intent")
            self.assertFalse(failures)

        if repeated_author_recovery:
            run("execute", 76)
            run("author", 78)
            original_holds = {}
            for number in (1, 2):
                failed = calls[-1]
                self.assertEqual(number, len(calls))
                original_holds[failed] = uncertain_capacity(failed)
                self.assertIn(["4", "f", "5", "1024", "0", "", "2"], original_holds[failed])
                self.assertIn(["4", "f", "9", "1", "0", "0", ""], original_holds[failed])
                run("resume", 78)
                self.assertEqual(number, len(calls), "Reopening without approval never replays a prior author")
                run("recover-stage", 77)
                self.assertEqual(number, len(calls), "Recording an exact successor sends nothing")
                if number == 1:
                    run("resume", 78)
            self.assertEqual("Durable checkpoint Reviewing/Review (None)", run("resume", 75))
            self.assertEqual(3, len(set(calls)))
            self.assertEqual(original_holds, {failed: uncertain_capacity(failed) for failed in original_holds})
            lineage = runtime.sql("orchestrix_test", """
                SELECT string_agg(concat_ws(':',j.attempt,j.terminal_confirmed,o.job_id IS NOT NULL),',' ORDER BY j.attempt)
                FROM orchestration.scheduled_jobs j LEFT JOIN orchestration.engineering_stage_outputs o USING(job_id)
                WHERE j.step_key IS NOT NULL
                """).stdout.strip()
            self.assertEqual("1:f:f,2:f:f,3:t:t", lineage)
            self.assertFalse(failures)
            return
        if durable:
            run("execute", 76)
            self.assertEqual([], calls, "Admission does not dispatch the author")
            restart_database()
            run("author", 73)
        else:
            run("execute", 73)
        self.assertEqual(1, len(calls), failures)
        if legacy_progress:
            migration = (journey.ROOT / "src/Orchestrix.Persistence.PostgreSql/Migrations/Sql/"
                         "portable.1052__build_execution_lifecycle.sql").read_text()
            first = migration.index("INSERT INTO orchestration.engineering_runs")
            last = migration.index(";", first)
            runtime.sql("orchestrix_test", migration[first:last + 1])
            run_id, task_id = runtime.sql("orchestrix_test", """
                SELECT run_id,task_id FROM orchestration.engineering_run_intents
                """).stdout.strip().split("|")
            env.update(FIXTURE_MIGRATED_RUN=run_id, FIXTURE_MIGRATED_TASK=task_id, FIXTURE_MIGRATED_AUTHOR=calls[0])
            ledger = """SELECT (SELECT count(*) FROM orchestration.scheduled_jobs),
                (SELECT count(*) FROM accounting.resource_reservations),
                (SELECT count(*) FROM accounting.settlement_events)"""
            recorded = runtime.sql("orchestrix_test", ledger).stdout
            run("legacy-progress", 0)
            runtime.sql("orchestrix_test", """
                UPDATE orchestration.work_sources SET payload=jsonb_set(payload,'{Checkpoint,FreshUntil}',
                    to_jsonb(clock_timestamp()-interval '1 minute'));
                """)
            run("legacy-progress", 0)
            self.assertEqual(recorded, runtime.sql("orchestrix_test", ledger).stdout)
            self.assertEqual(1, len(calls), "Historical reads and blocked continuations cause no inference")
            return
        if rejection == "malformed-author":
            assert_rejected(1, 3)
            return
        if expire_before_review or authority_timeout:
            self.assertEqual("Durable checkpoint Reviewing/Review (None)", run("resume", 75))
            if expire_before_review:
                await_qualification_expiry()
            else:
                self.state(expireSourceAuthorityCall=True)
            env["FIXTURE_EXPECT_AUTHORITY_REASON"] = ("CoordinationDeadlineExceeded" if authority_timeout
                                                       else "AuthorityRenewalPending")
            ledger = """SELECT (SELECT count(*) FROM orchestration.scheduled_jobs),
                (SELECT count(*) FROM accounting.resource_reservations),
                (SELECT count(*) FROM accounting.settlement_events)"""
            before = runtime.sql("orchestrix_test", ledger).stdout
            run("resume", 79)
            self.assertEqual(before, runtime.sql("orchestrix_test", ledger).stdout)
            self.assertEqual(1, len(calls), "An authority refusal neither resends the author nor dispatches the review")
            if authority_timeout:
                self.state(expireSourceAuthorityCall=False)
                del env["FIXTURE_EXPECT_AUTHORITY_REASON"]
                self.assertEqual("Durable checkpoint Revising/AuthorRevision (None)", run("resume", 75))
                self.assertEqual(2, len(calls), "A fresh authority check can launch just the pending review")
            return
        if funding == "MeteredMonetary":
            unsettled = runtime.sql("orchestrix_test", "SELECT count(*) FROM accounting.resource_reservations "
                "WHERE held_amount=0.025 AND actual_amount IS NULL")
            self.assertGreaterEqual(int(unsettled.stdout), 4)
            publish_debit()
        if durable:
            for expected_calls, next_stage in enumerate(
                ("Reviewing/Review", "Revising/AuthorRevision", "Reviewing/ReviewRevision", "Verifying/Verify"), 1
            ):
                if (rejection, expected_calls) in (("no-revision-budget", 2), ("same-diff", 3), ("second-revise", 4)):
                    if rejection == "no-revision-budget":
                        run("interrupt-settled-review", 83)
                        self.assertEqual(2, len(calls), "The interrupted review was already settled")
                        run("refuse-review-commit", 84)
                        self.assertEqual("0", runtime.sql("orchestrix_test", "SELECT count(*) FROM "
                            "orchestration.engineering_stage_outputs WHERE stage=3").stdout.strip())
                    assert_rejected(expected_calls, 3 if rejection == "same-diff" else 2)
                    return
                if interrupt_stage == expected_calls - 1:
                    run("resume", 78)
                    self.assertEqual(expected_calls, len(calls))
                    original_capacity = uncertain_capacity()
                    run("resume", 78)
                    self.assertEqual(expected_calls, len(calls), "Without exact approval the interrupted stage never replays")
                    run("recover-stage", 77)
                    self.assertEqual(expected_calls, len(calls), "Registering the successor does not send")
                else:
                    restart_database()
                self.assertEqual(f"Durable checkpoint {next_stage} (None)", run("resume", 75))
                self.assertEqual(expected_calls + int(self.interrupted_dispatch is not None), len(calls))
            restart_database()
        if verification_failure is not None:
            env["FIXTURE_EXPECT_VERIFICATION_FAILURE"] = verification_failure
            started = int(time.time())
            run("resume", 82)
            run("verify-no-draft", 0)
            self.assertEqual(4, len(calls), "Local failure does not trigger another inference stage")
            self.assertEqual("", Path(peer["gitWrites"]).read_text())
            self.assertEqual([], json.loads(Path(peer["pulls"]).read_bytes()))

            self.assertEqual("", self.docker("ps", "-aq", "--filter", "label=org.orchestrix.build.owner"))
            if verification_failure == "timeout":
                reason = runtime.sql("orchestrix_test", "SELECT blocked_reason FROM orchestration.engineering_runs "
                    "WHERE state=11 AND stage=6").stdout.strip()
                self.assertEqual("12", reason)
                events = self.docker("events", "--since", str(started), "--until", str(int(time.time()) + 1),
                    "--filter", "type=container", "--filter", "label=org.orchestrix.build.owner",
                    "--format", "{{.Action}} {{.Actor.ID}}")
                created = {line.split()[1] for line in events.splitlines() if line.startswith("start ")}
                removed = {line.split()[1] for line in events.splitlines() if line.startswith("destroy ")}
                self.assertTrue(created, "The deadline interrupted an actual running verification container")
                self.assertTrue(created <= removed, "Each started verifier was reaped")
            return
        if verify_without_inference:
            await_qualification_expiry()
            env["FIXTURE_VERIFY_WITHOUT_INFERENCE"] = provider
        packet = run("resume", 0)
        export = json.loads(packet)
        self.assertEqual((peer["commit"], peer["tree"]), (export["BaseCommit"], export["BaseTree"]))
        diff = local.base64.b64decode(export["Diff"], validate=True)
        self.assertEqual(export["DiffDigest"], wire.digest(diff))
        self.assertIn(b"return lower <= value < upper", diff)
        self.assertFalse(failures)
        stages = {stage["Role"]: stage for stage in export["Stages"]}
        roles = ["author", "review", "author-revision", "review-revision"]
        self.assertEqual(set(roles) | {"verify"}, set(stages))
        accepted = [dispatch for dispatch in calls if dispatch != self.interrupted_dispatch]
        self.assertEqual([stages[role]["Dispatch"] for role in roles], accepted)
        self.assertEqual(len(roles) + int(interrupt_stage is not None), len(set(calls)))
        self.assertEqual(accepted[-2:], [export["AuthorDispatch"], export["ReviewDispatch"]])
        for role in roles:
            stage = stages[role]
            self.assertTrue(stage["Settlement"] and stage["TerminalConfirmed"])
            self.assertEqual((provider, funding), (stage["Provider"], stage["Funding"]))
            self.assertEqual(maximum / 4, stage["MaximumUsd"])
            money = [row for row in stage["Resources"] if row["Kind"] == "MonetarySpend"]
            if funding == "MeteredMonetary":
                self.assertEqual(["Global", "Provider", "Workspace"], sorted(row["Scope"] for row in money))
                for row in money:
                    self.assertEqual((AMOUNT, 0, 0.001), (row["Reserved"], row["Held"], row["Actual"]))
            else:
                self.assertFalse(money)
        self.assertEqual(export["ExportDigest"], json.loads(run("export", 0))["ExportDigest"])
        self.assertEqual(len(roles) + int(interrupt_stage is not None), len(calls))
        if interrupt_stage is not None:
            self.assertEqual(calls[interrupt_stage], self.interrupted_dispatch)
            self.assertEqual(original_capacity, uncertain_capacity(), "The successor leaves the original ledger unchanged")
            self.assertIn(["4", "f", "5", "1024", "0", "", "2"], original_capacity,
                          "Unknown subscription usage still commits its full output-token ceiling")
            self.assertIn(["4", "f", "9", "1", "0", "0", ""], original_capacity,
                          "An uncertain attempt releases occupancy independently of consumption")
        if publication:
            manifest = json.loads(run("manifest", 0))
            self.assertRegex(manifest["CandidateCommit"], r"^[a-f0-9]{40}$")
            self.assertRegex(manifest["CandidateTree"], r"^[a-f0-9]{40}$")
            self.assertEqual(manifest, json.loads(run("manifest", 0)), "Exact commit and manifest survive process restart")
            env["FIXTURE_REVIEWED_DRAFT"] = manifest["Digest"]
            self.assertNotEqual("Published", json.loads(run("publish-draft", 0))["Status"])
            self.assertEqual("", Path(peer["gitWrites"]).read_text())
            self.assertEqual([], json.loads(Path(peer["pulls"]).read_bytes()))

            def current_fixture_run():
                operation = str(uuid.UUID(env["FIXTURE_OPERATION"]))
                return uuid.UUID(runtime.sql("orchestrix_test", "SELECT run_id FROM orchestration.engineering_run_intents "
                    f"WHERE operation_id='{operation}'").stdout.strip())

            def move_target():
                git = ("--git-dir", peer["bareRepository"], "-c", "user.name=Fixture", "-c", "user.email=fixture@localhost")
                advanced = runtime.command("git", *git, "commit-tree", peer["tree"], "-p", peer["commit"],
                                           "-m", "Advance the synthetic target").stdout.strip()
                self.assertRegex(advanced, r"^[a-f0-9]{40}$")
                runtime.command("git", *git, "update-ref", "refs/heads/main", advanced, peer["commit"])
                self.state(sha=advanced)

            if publication_fault == "pre-approval-drift":
                move_target()
                self.assertEqual("Conflict", json.loads(run("approve-draft", 0))["Status"])
                self.assertEqual("0", runtime.sql("orchestrix_test", "SELECT count(*) FROM "
                    f"orchestration.draft_publication_intents WHERE job_id='{current_fixture_run()}'").stdout.strip())
                self.assertEqual("", Path(peer["gitWrites"]).read_text())
                return
            self.assertEqual("Applied", json.loads(run("approve-draft", 0))["Status"])
            if publication_fault == "withdrawn-identity":
                requests = Path(peer["requests"])
                before = requests.read_bytes()
                env["FIXTURE_STOP_PUBLICATION"] = "1"
                self.assertEqual("Unavailable", json.loads(run("publish-draft", 0))["Status"])
                self.assertEqual(before, requests.read_bytes(), "A closed publication switch causes no outbound requests")
                del env["FIXTURE_STOP_PUBLICATION"]
                env["FIXTURE_PUBLICATION_WITHDRAWN_FILE"] = peer["publicationWithdrawn"]
                self.state(withdrawPublicationAfterBranch=True)
                self.assertNotEqual("Published", json.loads(run("publish-draft", 0))["Status"])
                self.assertTrue(Path(peer["publicationWithdrawn"]).is_file())
                self.assertEqual(1, len(Path(peer["gitWrites"]).read_text().splitlines()))
                self.assertEqual([], json.loads(Path(peer["pulls"]).read_bytes()))
                self.assertNotIn(f"POST /repos/{peer['repository']}/pulls", requests.read_text().splitlines())
                return
            if publication_fault == "transport-rejected":
                requests = Path(peer["requests"])
                authentic = Path(peer["publicationRequests"])
                for flag, probe in (("redirectPublicationApi", f"GET /repos/{peer['repository']}"),
                                    ("redirectPublicationGit", f"GET /{peer['repository']}.git/info/refs")):
                    before = len(requests.read_text().splitlines())
                    self.state(**{flag: True})
                    self.assertNotEqual("Published", json.loads(run("publish-draft", 0))["Status"])
                    self.state(**{flag: False})
                    attempt = requests.read_text().splitlines()[before:]
                    self.assertIn(probe, attempt)
                    self.assertFalse(any("/publication-redirect-target" in line for line in attempt))
                # Keep the endpoint unchanged and pin a separate synthetic certificate and public key.
                wrong = json.loads(publication_file.read_bytes())
                certificate = self.local / "native-draft-untrusted.pem"
                key = certificate.with_suffix(".key")
                runtime.openssl("req", "-newkey", "rsa:2048", "-x509", "-nodes", "-days", "1",
                    "-subj", "/CN=127.0.0.1", "-addext", "subjectAltName=IP:127.0.0.1,DNS:api.github.com",
                    "-addext", "basicConstraints=critical,CA:FALSE", "-addext", "extendedKeyUsage=serverAuth",
                    "-keyout", str(key), "-out", str(certificate))
                certificate.chmod(0o600)
                alternate_der = runtime.openssl("x509", "-in", str(certificate), "-outform", "DER")
                public_pem = runtime.openssl("x509", "-in", str(certificate), "-pubkey", "-noout")
                public_der = runtime.openssl("pkey", "-pubin", "-outform", "DER", data=public_pem)
                wrong["fixture"]["certificatePath"] = str(certificate)
                wrong["fixture"]["certificateSha256"] = wire.digest(alternate_der).lower()
                wrong["gitHttpsPublicKeyPin"] = "sha256//" + local.base64.b64encode(bytes.fromhex(wire.digest(public_der))).decode("ascii")
                untrusted_selection = publication_file.with_name("native-draft-untrusted.json")
                env.update(FIXTURE_PUBLICATION_FILE=str(untrusted_selection),
                           FIXTURE_PUBLICATION_SHA256=journey._local_policy(untrusted_selection, wrong))
                before = authentic.read_bytes()
                self.assertNotEqual("Published", json.loads(run("publish-draft", 0))["Status"])
                self.assertEqual(before, authentic.read_bytes(), "The untrusted peer must see no publication HTTP request")
                self.assertEqual("", Path(peer["gitWrites"]).read_text())
                self.assertEqual([], json.loads(Path(peer["pulls"]).read_bytes()))
                events = runtime.sql("orchestrix_test", "SELECT row_to_json(e) FROM observability.operational_events e "
                    "WHERE kind='draft-publication'").stdout
                self.assertTrue(events and all(credential not in events for credential in publication_credentials),
                                "Publication governance records must exclude synthetic credentials")
                return
            if publication_fault is not None:
                if publication_fault == "pre-push-drift":
                    move_target()
                elif publication_fault == "pre-draft-drift":
                    self.state(advanceTargetAfterBranch=True)
                elif publication_fault == "missing-diff":
                    output = Path(runtime.base_catalog["outputDirectory"])
                    missing = output / f"{current_fixture_run().hex}-{export['DiffDigest']}.diff"
                    missing.unlink()
                elif publication_fault == "missing-head":
                    output = Path(runtime.base_catalog["outputDirectory"])
                    missing = output / f"{current_fixture_run().hex}-{manifest['Digest'].lower()}.remote-head"
                    self.assertEqual(manifest["CandidateCommit"], missing.read_text())
                    missing.unlink()
                else:
                    self.fail(f"Unknown synthetic publication fault: {publication_fault}")
                refused = json.loads(run("publish-draft", 0))
                self.assertEqual("Conflict", refused["Status"])
                artifact_failure = publication_fault in ("missing-diff", "missing-head")
                if not artifact_failure:
                    self.assertEqual("BaseAdvanced", refused["Reason"])
                    self.assertNotEqual(peer["commit"], json.loads(self.git_state.read_text())["sha"])
                blocked_reason = runtime.sql("orchestrix_test", "SELECT blocked_reason FROM orchestration.engineering_runs "
                    f"WHERE state=11 AND run_id='{current_fixture_run()}'").stdout.strip()
                self.assertEqual("14" if artifact_failure else "15", blocked_reason)
                refs = Path(peer["gitWrites"]).read_text().splitlines()
                self.assertEqual(int(publication_fault == "pre-draft-drift"), len(refs))
                self.assertEqual([], json.loads(Path(peer["pulls"]).read_bytes()))
                return
            self.verify_interrupted_native_publication(driver, env, manifest, run)
        print(f"{funding}: GitHub import admitted, four distinct author/review calls settled, "
              "protected Docker check passed, exact export survived restart.", flush=True)

    def verify_interrupted_native_publication(self, driver, env, manifest, run, *, precede_with_refusal=True):
        runtime, peer = self.runtime, self.peer
        if precede_with_refusal:
            self.state(refuseNextBranchWrite=True)
            self.assertEqual("Retry", json.loads(run("publish-draft", 0))["Status"])
            self.assertEqual("", Path(peer["gitWrites"]).read_text(), "The controlled Git failure precedes any ref write")
        self.state(holdBranchAcknowledgement=True)
        invocation = [runtime.tools["dotnet"], str(driver), "publish-draft", str(runtime.port), runtime.workspace,
                      runtime.owner, runtime.admin]
        with subprocess.Popen(invocation, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                              stderr=subprocess.DEVNULL, text=True, env=env, start_new_session=True) as worker:
            try:
                worker.stdin.write(runtime.password + "\n")
                worker.stdin.close()
                limit = time.monotonic() + 55
                branch_stored = Path(peer["branchStored"])
                while not branch_stored.is_file() and worker.poll() is None and time.monotonic() < limit:
                    time.sleep(0.05)
                if not branch_stored.is_file():
                    returned = worker.stdout.read() if worker.poll() is not None else ""
                    outcome = next((line for line in returned.splitlines() if line.startswith("{")), "")
                    self.fail("The loopback remote did not record a branch before acknowledgement. "
                              f"Publisher exit {worker.poll()}, returned {outcome}")
                self.assertIsNone(worker.poll(), "The original Worker must still be in flight when it is interrupted")
                self.assertEqual([], json.loads(Path(peer["pulls"]).read_bytes()))
            finally:
                if worker.poll() is None:
                    os.killpg(worker.pid, signal.SIGKILL)
                worker.wait(timeout=10)
                self.state(holdBranchAcknowledgement=False)
        self.assertEqual(-signal.SIGKILL, worker.returncode)
        self.assertEqual(1, len(Path(peer["gitWrites"]).read_text().splitlines()))
        self.state(loseNextDraftReply=True)
        lost = json.loads(run("publish-draft", 0))
        self.assertIn(lost["Status"], ("Unavailable", "Retry"))
        history = runtime.sql("orchestrix_test",
            "SELECT state,stage,blocked_reason FROM orchestration.engineering_runs").stdout.strip()
        self.assertEqual(1, len(Path(peer["gitWrites"]).read_text().splitlines()),
                         f"One branch was pushed: {lost}, lifecycle {history}")
        self.assertEqual(1, len(json.loads(Path(peer["pulls"]).read_bytes())),
                         f"The SCM accepted the exact draft despite its lost acknowledgement: {lost}")
        recovered = json.loads(run("reconcile-draft", 0))
        self.assertEqual({"Status": "Published", "Lifecycle": "Published", "Reason": None}, recovered)
        self.assertEqual(recovered, json.loads(run("publish-draft", 0)))
        write, = [json.loads(line) for line in Path(peer["gitWrites"]).read_text().splitlines()]
        self.assertEqual(manifest["CandidateCommit"], write["commit"])
        self.assertEqual("refs/heads/orchestrix/draft/" + manifest["Digest"].lower(), write["ref"])
        self.assertEqual(1, len(json.loads(Path(peer["pulls"]).read_bytes())))
        self.assertEqual(1, Path(peer["requests"]).read_text().splitlines().count(f"POST /repos/{peer['repository']}/pulls"))

    def funded_qualification(self, funding, provider, endpoint, der):
        runtime = self.runtime
        key, anchor = self.local / "qualifier.pem", self.local / "qualifier.der"
        self.reconciler = self.local / "reconciler.pem"
        authority = self.local / "authority.pem"
        for path in (key, self.reconciler, authority):
            runtime.openssl("genpkey", "-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:P-256", "-out", str(path))

        def public(path):
            return runtime.openssl("pkey", "-in", str(path), "-pubout", "-outform", "DER")

        anchor.write_bytes(public(key))
        now = datetime.now(timezone.utc)
        stamp = lambda seconds: (now + timedelta(seconds=seconds)).isoformat()
        pin = wire.digest(der)
        metered = funding == "MeteredMonetary"
        model = local.MODEL
        expires = stamp(59 if not metered else 180)
        self.qualification_status_expires = datetime.fromisoformat(expires)
        price = "fixture-price-v1"
        payload = dict(version=6 if metered else 5,
            contract="dedicated-metered-v1" if metered else "dedicated-subscription-v1",
            provider=provider, model=model, modelRevision="synthetic-immutable-revision-v1",
            funding="metered" if metered else "subscription", endpoint=endpoint,
            certificateSha256=pin, tlsRootDer=wire.encode(der), recipient=provider, location="outside",
            enforcement="bounded-charge-v1" if metered else "entitlement-only-v2",
            healthy=True, modelReady=True, assessmentSha256=wire.digest(b"synthetic"), localMemoryMiB=None,
            maximumConcurrent=1, priceVersion=price, currency="USD", maximumUsd=AMOUNT if metered else 0,
            prepaidBalanceUsd=None, inputBytes=4096, inputTokens=4096, outputTokens=1024,
            outputBytes=4096, verifiedAt=stamp(0), statusExpiresAt=expires, expiresAt=stamp(300),
            observations=[dict(fixture=name, reviewVersion="fixture-v1", reviewedAt=stamp(-1), latencyMs=15,
                               totalTokens=34, passed=True) for name in ("boundary", "review")],
            transportPolicy="tls13")
        signer = public(authority)
        sender = dict(configurationSha256=wire.digest(b"synthetic isolated sender"),
                      authorityKeySha256=wire.digest(signer))
        if metered:
            region = "us-east-1"
            payload.update(
                native=dict(id=provider, protocol="bedrock-converse-2023-09-30", model=model,
                            authentication="scoped-aws", inputBytes=4096, outputTokens=1024,
                            timeoutSeconds=30, region=region, requireInputTokenCount=True),
                instrumentPublicKey=wire.encode(public(self.reconciler)),
                dedicatedMetered={**sender, "authorityPublicKey": wire.encode(signer)},
                bedrockPricing=dict(account="000000000000", region=region, model=model,
                    endpoint=f"https://bedrock-runtime.{region}.amazonaws.com/model/{model}/converse",
                    priceVersion=price, contract="standard-in-region-text-only-all-in-usd-v1",
                    inputUsdPerMillion=0.1, outputUsdPerMillion=0.4, otherMaximumUsd=0.002,
                    sourceSha256=wire.digest(b"synthetic tariff"), expiresAt=stamp(301)))
        else:
            payload.update(dedicatedSubscription=sender,
                subscriptionInputLimits=dict(maximumWords=2000, maximumSerializedBytes=16384),
                entitlement=dict(id="fixture-window", usedPercent=3, durationMinutes=60, resetsAt=stamp(600),
                                 ordinaryUsageAllowed=True, spendControlReached=False))
        signed = json.dumps(payload).encode()
        digest = wire.digest(signed)
        evidence = self.local / "qualification.json"
        journey._local_policy(evidence, self.envelope(key, signed))
        deployment = str(uuid.uuid4())
        review = self.local / "reviewed-model.json"
        review_pin = journey._local_policy(review, dict(version=1, deployment=deployment, qualifications=[
            dict(provider=provider, model=model, modelRevision=payload["modelRevision"],
                 gatewayQualificationSha256=digest.lower(), reviewSha256=wire.digest(b"fixture review").lower(),
                 qualifiedAtUtc=stamp(0), expiresAtUtc=stamp(290))]))
        credential = "CONFLUXOR_GATEWAY_TOKEN_" + wire.digest((provider + "\n" + endpoint + "\n" + pin).encode())
        return {"CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY": str(anchor), "qualificationDigest": digest,
                "CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_FILE": str(review),
                "CONFLUXOR_MANAGEMENT_MODEL_QUALIFICATIONS_SHA256": review_pin, "FIXTURE_DEPLOYMENT": deployment,
                credential: json.dumps(dict(provider=provider, endpoint=endpoint, certificateSha256=pin,
                                             token="qualified-fixture-token"))}, evidence, stamp(290)

    def envelope(self, key, payload):
        der = self.runtime.openssl("dgst", "-sha256", "-sign", str(key), data=payload)
        return dict(version=1, algorithm="ES256", payload=wire.encode(payload), signature=wire.encode(wire.p1363(der)))

    def funded_recipient(self, funding, provider, calls, failures):
        case, runtime = self, self.runtime
        metered = funding == "MeteredMonetary"
        path = "/v1/dedicated-metered" if metered else "/v1/dedicated-subscription"
        cert, key = self.local / "recipient.pem", self.local / "recipient.key"
        runtime.openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1", "-subj", "/CN=localhost",
                        "-addext", "subjectAltName=DNS:localhost",
                        "-addext", "extendedKeyUsage=serverAuth", "-keyout", str(key), "-out", str(cert))
        delayed = []

        def publish_debit(pin=None):
            target, envelope = pin if pin is not None else delayed.pop()
            journey._local_policy(target, envelope)

        class Sender(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.1"

            def log_message(self, *_):
                pass

            def do_POST(self):
                try:
                    response = self.reply()
                    if response is None:
                        self.send_error(502)
                        return
                    self.send_response(200)
                    self.send_header("Content-Type", "application/json")
                    self.send_header("Content-Length", str(len(response)))
                    self.end_headers()
                    self.wfile.write(response)
                except (AssertionError, KeyError, ValueError) as failure:
                    failures.append(f"{type(failure).__name__} at sender line {traceback.extract_tb(failure.__traceback__)[1].lineno}")
                    self.send_error(400)

            def reply(self):
                case.assertEqual(path, self.path)
                case.assertEqual("Bearer qualified-fixture-token", self.headers["Authorization"])
                size = int(self.headers["Content-Length"])
                case.assertTrue(0 < size < 140000)
                raw = self.rfile.read(size)
                permit = json.loads(raw)
                bind, scope = permit["dispatchBinding"], permit["scope"]
                dispatch = scope["dispatch"]
                case.assertEqual((runtime.workspace, runtime.owner, provider, dispatch),
                                 (bind["workspace"], bind["principal"], bind["provider"], bind["dispatch"]))
                case.assertEqual(3 if metered else 1, bind["funding"])
                case.assertEqual(64, len(bind["reservationDigest"]))
                case.assertEqual((4096, 1024, AMOUNT if metered else 0),
                                 (permit["inputTokens"], permit["outputTokens"], permit["reservedUsd"]))
                case.assertNotIn(dispatch, calls)
                for previous in calls:
                    if previous in case.interrupted_dispatches:
                        continue
                    settled = runtime.sql("orchestrix_test", "SELECT count(*) FROM accounting.settlement_events "
                        "WHERE terminal_confirmed AND evidence_reference='execution:" + uuid.UUID(previous).hex + "'")
                    case.assertEqual("1", settled.stdout.strip())
                number = len(calls) - len(case.interrupted_dispatches)
                prompt = json.loads(permit["prompt"])
                case.assertEqual(("author-v3", "review-v3", "author-v3", "review-v3")[number], prompt["stage"])
                if case.interrupt_stage == number and len(case.interrupted_dispatches) < case.interruption_count:
                    case.interrupted_dispatch = dispatch
                    case.interrupted_dispatches.append(dispatch)
                    calls.append(dispatch)
                    return None
                text = local.document(local.BEFORE.replace("lower <", "lower <="))
                result = dict(version=3, policy=prompt["policy"])
                if number in (0, 2):
                    grant, = prompt["writable"]
                    edit_path = "protected.sh" if case.rejection == "malformed-author" else local.SOURCE_PATH
                    replacement = text if number == 2 and case.rejection != "same-diff" else text.replace("< upper", "<= upper")
                    result.update(baseRevision=prompt["baseRevision"], edits=[dict(path=edit_path,
                        beforeSha256=grant["beforeSha256"], utf8=replacement)])
                else:
                    revision_requested = number == 1 or case.rejection == "second-revise"
                    findings = [dict(severity="error", path=local.SOURCE_PATH, finding="Upper endpoint included.",
                                     requestedChange="Exclude the upper endpoint.")] if revision_requested else []
                    result.update(diff=prompt["diff"], disposition="revise" if revision_requested else "accept",
                                  findings=findings)
                permit_sha = wire.digest(raw)
                usage = dict(inputTokens=500, outputTokens=160, cachedInputTokens=0,
                             cacheWriteInputTokens=None, reasoningOutputTokens=None)
                reply = dict(dispatch=dispatch, permitSha256=permit_sha, status=0, text=json.dumps(result), usage=usage)
                if metered:
                    receipt = str(uuid.uuid4())
                    reply["providerRequest"] = receipt
                    debit = dict(version=1, operation="finalize-dedicated-metered-debit", dispatch=bind,
                        permitSha256=permit_sha, terminalReceipt=receipt, outcome=0, inputTokens=500,
                        outputTokens=160, amount=0.001, priceVersion=permit["priceVersion"], currency="USD")
                    target = runtime.base_catalog["outputDirectory"]
                    file = Path(target) / (uuid.UUID(dispatch).hex + ".dedicated-metered-debit-inbox")
                    entry = file, case.envelope(case.reconciler, json.dumps(debit).encode())
                    if number == 0:
                        delayed.append(entry)
                    else:
                        publish_debit(entry)
                calls.append(dispatch)
                return json.dumps(reply).encode()

        server = ThreadingHTTPServer(("127.0.0.1", 0), Sender)
        tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        tls.minimum_version = ssl.TLSVersion.TLSv1_3
        tls.load_cert_chain(cert, key)
        server.socket = tls.wrap_socket(server.socket, server_side=True)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        return f"https://localhost:{server.server_port}{path}", runtime.openssl("x509", "-in", str(cert), "-outform", "DER"), publish_debit


class DurableFundedImportedBuild(FundedImportedBuild):
    retain_expired_gateway_metadata = True
    test_subscription = None
    test_metered_monetary = None

    def test_durable_subscription_restarts_each_stage(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, verify_without_inference=True)


class DurableStageRenewalRefusal(FundedImportedBuild):
    retain_expired_gateway_metadata = True
    test_subscription = None
    test_metered_monetary = None

    def test_expired_launch_keeps_settled_author_and_exposes_renewal(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, expire_before_review=True)


class DurableSourceCaptureRecovery(FundedImportedBuild):
    test_subscription = None
    test_metered_monetary = None

    def test_slow_source_capture_recovers_on_original_operation(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, capture_timeout=True)

    def test_slow_reviewer_authority_check_obeys_pinned_stage_budget(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, authority_timeout=True)


class DurableBuildOutputRejection(FundedImportedBuild):
    test_subscription = None
    test_metered_monetary = None

    def test_refuse_malformed_author_output(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, rejection="malformed-author")

    def test_refuse_identical_revision(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, rejection="same-diff")

    def test_refuse_second_revision_request(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, rejection="second-revise")

    def test_refuse_first_revision_request_when_policy_disables_revisions(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, rejection="no-revision-budget")


class DurableReviewerRecovery(FundedImportedBuild):
    test_subscription = None
    test_metered_monetary = None

    def test_uncertain_reviewer_accepts_an_exact_successor_only(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, interrupt_stage=1)


class DurableRepeatedAuthorRecovery(FundedImportedBuild):
    test_subscription = None
    test_metered_monetary = None

    def test_third_author_attempt_keeps_both_uncertain_ancestors(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, interrupt_stage=0,
                       repeated_author_recovery=True)


class DurableAuthorRevisionRecovery(FundedImportedBuild):
    test_subscription = None
    test_metered_monetary = None

    def test_uncertain_revision_accepts_an_exact_successor_only(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, interrupt_stage=2)


class DurableReviewRevisionRecovery(FundedImportedBuild):
    test_subscription = None
    test_metered_monetary = None

    def test_uncertain_revision_review_accepts_an_exact_successor_only(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, interrupt_stage=3)


class DurableNativeDraftRecovery(FundedImportedBuild):
    retain_expired_gateway_metadata = True
    test_subscription = None
    test_metered_monetary = None

    def test_typed_native_draft_reconciles_exact_candidate(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, publication=True)


class DurableVerificationFailure(FundedImportedBuild):
    retain_expired_gateway_metadata = True
    test_subscription = None
    test_metered_monetary = None

    def test_required_check_failure_never_authorizes_draft(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, publication=True,
                       verification_failure="check-failed")

    def test_contained_verification_deadline_reaps_docker(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, publication=True,
                       verification_failure="timeout")


class LegacyBuildProgress(FundedImportedBuild):
    test_subscription = None
    test_metered_monetary = None

    def test_migrated_progress_remains_visible_after_source_expiry(self):
        self.run_build("Subscription", "fixture-subscription", 0, legacy_progress=True)


class DurableDraftEffectRefusal(FundedImportedBuild):
    retain_expired_gateway_metadata = True
    test_subscription = None
    test_metered_monetary = None

    def test_moved_target_refuses_approval(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, publication=True,
                       publication_fault="pre-approval-drift")

    def test_moved_target_refuses_push(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, publication=True,
                       publication_fault="pre-push-drift")

    def test_moved_target_after_push_refuses_draft(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, publication=True,
                       publication_fault="pre-draft-drift")

    def test_missing_verified_diff_refuses_publication(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, publication=True,
                       publication_fault="missing-diff")

    def test_missing_candidate_head_marker_refuses_publication(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, publication=True,
                       publication_fault="missing-head")

    def test_publication_stop_and_midflight_identity_withdrawal(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, publication=True,
                       publication_fault="withdrawn-identity")

    def test_reject_redirects_untrusted_peer_and_disclosure(self):
        self.run_build("Subscription", "fixture-subscription", 0, durable=True, publication=True,
                       publication_fault="transport-rejected")


if __name__ == "__main__":
    unittest.main()
