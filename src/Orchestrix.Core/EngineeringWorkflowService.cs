using Orchestrix.Core.Observability;
using System.Collections.Immutable;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Core.Workflows;

public sealed record EngineeringSubmissionPlan(ScheduledWork Work, EngineeringWorkflowStep Step,
    EngineeringWorkflowAction Action, ImmutableArray<StepInputEvidence> Evidence)
{
    public string ComputePolicyDigest() => Step.Bind(Action);
}

public sealed record EngineeringInferencePlan(EngineeringWorkflowStep Step, EngineeringWorkflowAction Action,
    RoutingRequest Routing, CoordinatedExecutionRequest Execution);

/// <summary>Server policy and D evidence for an immutable work reference. No calls to providers or tools.</summary>
public interface IEngineeringWorkflowPlans
{
    Task<EngineeringSubmissionPlan?> PrepareAsync(StepInputAuthority requester, WorkflowMode mode, Guid run,
        CancellationToken token);
    Task<EngineeringInferencePlan?> ResolveAsync(ScheduledWork work, ScheduledStepInputs current, CancellationToken token);
}

/// <summary>Resolves a generated child against the immutable grant for its parent run.</summary>
public interface IEngineeringStagePlans
{
    Task<EngineeringSubmissionPlan?> PrepareStageAsync(StepInputAuthority authority, Guid child, Guid parent, CancellationToken token);
    Task<EngineeringInferencePlan?> ResolveStageAsync(ScheduledWork child, ScheduledStepInputs inputs, Guid parent, CancellationToken token);

    Task<EngineeringSubmissionPlan?> PrepareStageAsync(StepInputAuthority authority, Guid child, Guid parent, CancellationToken token,
        string? role) => PrepareStageAsync(authority, child, parent, token);
    Task<EngineeringInferencePlan?> ResolveStageAsync(ScheduledWork child, ScheduledStepInputs inputs, Guid parent, CancellationToken token,
        string? role) => ResolveStageAsync(child, inputs, parent, token);
}

