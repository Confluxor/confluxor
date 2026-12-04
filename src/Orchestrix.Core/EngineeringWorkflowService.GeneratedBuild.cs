using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Core.Workflows;

public sealed partial class EngineeringWorkflowService
{
    private async Task<SchedulingResult> ContinueGeneratedBuildAsync(Guid workspace, Guid task, Guid principal,
        ScheduledJob parent, ClarificationEvent checkpoint, CancellationToken token)
    {
        if (parent.State == ScheduledState.Deferred)
        {
            var wake = await storage.TransactAsync(tx => tx.ResumeEligibleGeneratedBuild(parent), token);
            if (wake.Status != SchedulingStatus.Applied || wake.Job is null) return wake;
            parent = wake.Job;
        }
        var work = parent.Work;
        if (parent.State == ScheduledState.Rejected || (parent.State == ScheduledState.Completed && parent.Reason == SchedulingReason.WorkUnavailable)) return new(SchedulingStatus.Denied, parent.Reason, parent);
        if (parent.State == ScheduledState.Completed) return new(SchedulingStatus.AlreadyApplied, Job: parent);
        if (parent.State != ScheduledState.Queued || generatedCandidates is null || outputs is null ||
            plans is not IGeneratedEngineeringCatalog catalog || backend is not IGeneratedBuildVerifier verifier ||
            !verifier.ContainmentApproved || work.Funding != ExecutionFunding.Local) return Unavailable();

        var prerequisite = await scheduler.CheckPrerequisitesAsync(parent, checkpoint.Inputs, WorkflowBoundary.Dispatch, token);
        if (prerequisite.Status != SchedulingStatus.Applied) return prerequisite;
        var authority = checkpoint.Inputs.Authority;
        var policy = await catalog.ResolveBuildPolicyAsync(authority, work.Id, token);
        var admitted = await plans.PrepareAsync(authority, WorkflowMode.Build, work.Id, token);
        if (policy?.Valid != true || admitted is null || policy.Baseline.Run != work.Id ||
            policy.Baseline.TaskRevision != work.WorkVersion || policy.VerificationPolicyDigest != verifier.PolicyDigest ||
            !policy.Baseline.Checks.SetEquals(admitted.Step.RequiredChecks) || !verifier.SupportsChecks(policy.Baseline.Checks) ||
            admitted.Action.BuildInputDigest != policy.Digest() || admitted.Step.Bind(admitted.Action) != checkpoint.Inputs.EngineeringPolicyDigest)
            return Unavailable();
        var tree = policy.Baseline;
        var writable = new JsonArray();
        foreach (var path in policy.WritablePaths.Order(StringComparer.Ordinal))
            writable.Add(new JsonObject { ["path"] = path, ["beforeSha256"] = Sha(tree.BaseFiles[path].AsSpan()) });
        var authorInput = new JsonObject { ["stage"] = "author-v1", ["policy"] = policy.Digest(), ["writable"] = writable };
        var author = await RunStageAsync("author", authorInput, token);
        if (author.Response is null) return author.Status;
        if (policy.Apply(author.Response) is not { } candidate) return await RejectParentAsync();
        var (changed, diff) = EngineeringBuild.EncodeDiff(tree.BaseFiles, candidate.CandidateFiles);
        var candidateDigest = Sha(diff.Span);
        var edits = new JsonArray();
        foreach (var p in changed)
            edits.Add(new JsonObject { ["path"] = p, ["utf8"] = Encoding.UTF8.GetString(candidate.CandidateFiles[p].AsSpan()) });
        var reviewerInput = new JsonObject { ["stage"] = "review-v1", ["policy"] = policy.Digest(),
            ["diff"] = candidateDigest, ["edits"] = edits };
        var reviewer = await RunStageAsync("review", reviewerInput, token);
        if (reviewer.Response is null) return reviewer.Status;
        if (reviewer.Dispatch == author.Dispatch || !ReviewAccepts(reviewer.Response, policy.Digest(), candidateDigest))
            return await RejectParentAsync();

        var lease = await scheduler.AcquireAsync(work.Id, Worker, Guid.NewGuid(), tree.Timeout + TimeSpan.FromSeconds(20), token);
        if (lease is not { Status: SchedulingStatus.Applied, Job: { } leased }) return lease;
        var reviewed = await EngineeringBuild.RunWithDiffAsync(verifier, candidate, CurrentAsync, token);
        if (reviewed is null || reviewed.Candidate.DiffDigest != candidateDigest) return Unavailable();
        // References to the two separately settled executions are sealed into the candidate's content-addressed metadata.
        reviewed = reviewed with { Candidate = reviewed.Candidate with { AuthorDispatch = author.Dispatch, ReviewDispatch = reviewer.Dispatch } };
        var reference = await generatedCandidates.StageReviewAsync(reviewed, token);
        if (!await CurrentAsync(token)) return Unavailable();
        bool passed = reviewed.Candidate.RequiredChecksPassed(admitted.Step.RequiredChecks);
        return await storage.TransactAsync(tx => tx.CompleteGeneratedVerification(leased, checkpoint.Id, reference,
            author.Dispatch, reviewer.Dispatch, passed), token);

        async Task<bool> CurrentAsync(CancellationToken ct) =>
            Controls.MayDispatch(work.ProviderId) && await scheduler.MayRunBuildChecksAsync(leased, ct) &&
            (await catalog.ResolveBuildPolicyAsync(authority, work.Id, ct))?.Digest() == policy.Digest();

        Task<SchedulingResult> RejectParentAsync() => storage.TransactAsync(tx => tx.RejectGeneratedBuild(parent), token);

        async Task<(SchedulingResult Status, Guid Dispatch, string? Response)> RunStageAsync(string role, JsonObject payload,
            CancellationToken ct)
        {
            var refPrefix = $"v02-stage:{work.Id:N}:{checkpoint.Id:N}:{role}:";
            var reference = refPrefix + Sha(Encoding.UTF8.GetBytes(payload.ToJsonString()));
            // An external run UUID cannot pre-claim this identity. The scheduler atomically
            // enforces one stage per parent/role and returns the recorded work on replay.
            var prior = (await scheduler.ReadAsync(ct)).Jobs.SingleOrDefault(j => j.Work.WorkReference == reference);
            var stageId = prior?.Work.Id ?? Guid.NewGuid();
            var original = await plans.PrepareAsync(authority, WorkflowMode.Analyze, stageId, ct);
            if (original is null || original.Work.Funding != ExecutionFunding.Local || original.Work.ProviderId != work.ProviderId ||
                original.Work.WorkVersion != work.WorkVersion || estimates.Find(original.Work) is not { Enforceable: true } quote ||
                quote.MaximumUsd != 0 || !Controls.MayDispatch(original.Work.ProviderId)) return (Unavailable(), default, null);

            var child = original.Work with { WorkReference = reference };
            var source = tree.BaseRevisions.Single();
            var requirement = new StepInputRequirement("base-revision", "Pinned base revision", TimeSpan.FromDays(1),
                [new(ContextOrigin.Repository, source.Key)], [source.Value]);
            var definition = original.Step.Inputs with { Step = role, Requirements = [requirement] };
            var step = original.Step with { Inputs = definition };
            var evidence = new StepInputEvidence(authority.Scope, requirement.Key, source.Value,
                new(ContextOrigin.Repository, source.Key, clock.GetUtcNow(), source.Value));
            if (!step.Allows(original.Action, registry.FindRegistration(child.ProviderId)?.Capabilities)) return (Unavailable(), default, null);
            var received = await scheduler.EnqueueEngineeringAsync(child, workspace, task, principal, definition, [evidence],
                quote, step.Bind(original.Action), ct, Controls);
            if (received.Status is not (SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied)) return (received, default, null);
            if (received.Job?.Work.Id != stageId) return (new(SchedulingStatus.Conflict, SchedulingReason.Replay, parent), default, null);
            var snapshot = await scheduler.ReadAsync(ct);
            var stored = snapshot.Jobs.Single(j => j.Work.Id == stageId);
            if (stored.Work.WorkReference != child.WorkReference) return (Unavailable(), default, null);
            if (stored.State is ScheduledState.Cancelled or ScheduledState.Rejected)
                return (await RejectParentAsync(), default, null);
            if (stored.State is ScheduledState.Leased or ScheduledState.Dispatching or ScheduledState.ReconciliationRequired)
                return (new(SchedulingStatus.Deferred, stored.Reason, parent), default, null);
            if (stored.State != ScheduledState.Completed)
            {
                var childInputs = snapshot.Clarifications.Last(e => e.JobId == stageId).Inputs;
                var baseResolver = new InferenceResolver(plans, registry,
                    checkpoint.Inputs with { Definition = original.Step.Inputs, EngineeringPolicyDigest = original.Step.Bind(original.Action) }, clock);
                var resolver = new GeneratedStageResolver(childInputs, async childToken =>
                {
                    var inputs = checkpoint.Inputs with { Definition = original.Step.Inputs, EngineeringPolicyDigest = original.Step.Bind(original.Action) };
                    var request = await baseResolver.ResolveAsync(original.Work, inputs, childToken);
                    if (request is null) return null;
                    payload["task"] = JsonNode.Parse(request.Execution.Prompt);
                    var text = payload.ToJsonString();
                    if (Encoding.UTF8.GetByteCount(text) > 98304) return null;
                    return request with { Execution = request.Execution with { Prompt = text } };
                });
                var execution = new ScheduledExecution(scheduler, persistence, registry, resolver, clock, Controls,
                    (id, result, cancel) => result.FinalResponse is { Length: > 0 and <= 32768 } response
                        ? outputs.StageAsync(id, response, cancel) : Task.CompletedTask);
                var done = await execution.RunAsync(stageId, Worker, TimeSpan.FromMinutes(6), ct);
                if (done.Scheduling.Job?.State != ScheduledState.Completed) return (done.Scheduling, default, null);
                snapshot = await scheduler.ReadAsync(ct);
            }
            var terminal = snapshot.Jobs.Single(j => j.Work.Id == stageId);
            if (terminal.State != ScheduledState.Completed || terminal.Reason != SchedulingReason.None ||
                !terminal.TerminalConfirmed) return (await RejectParentAsync(), default, null);
            var dispatch = terminal.DispatchId;
            if (dispatch is null || !snapshot.Settlements.Any(s => s.Evidence.JobId == stageId && s.Evidence.TerminalConfirmed &&
                s.Evidence.EvidenceReference == $"execution:{dispatch:N}")) return (Unavailable(), default, null);
            var response = await outputs.ReadAsync(dispatch.Value, ct);
            return response is null ? (await RejectParentAsync(), default, null) : (received, dispatch.Value, response);
        }
        static SchedulingResult Unavailable() => new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable);
    }

    private static string Sha(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static bool ReviewAccepts(string response, string policy, string diff)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(response);
            var root = doc.RootElement;
            return GeneratedBuildPolicy.Exact(root, "policy", "diff", "accepted") &&
                root.GetProperty("policy").GetString() == policy && root.GetProperty("diff").GetString() == diff &&
                root.GetProperty("accepted").ValueKind == System.Text.Json.JsonValueKind.True;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException) { return false; }
    }

    private sealed class GeneratedStageResolver(ScheduledStepInputs inputs,
        Func<CancellationToken, Task<CoordinatedExecutionRequest?>> resolve) : IGovernedScheduledExecutionResolver
    {
        public Task<ScheduledStepInputs> ResolveInputsAsync(ScheduledWork work, ClarificationEvent? checkpoint, CancellationToken ct) =>
            Task.FromResult(inputs);
        public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, CancellationToken ct) =>
            Task.FromResult<CoordinatedExecutionRequest?>(null);
        public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, ScheduledStepInputs current, CancellationToken ct) => resolve(ct);
    }
}