/// <summary>Composes T01/T02 authority, CORE questions, B/T03 admission, F routing, and the coordinator.</summary>
public sealed partial class EngineeringWorkflowService(IAtomicSchedulingStorage storage, IOrchestrationPersistence persistence,
    ProviderRegistry registry, IEngineeringWorkflowEstimate estimates, IEngineeringWorkflowPlans plans,
    TimeProvider clock, ScheduledEngineeringBuild? build = null, IEngineeringBuildBackend? backend = null,
    IGitReviewBindings? gitReviews = null, IDraftPublisher? publisher = null, EngineeringOperationalControls? controls = null,
    IEngineeringOutputStore? outputs = null, IEngineeringReviewStore? generatedCandidates = null)
{
    public EngineeringOperationalControls Controls { get; } = controls ?? new();
    private readonly DurableScheduling scheduler = new(storage);
    private const string Worker = "engineering-workflow";

    public async Task<SchedulingResult> SubmitAsync(Guid workspace, Guid task, Guid principal, Guid run,
        WorkflowMode mode, CancellationToken token)
    {
        if (!Controls.AdmissionEnabled) return new(SchedulingStatus.Denied, SchedulingReason.PolicyDeferred);
        if (run == Guid.Empty || !Enum.IsDefined(mode))
            return new(SchedulingStatus.Denied, SchedulingReason.InvalidInput);
        var authority = await scheduler.ReadBacklogAuthorityAsync(workspace, task, principal, token);
        if (authority is null) return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        using var admissionSpan = EngineTrace.Start(EngineOperation.Admission, run, workspace, task);
        var proposal = await plans.PrepareAsync(authority, mode, run, token);
        if (proposal is null || proposal.Action.Mode != mode || proposal.Work.Id != run ||
            (mode == WorkflowMode.Build && build is null && !(plans is IGeneratedEngineeringCatalog &&
                outputs is not null && generatedCandidates is not null && backend is not null)))
            return new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable);

        if (!Controls.AdmissionEnabled || !Controls.MayDispatch(proposal.Work.ProviderId))
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDeferred);
        var admission = new EngineeringWorkflowAdmission(scheduler, registry, estimates, backend, Controls);
        return await admission.EnqueueAsync(workspace, task, principal, proposal.Work, proposal.Step,
            proposal.Action, proposal.Evidence, token);
    }

    public async Task<(SchedulingResult Status, EngineeringModeOutput? Output)> ContinueAsync(Guid workspace,
        Guid task, Guid principal, Guid run, CancellationToken token)
    {
        var authority = await scheduler.ReadBacklogAuthorityAsync(workspace, task, principal, token);
        if (authority is null) return (new(SchedulingStatus.NotFound), null);
        var context = await scheduler.ReadCheckpointAsync(run, 0, token);
        var checkpoint = context.Current;
        if (context.Job is not { Governed: true } job ||
            job.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal) ||
            checkpoint?.Inputs.Definition is not { } definition || checkpoint.Inputs.EngineeringPolicyDigest is null ||
            checkpoint.Inputs.Authority.Scope != authority.Scope || checkpoint.Inputs.Authority.Requester != principal)
            return (new(SchedulingStatus.NotFound), null);
        using var workerSpan = EngineTrace.Start(EngineOperation.WorkerExecution, run, workspace, task,
            admissionTraceParent: context.Registration?.AdmissionTraceParent);
        await scheduler.RecoverAsync(token);
        if (!Controls.MayDispatch(job.Work.ProviderId)) return (new(SchedulingStatus.Denied, SchedulingReason.PolicyDeferred), null);
        if (definition.Mode == WorkflowMode.Build)
        {
            if (plans is IGeneratedEngineeringCatalog)
                return (await ContinueGeneratedBuildAsync(workspace, task, principal, job, checkpoint, token), null);
            SchedulingResult result = build is null ? new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable) :
                await build.RunAsync(job.Work, Worker, token, Controls);
            return (result, null);
        }

        var resolver = new InferenceResolver(plans, registry, checkpoint.Inputs, clock);
        var execution = new ScheduledExecution(scheduler, persistence, registry, resolver, clock, Controls,
            outputs is null ? null : (dispatch, receipt, ct) =>
                outputs.StageAsync(dispatch, receipt.FinalResponse!, ct),
            outputs is null ? null : receipt => receipt.Outcome == CoordinatedExecutionOutcome.Succeeded &&
                EngineeringModeOutput.Parse(definition.Mode, receipt.FinalResponse) is not null);
        var resultInference = await execution.RunAsync(run, Worker, TimeSpan.FromMinutes(6), token);
        var output = resultInference.Execution is { Outcome: CoordinatedExecutionOutcome.Succeeded } accepted
            ? EngineeringModeOutput.Parse(definition.Mode, accepted.FinalResponse) : null;
        return (resultInference.Execution is not null && output is null &&
            resultInference.Scheduling.Status == SchedulingStatus.Applied
                ? new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable, resultInference.Scheduling.Job)
                : resultInference.Scheduling, output);
    }

    public Task<SchedulingResult> CancelAsync(Guid workspace, Guid task, Guid principal, Guid run, CancellationToken token) =>
        scheduler.ApplyAsync(new SchedulingMutation.CancelEngineering(workspace, task, principal, run), token);

    public Task<EngineeringCandidate?> ReadCandidateAsync(Guid workspace, Guid task, Guid principal, Guid run,
        CancellationToken token) => ReadCandidateAsync(workspace, task, principal, run, token, null, null);

    public async Task<EngineeringCandidate?> ReadCandidateAsync(Guid workspace, Guid task, Guid principal, Guid run,
        CancellationToken token, int? maximumRows, int? maximumBytes)
    {
        if (build is null && generatedCandidates is null) return null;
        var snapshot = maximumRows.HasValue && maximumBytes.HasValue && storage is IOperationalSnapshotReader bounded
            ? Authorized(SchedulingTransaction.ReadAtCurrentTime(await bounded.ReadOperationalSnapshotAsync(maximumRows.Value, maximumBytes.Value, token), clock))
            : await storage.TransactAsync(Authorized, token);

        SchedulingSnapshot? Authorized(SchedulingTransaction tx)
        {
            var current = tx.Snapshot;
            var checkpoint = current.Clarifications.LastOrDefault(entry => entry.JobId == run);
            var authority = tx.ResolveBacklogAuthority(workspace, task, principal);
            return authority is not null && checkpoint?.Inputs is
                { Definition.Mode: WorkflowMode.Build, EngineeringPolicyDigest: not null } inputs &&
                inputs.Authority.Scope == authority.Scope && inputs.Authority.Requester == principal &&
                tx.MembershipAllows(inputs) ? current : null;
        }
        if (snapshot is null) return null;
        return generatedCandidates is not null && plans is IGeneratedEngineeringCatalog
            ? await generatedCandidates.ReadAcceptedAsync(snapshot, run, token)
            : build is null ? null : await build.ReadAcceptedAsync(snapshot, run, token);
    }

    public async Task<ReviewedBuild?> ReadReviewAsync(Guid workspace, Guid task, Guid principal, Guid run,
        CancellationToken token)
    {
        var candidate = await ReadCandidateAsync(workspace, task, principal, run, token);
        if (candidate is null || (build is null && generatedCandidates is null)) return null;
        var authority = await scheduler.ReadBacklogAuthorityAsync(workspace, task, principal, token);
        if (authority is null || authority.Scope.Revision != candidate.TaskRevision) return null;
        var plan = await plans.PrepareAsync(authority, WorkflowMode.Build, run, token);
        if (plan is null || plan.Work.Id != run || plan.Work.WorkVersion != candidate.TaskRevision ||
            plan.Action.Mode != WorkflowMode.Build || plan.Step.Inputs.Mode != WorkflowMode.Build ||
            !plan.Action.Repositories.SetEquals(candidate.BaseRevisions.Keys) ||
            !plan.Action.Repositories.IsSubsetOf(plan.Step.Repositories)) return null;
        return generatedCandidates is not null && plans is IGeneratedEngineeringCatalog
            ? await generatedCandidates.ReadReviewAsync(candidate, token)
            : build is null ? null : await build.ReadReviewAsync(candidate, token);
    }

    public async Task<DraftReviewManifest?> PrepareDraftAsync(Guid workspace, Guid task, Guid principal,
        Guid run, CancellationToken token)
    {
        if (gitReviews is null) return null;
        var review = await ReadReviewAsync(workspace, task, principal, run, token);
        if (review is null) return null;
        var authority = await scheduler.ReadBacklogAuthorityAsync(workspace, task, principal, token);
        if (authority is null || authority.Scope.Revision != review.Candidate.TaskRevision) return null;
        var plan = await plans.PrepareAsync(authority, WorkflowMode.Build, run, token);
        if (plan is null || plan.Work.Id != run || plan.Work.WorkVersion != review.Candidate.TaskRevision ||
            !review.Candidate.RequiredChecksPassed(plan.Step.RequiredChecks) ||
            !plan.Step.RequiredChecks.SetEquals(plan.Action.Checks) ||
            !plan.Action.Repositories.SetEquals(review.Candidate.BaseRevisions.Keys) ||
            !plan.Action.Repositories.IsSubsetOf(plan.Step.Repositories)) return null;
        using var publicationSpan = EngineTrace.Start(EngineOperation.PublicationPreparation, run, workspace, task);
        var git = await gitReviews.VerifyAsync(workspace, principal, review, token);
        if (git is null) return null;
        var report = DraftReviewManifest.Report(review.Candidate);
        var policy = plan.ComputePolicyDigest();
        var checks = plan.Step.RequiredChecks.Order(StringComparer.Ordinal).ToImmutableArray();
        return await storage.TransactAsync(tx =>
        {
            var reference = tx.PublicationEvidence(workspace, task, principal, run, review.Candidate.TaskRevision, policy);
            return reference is null ? null : new DraftReviewManifest(workspace, task, run, principal,
                review.Candidate.TaskRevision, git, review.Candidate.DiffDigest, report, policy, reference, checks);
        }, token);
    }

    public Task<SchedulingResult> ApproveDraftAsync(Guid workspace, Guid task, Guid principal, Guid run,
        string reviewedDigest, CancellationToken token) =>
        ApproveDraftAsync(workspace, task, principal, run, reviewedDigest, () => true, token);

    public async Task<SchedulingResult> ApproveDraftAsync(Guid workspace, Guid task, Guid principal, Guid run,
        string reviewedDigest, Func<bool> hasCurrentIdentity, CancellationToken token)
    {
        var manifest = await PrepareDraftAsync(workspace, task, principal, run, token);
        if (manifest is null || manifest.Seal() != reviewedDigest)
        {
            await JournalDraftAsync(DraftGovernanceStage.ApprovalRejected, null, DraftPublishState.Conflict, token);
            return new(SchedulingStatus.Conflict);
        }
        return await scheduler.ApplyAsync(new SchedulingMutation.ApproveDraft(manifest, reviewedDigest, hasCurrentIdentity), token);
    }

    public Task<DraftPublishResult> PublishApprovedAsync(Guid workspace, Guid task, Guid principal,
        Guid run, string digest, CancellationToken token) =>
        PublishApprovedAsync(workspace, task, principal, run, digest, () => true, token);

    public async Task<DraftPublishResult> PublishApprovedAsync(Guid workspace, Guid task, Guid principal,
        Guid run, string digest, Func<bool> hasCurrentIdentity, CancellationToken token)
    {
        if (!Controls.PublicationEnabled || publisher is null)
        {
            await JournalDraftAsync(DraftGovernanceStage.PublicationDenied, null, DraftPublishState.Unavailable, token);
            return new(DraftPublishState.Unavailable);
        }
        var draft = await scheduler.ReadDraftHistoryAsync(digest, token);
        var intent = draft.Intents.SingleOrDefault(i => i.Digest == digest);
        if (intent is null || intent.Manifest.Workspace != workspace || intent.Manifest.Task != task ||
            intent.Manifest.Run != run || intent.Manifest.Reviewer != principal || !await StillApproved(token))
        {
            await JournalDraftAsync(DraftGovernanceStage.PublicationDenied, null, DraftPublishState.Conflict, token);
            return new(DraftPublishState.Conflict);
        }
        var prior = draft.Events.SingleOrDefault(e => e.Digest == digest && e.Receipt is not null);
        if (prior is not null) return new(DraftPublishState.Published, prior.Receipt);
        var claimed = !draft.Events.IsEmpty;
        var result = await publisher.PublishAsync(intent, StillApproved, async ct =>
        {
            claimed = (await scheduler.ApplyAsync(new SchedulingMutation.ClaimDraft(run, digest, hasCurrentIdentity), ct))
                .Status == SchedulingStatus.Applied;
            return claimed;
        }, token, claimed);
        if (result.State != DraftPublishState.Published)
        {
            // A claim can survive both a lost acknowledgement and process interruption.
            // The persisted claim, rather than a retryable adapter result, remains authoritative.
            await JournalDraftAsync(claimed ? DraftGovernanceStage.PublicationUnconfirmed :
                DraftGovernanceStage.PublicationDenied, intent, result.State, token);
            return result.PullRequest is null ? result : new(DraftPublishState.Conflict);
        }
        if (result.PullRequest is not { } receipt ||
            (await scheduler.ApplyAsync(new SchedulingMutation.DraftReceipt(run, digest, receipt), token)).Status != SchedulingStatus.Applied)
            return new(DraftPublishState.Conflict);
        return result;

        async Task<bool> StillApproved(CancellationToken ct) =>
            Controls.PublicationEnabled && hasCurrentIdentity() &&
            (await PrepareDraftAsync(workspace, task, principal, run, ct))?.Seal() == digest &&
            Controls.PublicationEnabled && hasCurrentIdentity();
    }

    public Task<DraftPublishResult> ReconcilePublicationAsync(Guid workspace, Guid task, Guid principal,
        Guid run, string digest, CancellationToken token) =>
        ReconcilePublicationAsync(workspace, task, principal, run, digest, () => true, token);

    public async Task<DraftPublishResult> ReconcilePublicationAsync(Guid workspace, Guid task, Guid principal,
        Guid run, string digest, Func<bool> hasCurrentIdentity, CancellationToken token)
    {
        var claim = await storage.TransactAsync(tx => tx.FindClaimForReconciliation(workspace, task, principal, run, digest), token);
        if (claim is null || !hasCurrentIdentity())
        {
            await JournalDraftAsync(DraftGovernanceStage.ReconciliationUnresolved, null, DraftPublishState.Conflict, token);
            return new(DraftPublishState.Conflict);
        }
        if (claim.Value.Receipt is { } recorded) return new(DraftPublishState.Published, recorded);
        if (!Controls.PublicationEnabled || publisher is not IDraftPublicationLookup lookup)
        {
            await JournalDraftAsync(DraftGovernanceStage.ReconciliationUnresolved, claim.Value.Intent,
                DraftPublishState.Unavailable, token);
            return new(DraftPublishState.Unavailable);
        }
        await JournalDraftAsync(DraftGovernanceStage.ReconciliationRequested, claim.Value.Intent, null, token);
        var result = await lookup.LookupAsync(claim.Value.Intent, StillAuthorized, token);
        if (result.State != DraftPublishState.Published)
        {
            await JournalDraftAsync(DraftGovernanceStage.ReconciliationUnresolved, claim.Value.Intent, result.State, token);
            return result.PullRequest is null ? result : new(DraftPublishState.Conflict);
        }
        if (result.PullRequest is not { } receipt) return new(DraftPublishState.Conflict);
        var saved = await storage.TransactAsync(tx =>
            tx.FindClaimForReconciliation(workspace, task, principal, run, digest).HasValue &&
            tx.RecordDraftReceipt(digest, receipt), token);
        await JournalDraftAsync(saved ? DraftGovernanceStage.ReconciliationCompleted :
            DraftGovernanceStage.ReconciliationUnresolved, claim.Value.Intent,
            saved ? DraftPublishState.Published : DraftPublishState.Conflict, token);
        return saved ? result : new(DraftPublishState.Conflict);

        async Task<bool> StillAuthorized(CancellationToken ct) => Controls.PublicationEnabled && hasCurrentIdentity() &&
            await storage.TransactAsync(tx => tx.FindClaimForReconciliation(workspace, task, principal, run, digest).HasValue, ct) &&
            Controls.PublicationEnabled && hasCurrentIdentity();
    }

    private Task JournalDraftAsync(DraftGovernanceStage stage, DraftPublicationIntent? intent,
        DraftPublishState? outcome, CancellationToken token) =>
        storage is IDraftGovernanceJournal journal ? journal.RecordDraftDecisionAsync(stage, intent, outcome, token) :
            Task.CompletedTask;

    private sealed class InferenceResolver(IEngineeringWorkflowPlans plans, ProviderRegistry registry,
        ScheduledStepInputs registered, TimeProvider clock, Guid? parentRun = null, string? role = null) : IGovernedScheduledExecutionResolver
    {
        public Task<ScheduledStepInputs> ResolveInputsAsync(ScheduledWork work, ClarificationEvent? checkpoint,
            CancellationToken cancellationToken) => Task.FromResult(registered);

        public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, CancellationToken cancellationToken) =>
            Task.FromResult<CoordinatedExecutionRequest?>(null);

        public async Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, ScheduledStepInputs inputs,
            CancellationToken cancellationToken)
        {
            using var routingSpan = EngineTrace.Start(EngineOperation.Routing, work.Id);
            var proposal = parentRun is { } parent && plans is IEngineeringStagePlans stages
                ? await stages.ResolveStageAsync(work, inputs, parent, cancellationToken, role)
                : await plans.ResolveAsync(work, inputs, cancellationToken);
            if (proposal is null || inputs.Definition is not { } definition ||
                definition.Mode is not (WorkflowMode.Analyze or WorkflowMode.Assist) ||
                proposal.Step.Bind(proposal.Action) != inputs.EngineeringPolicyDigest ||
                proposal.Step.Inputs.DefinitionRevision != definition.DefinitionRevision ||
                proposal.Step.Inputs.Step != definition.Step || proposal.Action.Mode != definition.Mode ||
                proposal.Action.Provider != work.ProviderId || !proposal.Action.Tools.IsEmpty ||
                registry.FindRegistration(work.ProviderId) is not { Enabled: true } registration ||
                !proposal.Step.Allows(proposal.Action, registration.Capabilities) ||
                !EngineeringWorkflowAdmission.DisclosureAllows(registration.Capabilities, proposal.Action))
                return null;
            var execution = proposal.Execution;
            if (execution.ProviderId != work.ProviderId || execution.TaskId != work.TaskId ||
                execution.Execution.Mode != ExecutionMode.PureInference ||
                execution.Execution.WorkingDirectory is not null || execution.Execution.Sandbox is not null ||
                execution.Requirements.Mode != ExecutionMode.PureInference ||
                execution.Requirements.RequiredAccess.Access != ExecutionAccess.None ||
                execution.Budget.MaximumOutputTokens is not > 0 ||
                execution.Budget.MaximumOutputTokens > proposal.Action.OutputTokens ||
                proposal.Routing.TaskId != work.TaskId || proposal.Routing.ProjectId != work.ProjectId ||
                proposal.Routing.Requirements != execution.Requirements ||
                proposal.Routing.Authorisation != execution.ExecutionAuthorisation ||
                proposal.Routing.Budget != execution.Budget || proposal.Routing.Spending != execution.SpendingAuthorisation)
                return null;
            var now = clock.GetUtcNow();
            RouteIdentity? chosen;
            try
            {
                chosen = EvidenceRouter.Evaluate(registry, proposal.Routing with { EvaluationTime = now }).ProposedRoute;
            }
            catch (ArgumentException)
            {
                return null;
            }
            var exact = new RouteIdentity(execution.ProviderId, execution.Execution.Model,
                execution.Execution.ReasoningEffort?.Id);
            if (chosen != exact || proposal.Routing.Candidates.SingleOrDefault(item => item.Route == exact) is not
                { } route || route.Estimate != execution.Estimate ||
                route.LocalComputeSlotsAvailable != execution.LocalComputeSlotsAvailable || route.PrepaidBalance != execution.PrepaidBalance ||
                proposal.Routing.AttemptsAlreadyUsed != execution.AttemptsAlreadyUsed)
                return null;
            return execution;
        }
    }
}
