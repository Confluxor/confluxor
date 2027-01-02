using Confluxor.Core.Observability;
using System.Collections.Immutable;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;

namespace Confluxor.Core.Workflows;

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
    IEngineeringOutputStore? outputs = null, IEngineeringReviewStore? generatedCandidates = null,
    IEngineeringExecutableCheck? executableCheck = null)
{
    public EngineeringOperationalControls Controls { get; } = controls ?? new();
    private readonly DurableScheduling scheduler = new(storage);
    private const string Worker = "engineering-workflow";

    public async Task<bool> RenewAdmittedReviewAsync(Guid workspace, Guid task, Guid principal, Guid run,
        Guid operation, Func<bool> hasCurrentIdentity, CancellationToken token) =>
        await RenewAdmittedReviewWithReasonAsync(workspace, task, principal, run, operation, hasCurrentIdentity, token) is null;

    /// <summary>Renews the admitted review, or returns a scope-only reason code for the refusal.</summary>
    /// <param name="reviewEvidence">Optional bounded evidence for the reviewers of a carried author.</param>
    public async Task<string?> RenewAdmittedReviewWithReasonAsync(Guid workspace, Guid task, Guid principal, Guid run,
        Guid operation, Func<bool> hasCurrentIdentity, CancellationToken token, string? reviewEvidence = null)
    {
        if (operation == Guid.Empty || !hasCurrentIdentity()) return "identity";
        if (reviewEvidence is not null && !BuildAuthorCarryover.AcceptsReviewEvidence(reviewEvidence)) return "review-evidence";
        if (plans is not IQualifiedImportedBuildStages qualified || storage is not IAdmittedBuildReviewRenewalStore renewals)
            return "unsupported";
        var checkpoint = (await scheduler.ReadCheckpointAsync(run, 0, token)).Current;
        var parent = (await scheduler.ReadEngineeringRunAsync(run, token)).Job;
        if (checkpoint?.Inputs is not { EngineeringIntent: { } binding, StageGraph: { } graph } inputs ||
            binding.Intent is not { Imported: true, Policy.BuildPolicy: not null } intent ||
            (intent.Workspace, intent.Task, intent.Principal, intent.Run) != (workspace, task, principal, run)) return "run";
        if (parent is not { State: ScheduledState.Queued }) return "run-state";
        if (!qualified.MatchesSealedLocalBuild(binding, graph)) return "sealed-build";
        if (storage is not IEngineeringIntentScheduling source ||
            !await source.IsAdmittedBuildCurrentAsync(intent, binding.Source, token)) return "source-authority";
        if (await qualified.ReadAdmittedBuildInputsAsync(binding, graph, token) is not { } policy) return "admitted-inputs";
        if (await qualified.ReadAdmittedBuildPlanAsync(binding, parent, checkpoint, policy, token) is not { } plan)
            return "admitted-plan";
        if (await qualified.PrepareAdmittedReviewRenewalAsync(binding, graph, token) is not { } renewed)
            return "execution-renewal";
        if (graph.QualifiedIntentGrant != renewed.Graph.QualifiedIntentGrant ||
            !graph.Grants.SequenceEqual(renewed.Graph.Grants)) return "grant";
        if (renewed.Graph.QualifiedGrantExpiresAt <= graph.QualifiedGrantExpiresAt) return "grant-not-later";
        if (await qualified.CheckImportedBuildStageWindowAsync(renewed.Binding, "review", token,
                closedReviewRenewal: true) is var window and not BuildReasonCode.None) return "review-window:" + window;
        if (!hasCurrentIdentity()) return "identity";
        var digest = (plan with { Step = plan.Step with { StageGraph = renewed.Graph } }).ComputePolicyDigest();
        return await renewals.RenewAdmittedReviewAsync(binding, renewed.Binding, checkpoint.Id, renewed.Graph, digest,
            principal, operation, hasCurrentIdentity, token, reviewEvidence) ? null : "checkpoint";
    }

    /// <summary>
    /// Renews an admitted Build run whose current inference stage's latest attempt was sent and remains unresolved,
    /// naming that attempt's dispatch, or returns a scope-only reason code for the refusal. The renewal only prepares
    /// a retry: the attempt keeps its uncertain outcome and accounting, and a separate recovery with the operator's
    /// explicit uncertain-predecessor authorization registers the successor. Without a dispatch, the current stage must
    /// never have been registered (its authority lapsed first), and the run simply continues with it. If its attempts were
    /// all attested as never sent, an ordinary approved recovery of the latest one must follow. In a run that is
    /// blocked because the named attempt's response was confirmed larger than its limit, the renewal retires that
    /// attempt instead, and the run continues with the same stage as its next attempt, without a separate recovery.
    /// A run whose final verification did not start in time is renewed without a dispatch: every accepted stage is
    /// carried, and only the contained local verification runs.
    /// </summary>
    public async Task<string?> RenewAdmittedStageWithReasonAsync(Guid workspace, Guid task, Guid principal, Guid run,
        Guid operation, Guid? uncertainDispatch, Func<bool> hasCurrentIdentity, CancellationToken token)
    {
        if (operation == Guid.Empty || uncertainDispatch == Guid.Empty || !hasCurrentIdentity()) return "identity";
        if (plans is not IQualifiedImportedBuildStages qualified || storage is not IAdmittedBuildStageRenewalStore renewals ||
            storage is not IBuildStageOutputStore lifecycle)
            return "unsupported";
        var checkpoint = (await scheduler.ReadCheckpointAsync(run, 0, token)).Current;
        var parent = (await scheduler.ReadEngineeringRunAsync(run, token)).Job;
        if (checkpoint?.Inputs is not { EngineeringIntent: { } binding, StageGraph: { } graph } ||
            binding.Intent is not { Imported: true, Policy.BuildPolicy: not null } intent ||
            (intent.Workspace, intent.Task, intent.Principal, intent.Run) != (workspace, task, principal, run)) return "run";
        if (parent is not { State: ScheduledState.Queued }) return "run-state";
        if (graph.ParallelAuthors) return "parallel";
        if (await lifecycle.ReadBuildStageClockAsync(intent, token) is not { Revoked: false } clock) return "lifecycle";
        // A verification that never started sends nothing. Its renewal proves the route of the review that accepted the candidate.
        var role = BuildStageRole.For(clock.Stage == BuildStage.Verify && uncertainDispatch is null
            ? clock.Ordinal == 0 ? BuildStage.Review : BuildStage.ReviewRevision : clock.Stage, clock.Ordinal);
        if (role is null) return "stage";
        if (!qualified.MatchesSealedLocalBuild(binding, graph)) return "sealed-build";
        if (storage is not IEngineeringIntentScheduling source ||
            !await source.IsAdmittedBuildCurrentAsync(intent, binding.Source, token)) return "source-authority";
        if (await qualified.ReadAdmittedBuildInputsAsync(binding, graph, token) is not { } policy) return "admitted-inputs";
        if (await qualified.ReadAdmittedBuildPlanAsync(binding, parent, checkpoint, policy, token) is not { } plan)
            return "admitted-plan";
        if (await qualified.PrepareAdmittedStageRenewalAsync(binding, graph, role, token) is not { } renewed)
            return "execution-renewal";
        if (graph.QualifiedIntentGrant != renewed.Graph.QualifiedIntentGrant ||
            !graph.Grants.SequenceEqual(renewed.Graph.Grants)) return "grant";
        // A repeat of the same operation finds its own renewal current: it must prepare exactly that renewal, and the
        // store then answers it as already renewed without a change. Any other renewal needs a later grant.
        var replay = checkpoint is { Kind: ClarificationEventKind.AuthorityRenewed } &&
            checkpoint.ReplacementRevision == operation.ToString("D") &&
            checkpoint.Inputs.DispatchNamedBy(operation) == uncertainDispatch;
        if (replay ? renewed.Binding != binding || renewed.Graph.QualifiedGrantExpiresAt != graph.QualifiedGrantExpiresAt
                   : renewed.Graph.QualifiedGrantExpiresAt <= graph.QualifiedGrantExpiresAt) return "grant-not-later";
        if (await qualified.CheckImportedBuildStageWindowAsync(renewed.Binding, role, token) is var window and
            not BuildReasonCode.None) return "stage-window:" + window;
        if (!hasCurrentIdentity()) return "identity";
        var digest = (plan with { Step = plan.Step with { StageGraph = renewed.Graph } }).ComputePolicyDigest();
        return await renewals.RenewAdmittedStageAsync(binding, renewed.Binding, checkpoint.Id, renewed.Graph, digest,
            clock.Stage, uncertainDispatch, principal, operation, hasCurrentIdentity, token);
    }

    public Task<SchedulingResult> SubmitAsync(Guid workspace, Guid task, Guid principal, Guid run,
        WorkflowMode mode, CancellationToken token) =>
        SubmitAsync(workspace, task, principal, run, mode, () => true, token);

    public async Task<SchedulingResult> SubmitAsync(Guid workspace, Guid task, Guid principal, Guid run,
        WorkflowMode mode, Func<bool> hasCurrentIdentity, CancellationToken token)
    {
        var request = Guid.NewGuid();
        if (!Controls.AdmissionEnabled) return await Deny(SchedulingReason.PolicyDeferred);
        if (!hasCurrentIdentity()) return await Deny(SchedulingReason.PolicyDenied);
        if (run == Guid.Empty || !Enum.IsDefined(mode))
            return await Deny(SchedulingReason.InvalidInput);
        var authority = await scheduler.ReadBacklogAuthorityAsync(workspace, task, principal, token);
        if (authority is null) return await Deny(SchedulingReason.PolicyDenied);
        using var admissionSpan = EngineTrace.Start(EngineOperation.Admission, run, workspace, task);
        var proposal = await plans.PrepareAsync(authority, mode, run, token);
        if (proposal is null || proposal.Action.Mode != mode || proposal.Work.Id != run ||
            (mode == WorkflowMode.Build && build is null && !(plans is IGeneratedEngineeringCatalog &&
                outputs is not null && generatedCandidates is not null && backend is not null)))
            return await Deny(SchedulingReason.WorkUnavailable);

        if (!Controls.AdmissionEnabled || !Controls.MayDispatch(proposal.Work.ProviderId))
            return await Deny(SchedulingReason.PolicyDeferred);
        var admission = new EngineeringWorkflowAdmission(scheduler, registry, estimates, backend, Controls);
        var result = await admission.EnqueueAsync(workspace, task, principal, proposal.Work, proposal.Step,
            proposal.Action, proposal.Evidence, token, hasCurrentIdentity);
        if (result.Status is not (SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied or SchedulingStatus.Deferred))
            await RecordDenialAsync(GovernanceRule.EngineeringAdmission, principal, request, result.Reason, token);
        return result;

        async Task<SchedulingResult> Deny(SchedulingReason reason)
        {
            await RecordDenialAsync(GovernanceRule.EngineeringAdmission, principal, request, reason, token);
            return new(SchedulingStatus.Denied, reason);
        }
    }

    public async Task<(SchedulingResult Status, EngineeringModeOutput? Output)> ContinueAsync(Guid workspace,
        Guid task, Guid principal, Guid run, CancellationToken token, Func<bool>? hasCurrentIdentity = null,
        BuildStageRecovery? stageRecovery = null)
    {
        const int maximumReads = 3;
        for (var read = 1; ; read++)
        {
            var reading = new ContinuationReading();
            var result = await ContinueOnceAsync(workspace, task, principal, run, token, hasCurrentIdentity, stageRecovery, reading);
            // Another worker can claim or finish the run while this call works from its earlier read. A refusal of that
            // outdated state says nothing about the run, so it is decided again, with every authority check, from the
            // current one.
            if (read == maximumReads || stageRecovery is not null || reading.Observed is not { } observed ||
                result.Status is not { Status: SchedulingStatus.Denied or SchedulingStatus.Conflict or SchedulingStatus.NotFound, BuildReason: null } ||
                (await scheduler.ReadCheckpointAsync(run, 0, token)).Job is not { } current || current.Version == observed.Version)
                return result;
        }
    }

    // The run as one continuation read it. Null before that read, and once the continuation changes the run itself, because
    // its answer then describes its own work.
    private sealed class ContinuationReading
    {
        public ScheduledJob? Observed { get; set; }
    }

    private async Task<(SchedulingResult Status, EngineeringModeOutput? Output)> ContinueOnceAsync(Guid workspace,
        Guid task, Guid principal, Guid run, CancellationToken token, Func<bool>? hasCurrentIdentity,
        BuildStageRecovery? stageRecovery, ContinuationReading reading)
    {
        var request = stageRecovery?.Approval ?? Guid.NewGuid();
        if (hasCurrentIdentity?.Invoke() == false) return await Refuse(SchedulingStatus.NotFound, SchedulingReason.PolicyDenied);
        var context = await scheduler.ReadCheckpointAsync(run, 0, token);
        var checkpoint = context.Current;
        var intent = checkpoint?.Inputs.EngineeringIntent;
        if (intent?.Intent is { Mode: WorkflowMode.Build, Policy.BuildPolicy: null } legacy &&
            legacy.Workspace == workspace && legacy.Task == task && legacy.Run == run && legacy.Principal == principal &&
            storage is IEngineeringIntentScheduling legacyRuns && await legacyRuns.IsUnclassifiedLegacyBuildAsync(legacy, token))
            return await Refuse(SchedulingStatus.Deferred, SchedulingReason.PolicyDeferred, BuildReasonCode.LegacyStateUnclassified);
        if (stageRecovery is not null && (intent?.Intent.Policy.BuildPolicy is null ||
            checkpoint?.Inputs.StageGraph is null || stageRecovery.Operator != principal || stageRecovery.Approval == Guid.Empty ||
            hasCurrentIdentity is null)) return (new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied), null);
        var direct = intent?.Intent is { Imported: false };
        var boundProjection = intent?.Intent.AcceptedProjection is not null;
        var durableImportedBuild = intent?.Intent is { Imported: true, Policy.BuildPolicy: not null } &&
            checkpoint?.Inputs.StageGraph?.QualifiedIntentGrant is not null && plans is IQualifiedImportedBuildStages;
        var authority = direct || boundProjection || durableImportedBuild
            ? intent!.Intent.Workspace == workspace && intent.Intent.Task == task && intent.Intent.Principal == principal &&
                intent.Intent.Run == run ? durableImportedBuild ? checkpoint!.Inputs.Authority : intent.Intent.DirectAuthority() : null
            : await scheduler.ReadBacklogAuthorityAsync(workspace, task, principal, token);
        if (authority is null || context.Job is not { Governed: true } job ||
            job.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal) ||
            checkpoint?.Inputs.Definition is not { } definition || checkpoint.Inputs.EngineeringPolicyDigest is null ||
            checkpoint.Inputs.Authority.Scope != authority.Scope || checkpoint.Inputs.Authority.Requester != principal)
            return await Refuse(SchedulingStatus.NotFound, SchedulingReason.PolicyDenied);
        var localVerification = durableImportedBuild && checkpoint.Inputs.StageGraph?.LocalVerificationWithoutInference == true &&
            storage is IBuildStageOutputStore stages &&
            await stages.ReadBuildStageClockAsync(intent!.Intent, token) is
                { Stage: BuildStage.Verify, State: BuildRunState.Verifying, Revoked: false };
        var scoped = plans as IEngineeringIntentWorkflowPlans;
        bool MatchesContinuation() => intent is null || (durableImportedBuild
            ? localVerification ? ((IQualifiedImportedBuildStages)plans).MatchesSealedLocalBuild(intent, checkpoint.Inputs.StageGraph!)
                : ((IQualifiedImportedBuildStages)plans).MatchesAdmittedBuild(intent)
            : scoped?.IsIntentCurrent(intent) == true);
        if (intent is not null)
        {
            if (scoped is null || storage is not IEngineeringIntentScheduling intents || !MatchesContinuation())
                return await Refuse(SchedulingStatus.NotFound, SchedulingReason.PolicyDenied);
            var sourceCurrent = localVerification ? await intents.IsAdmittedBuildCurrentAsync(intent.Intent, intent.Source, token) :
                await intents.IsEngineeringIntentCurrentAsync(intent.Intent, intent.Source, token);
            if (!sourceCurrent)
            {
                if (durableImportedBuild && !localVerification && hasCurrentIdentity?.Invoke() != false &&
                    storage is IBuildStageOutputStore clocked &&
                    await clocked.ReadBuildStageClockAsync(intent.Intent, token) is { Revoked: false })
                {
                    if (await intents.IsAdmittedBuildCurrentAsync(intent.Intent, intent.Source, token))
                        return await Refuse(SchedulingStatus.Deferred, SchedulingReason.PolicyDeferred, BuildReasonCode.AuthorityRenewalPending);
                    if (await intents.ReadImportedBuildSourceRefusalAsync(intent.Intent, token) == BuildReasonCode.SourceChanged)
                        return await Refuse(SchedulingStatus.Conflict, SchedulingReason.PolicyDenied, BuildReasonCode.SourceChanged);
                }
                return await Refuse(SchedulingStatus.NotFound, SchedulingReason.PolicyDenied);
            }
        }
        if (storage is IEngineeringIntentScheduling execution && await execution.IsEngineeringRunSupersededAsync(run, token))
            return await Refuse(SchedulingStatus.Denied, SchedulingReason.TaskExecutionConflict);
        using var workerSpan = EngineTrace.Start(EngineOperation.WorkerExecution, run, workspace, task,
            admissionTraceParent: context.Registration?.AdmissionTraceParent);
        await scheduler.RecoverAsync(token);
        bool CurrentRecordedIdentity() => Controls.DispatchEnabled && hasCurrentIdentity?.Invoke() != false && MatchesContinuation();
        bool CurrentIdentity() => CurrentRecordedIdentity() && Controls.MayVerifyBuild(job.Work.ProviderId, localVerification);
        if (!CurrentIdentity())
            return await Refuse(SchedulingStatus.Denied, SchedulingReason.PolicyDeferred);
        reading.Observed = job;
        var continuation = storage as IEngineeringContinuationAuthority;
        if (continuation is not null &&
            !await continuation.AcknowledgeContinuationAsync(workspace, task, principal, run, checkpoint.Id,
                checkpoint.Inputs.EngineeringPolicyDigest, request, CurrentIdentity, token))
            return (new(SchedulingStatus.NotFound), null);
        if (!CurrentIdentity())
        {
            await RecordOutcomeAsync(GovernanceOutcome.Denied, SchedulingReason.PolicyDenied);
            return (new(SchedulingStatus.NotFound), null);
        }

        (SchedulingResult Status, EngineeringModeOutput? Output) result;
        try
        {
            result = await InvokeAsync();
            // Another worker claimed this run, or a stage of it, first. The work is in progress there, not refused.
            if (result.Status is { Status: SchedulingStatus.Denied, Reason: SchedulingReason.NotEligible,
                Job: { State: ScheduledState.Leased or ScheduledState.Dispatching } claimed })
                result = (new(SchedulingStatus.Deferred, claimed.Reason, claimed.Work.Id == run ? claimed : job), null);
        }
        catch (Exception)
        {
            await RecordOutcomeAsync(GovernanceOutcome.Unconfirmed, null);
            throw;
        }
        await RecordOutcomeAsync(result.Status.Status switch
        {
            SchedulingStatus.Applied => GovernanceOutcome.Resolved,
            SchedulingStatus.AlreadyApplied => GovernanceOutcome.Replayed,
            SchedulingStatus.Deferred => GovernanceOutcome.Unconfirmed,
            _ => GovernanceOutcome.Denied
        }, result.Status.Reason);
        if (result.Output is not null)
        {
            var disclose = await MayDiscloseAsync();
            await RecordOutcomeAsync(disclose ? GovernanceOutcome.Allowed : GovernanceOutcome.Denied,
                disclose ? null : SchedulingReason.PolicyDenied, GovernanceRule.EngineeringDisclosure);
            if (!disclose) return (new(SchedulingStatus.NotFound), null);
            if (continuation is not null && !await MayDiscloseAsync())
            {
                await RecordOutcomeAsync(GovernanceOutcome.Denied, SchedulingReason.PolicyDenied, GovernanceRule.EngineeringDisclosure);
                return (new(SchedulingStatus.NotFound), null);
            }
        }
        return result;

        async Task<bool> MayDiscloseAsync() => hasCurrentIdentity?.Invoke() != false &&
            (intent is null || scoped?.IsIntentCurrent(intent) == true && storage is IEngineeringIntentScheduling intentStore &&
                await intentStore.IsEngineeringIntentCurrentAsync(intent.Intent, intent.Source, token)) &&
            (direct || boundProjection || (await scheduler.ReadBacklogAuthorityAsync(workspace, task, principal, token))?.Scope == authority.Scope) &&
            (intent?.Intent.Policy.SourceKind != "remote-git" ||
                scoped is not null && await scoped.CheckIntentSourceAuthorityAsync(intent, token)) &&
            hasCurrentIdentity?.Invoke() != false && (intent is null || scoped?.IsIntentCurrent(intent) == true);

        Task RecordOutcomeAsync(GovernanceOutcome outcome, SchedulingReason? reason,
            GovernanceRule rule = GovernanceRule.EngineeringContinuation)
        {
            if (continuation is null) return Task.CompletedTask;
            return RecordAsync();

            async Task RecordAsync()
            {
                using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await continuation.RecordGovernanceDecisionAsync(new(rule, outcome, request,
                    principal, IEngineeringContinuationAuthority.ResourceDigest(task, run, checkpoint.Id),
                    checkpoint.Inputs.EngineeringPolicyDigest, After: (int?)reason)
                { Workspace = workspace, Recipient = rule == GovernanceRule.EngineeringDisclosure ? principal : null },
                    outcome == GovernanceOutcome.Denied ? SecurityDecision.AuthorityDenied :
                    SecurityDecision.AuthorityAllowed, budget.Token);
            }
        }

        async Task<(SchedulingResult, EngineeringModeOutput?)> InvokeAsync()
        {
            var recovered = await scheduler.ReconcileRetainedEngineeringOutcomeAsync(workspace, job, registry, token);
            if (recovered is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied)
            {
                var evidence = await scheduler.ReadEngineeringRunAsync(run, token);
                if (!evidence.HasExactReceipt || evidence.HasConflictingReceipt ||
                    evidence.Job is not { State: ScheduledState.Completed, TerminalConfirmed: true } retained ||
                    evidence.Current?.Id != checkpoint.Id || retained.Work.Id != job.Work.Id || retained.Work.WorkVersion != job.Work.WorkVersion || !await MayDiscloseAsync())
                    return (new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable), null);
                job = retained;
                if (definition.Mode != WorkflowMode.Build)
                {
                    var response = outputs is not null && job.DispatchId is { } dispatch
                        ? await ReadPersistedOutputAsync(evidence, dispatch, token) : null;
                    var recoveredOutput = EngineeringModeOutput.Parse(definition.Mode, response);
                    return recoveredOutput is null
                        ? (new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable, job), null)
                        : (new(recovered, SchedulingReason.None, job), recoveredOutput);
                }
            }
            if (definition.Mode == WorkflowMode.Build && intent is not null && scoped is IEngineeringIntentBuildPlans localBuild)
            {
                if (checkpoint.Inputs.StageGraph is not null)
                    return (await ContinueGeneratedBuildAsync(workspace, task, principal, job, checkpoint, reading, token,
                        durableImportedBuild ? CurrentRecordedIdentity : CurrentIdentity,
                        () => Controls.MayDispatch(job.Work.ProviderId) && hasCurrentIdentity?.Invoke() != false &&
                            scoped?.IsIntentInvocationCurrent(intent) == true, stageRecovery), null);
                reading.Observed = null;
                if (outputs is null) return (new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable), null);
                if (job.State != ScheduledState.Completed)
                {
                    var scheduled = new ScheduledExecution(scheduler, persistence, registry,
                        new InferenceResolver(plans, registry, checkpoint.Inputs, clock), clock, Controls,
                        (dispatch, result, ct) => outputs.StageAsync(dispatch, result.FinalResponse!, ct),
                        result => result.Outcome == CoordinatedExecutionOutcome.Succeeded &&
                            GeneratedBuildPolicy.ResponseFits(result.FinalResponse, GeneratedBuildPolicy.DefaultResponseBytes), CurrentIdentity)
                        {
                            EngineeringIntent = intent,
                            CheckSourceAuthority = intent.Intent.Policy.SourceKind == "remote-git"
                                ? ct => scoped.CheckIntentSourceAuthorityAsync(intent, ct) : null
                        };
                    var authored = await scheduled.RunAsync(run, Worker, TimeSpan.FromMinutes(6), token);
                    if (authored.Scheduling.Job?.State != ScheduledState.Completed)
                        return (authored.Scheduling, null);
                }
                var evidence = await scheduler.ReadEngineeringRunAsync(run, token);
                if (evidence.Job is not { State: ScheduledState.Completed, TerminalConfirmed: true, DispatchId: { } dispatchId } ||
                    evidence.Current is not { Kind: ClarificationEventKind.Dispatched } dispatched ||
                    dispatched.Inputs.EngineeringIntent != intent || !evidence.HasExactReceipt || evidence.HasConflictingReceipt)
                    return (new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable), null);
                var verification = intent.Intent.Policy.SourceKind == "remote-git" ? storage as IRemoteBuildVerification : null;
                if (verification is not null)
                {
                    var claim = await verification.ClaimRemoteBuildVerificationAsync(intent, dispatched.Id, dispatchId, token);
                    if (claim != SchedulingStatus.Applied)
                        return (claim == SchedulingStatus.Deferred
                            ? new(claim, SchedulingReason.PolicyDeferred, evidence.Job) : new(claim), null);
                }
                if (!await MayDiscloseAsync() || await ReadPersistedOutputAsync(evidence, dispatchId, token) is not { } response)
                    return (new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable), null);
                var verified = await localBuild.VerifyIntentBuildAsync(intent, dispatchId, response, MayDiscloseAsync, token);
                if (verification is not null &&
                    (verified.Result.Status is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied or SchedulingStatus.Denied))
                {
                    var verificationPassed = verified.Result.Status is SchedulingStatus.Applied or SchedulingStatus.AlreadyApplied;
                    if (!await MayDiscloseAsync() || (verificationPassed && verified.CandidateReference is null) ||
                        !await verification.CompleteRemoteBuildVerificationAsync(intent, dispatched.Id, dispatchId,
                            verified.CandidateReference, token))
                        return (new(SchedulingStatus.Deferred, SchedulingReason.PolicyDeferred), null);
                }
                // The settled author tells the caller which run is still in progress.
                return (verified.Result.Status == SchedulingStatus.Deferred
                    ? verified.Result with { Job = evidence.Job } : verified.Result, null);
            }
            if (definition.Mode == WorkflowMode.Build)
            {
                if (plans is IGeneratedEngineeringCatalog)
                    return (await ContinueGeneratedBuildAsync(workspace, task, principal, job, checkpoint, reading, token, hasCurrentIdentity), null);
                reading.Observed = null;
                SchedulingResult built = build is null ? new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable) :
                    await build.RunAsync(job.Work, Worker, token, Controls, hasCurrentIdentity);
                return (built, null);
            }

            reading.Observed = null;
            var resolver = new InferenceResolver(plans, registry, checkpoint.Inputs, clock);
            var execution = new ScheduledExecution(scheduler, persistence, registry, resolver, clock, Controls,
                outputs is null ? null : (dispatch, receipt, ct) =>
                    outputs.StageAsync(dispatch, receipt.FinalResponse!, ct),
                outputs is null ? null : receipt => receipt.Outcome == CoordinatedExecutionOutcome.Succeeded &&
                    EngineeringModeOutput.Parse(definition.Mode, receipt.FinalResponse) is not null,
                intent is null ? hasCurrentIdentity : CurrentIdentity) { EngineeringIntent = intent };
            var inference = await execution.RunAsync(run, Worker, TimeSpan.FromMinutes(6), token);
            var output = inference.Execution is { Outcome: CoordinatedExecutionOutcome.Succeeded } accepted
                ? EngineeringModeOutput.Parse(definition.Mode, accepted.FinalResponse) : null;
            return (inference.Execution is not null && output is null && inference.Scheduling.Status == SchedulingStatus.Applied
                ? new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable, inference.Scheduling.Job)
                : inference.Scheduling, output);
        }

        async Task<(SchedulingResult, EngineeringModeOutput?)> Refuse(SchedulingStatus status, SchedulingReason reason,
            BuildReasonCode? buildReason = null)
        {
            await RecordDenialAsync(GovernanceRule.EngineeringContinuation, principal, request, reason, token);
            return (new SchedulingResult(status, status == SchedulingStatus.NotFound ? SchedulingReason.None : reason)
                { BuildReason = buildReason }, null);
        }
    }

    private Task RecordDenialAsync(GovernanceRule rule, Guid actor, Guid request, SchedulingReason reason,
        CancellationToken token) => storage is IGovernanceDecisionJournal journal
        ? journal.RecordGovernanceDecisionAsync(new(rule, GovernanceOutcome.Denied, request, Actor: Actor(actor), After: (int)reason),
            SecurityDecision.AuthorityDenied, token) : Task.CompletedTask;

    private static Guid? Actor(Guid actor) => actor == Guid.Empty ? null : actor;

    public Task<SchedulingResult> CancelAsync(Guid workspace, Guid task, Guid principal, Guid run, CancellationToken token) =>
        CancelAsync(workspace, task, principal, run, null, token);

    public Task<SchedulingResult> RevokeBuildRunAsync(Guid workspace, Guid task, Guid run, Guid actor, Guid operation,
        Func<bool> currentIdentity, CancellationToken token) =>
        storage is IBuildRunRevocationStore revocations
            ? revocations.RevokeBuildRunAsync(workspace, task, run, actor, operation, currentIdentity, token)
            : Task.FromResult(new SchedulingResult(SchedulingStatus.NotFound));

    public async Task<SchedulingResult> CancelAsync(Guid workspace, Guid task, Guid principal, Guid run,
        Func<bool>? hasCurrentIdentity, CancellationToken token)
    {
        var result = await scheduler.ApplyAsync(new SchedulingMutation.CancelEngineering(workspace, task, principal, run)
            { HasCurrentIdentity = hasCurrentIdentity }, token);
        // The author of a Build without stages settles before the checks, which can still wait for another Build. The
        // transition above has confirmed the requester's authority and found nothing left to cancel in the job itself.
        if (result is not { Status: SchedulingStatus.Conflict, Job: { State: ScheduledState.Completed, DispatchId: { } dispatch } settled } ||
            plans is not IEngineeringIntentBuildPlans builds ||
            (await scheduler.ReadCheckpointAsync(run, 0, token)).Current?.Inputs is not
                { StageGraph: null, EngineeringIntent: { Intent.Mode: WorkflowMode.Build } binding }) return result;
        if (hasCurrentIdentity?.Invoke() == false) return new(SchedulingStatus.NotFound);
        return await builds.CancelIntentBuildChecksAsync(binding, dispatch, token) is { } cancelled
            ? new(cancelled, SchedulingReason.Cancelled, settled) : result;
    }

    public Task<EngineeringCandidate?> ReadCandidateAsync(Guid workspace, Guid task, Guid principal, Guid run,
        CancellationToken token) => ReadCandidateAsync(workspace, task, principal, run, token, null, null);

    public async Task<EngineeringCandidate?> ReadCandidateAsync(Guid workspace, Guid task, Guid principal, Guid run,
        CancellationToken token, int? maximumRows, int? maximumBytes)
    {
        if (build is null && generatedCandidates is null) return null;
        if (storage is IEngineeringPresentationReader reader && maximumRows == null && maximumBytes == null)
        {
            var rows = await reader.ReadPresentationRowsAsync(workspace,task,principal,run,EngineeringPresentationKind.Candidate,token);
            return rows == null ? null : await ReadAcceptedCandidateAsync(rows,token);
        }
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
        var checkpoint = snapshot.Clarifications.LastOrDefault(entry => entry.JobId == run);
        if (checkpoint?.Inputs is { StageGraph: not null, EngineeringIntent.Intent: { Imported: true } intent })
            return EngineeringRunEvidence.FromSnapshot(snapshot, run).AcceptedIntegratedCandidate is { } reference &&
                plans is IEngineeringIntentBuildPlans intentPlans
                ? await intentPlans.ReadAcceptedIntentCandidateAsync(intent, reference, token) : null;
        return generatedCandidates is not null && plans is IGeneratedEngineeringCatalog
            ? await generatedCandidates.ReadAcceptedAsync(snapshot, run, token)
            : build is null ? null : await build.ReadAcceptedAsync(snapshot, run, token);
    }

    public async Task<PresentedEngineering<EngineeringCandidate>?> ReadCandidatePresentationAsync(Guid workspace,Guid task,Guid actor,Guid run,CancellationToken token)
    {
        var rows=await ReadPresentationRowsAsync(workspace,task,actor,run,EngineeringPresentationKind.Candidate,token);
        return rows!=null && await ReadAcceptedCandidateAsync(rows,token) is { } candidate ? new(rows.Binding,candidate) : null;
    }

    private async Task<EngineeringCandidate?> ReadAcceptedCandidateAsync(EngineeringPresentationRows rows, CancellationToken token)
    {
        var intent = rows.Snapshot.Clarifications.LastOrDefault(entry => entry.JobId == rows.Binding.Run)
            ?.Inputs.EngineeringIntent?.Intent;
        EngineeringCandidate? candidate;
        if (rows.Binding.Kind == EngineeringPresentationKind.Candidate && intent is not null)
        {
            if (plans is not IEngineeringIntentBuildPlans intentPlans || rows.Binding.CandidateReference is not { } reference)
                return null;
            candidate = await intentPlans.ReadAcceptedIntentCandidateAsync(intent, reference, token);
        }
        else
        {
            candidate = generatedCandidates != null && plans is IGeneratedEngineeringCatalog
                ? await generatedCandidates.ReadAcceptedAsync(rows.Snapshot,rows.Binding.Run,token)
                : build == null ? null : await build.ReadAcceptedAsync(rows.Snapshot,rows.Binding.Run,token);
        }
        return candidate?.Run==rows.Binding.Run && candidate.TaskRevision==rows.Binding.Revision ? candidate : null;
    }

    public async Task<PresentedEngineering<ReviewedBuild>?> ReadReviewPresentationAsync(Guid workspace,Guid task,Guid actor,Guid run,CancellationToken token)
    {
        var rows=await ReadPresentationRowsAsync(workspace,task,actor,run,EngineeringPresentationKind.Review,token);
        if (rows==null) return null;
        if (plans is IIntentDraftPublication intentDrafts &&
            await intentDrafts.ReadIntentDraftReviewAsync(rows.Binding, token) is { } remote)
            return new(rows.Binding, remote.Review) { RemoteSource = remote.Source };
        var candidate = await ReadAcceptedCandidateAsync(rows,token);
        if (candidate == null) return null;
        var inspected = await InspectReviewAsync(rows.Binding.Workspace,rows.Binding.TaskId,rows.Binding.Actor,rows.Binding.Run,token,candidate);
        return inspected?.Plan.ComputePolicyDigest()==rows.Binding.Policy ? new(rows.Binding,inspected.Value.Review) : null;
    }

    public async Task<ReviewedBuild?> ReadReviewAsync(Guid workspace, Guid task, Guid principal, Guid run,
        CancellationToken token)
    {
        var inspected = await InspectReviewAsync(workspace, task, principal, run, token);
        return inspected?.Review;
    }

    private async Task<(ReviewedBuild Review, EngineeringSubmissionPlan Plan, DraftPublicationPlan? Publication)?> InspectReviewAsync(
        Guid workspace, Guid task, Guid principal, Guid run, CancellationToken token, EngineeringCandidate? prepared = null,
        bool preparePublication = false, DraftPublicationPlan? prior = null)
    {
        var candidate = prepared ?? await ReadCandidateAsync(workspace, task, principal, run, token);
        if (candidate is null || (build is null && generatedCandidates is null)) return null;
        var review = generatedCandidates is not null && plans is IGeneratedEngineeringCatalog
            ? await generatedCandidates.ReadReviewAsync(candidate, token)
            : build is null ? null : await build.ReadReviewAsync(candidate, token);
        if (review is null) return null;
        var authority = await scheduler.ReadBacklogAuthorityAsync(workspace, task, principal, token);
        if (authority is null || authority.Scope.Revision != candidate.TaskRevision) return null;
        var publication = preparePublication && plans is IDraftPublicationPlans draftPlans
            ? await draftPlans.PrepareDraftPublicationAsync(authority, run, token) : prior;
        var plan = preparePublication ? publication?.Initial : prior is not null ? await prior.Recheck(authority, token) :
            await plans.PrepareAsync(authority, WorkflowMode.Build, run, token);
        if (plan is null || plan.Work.Id != run || plan.Work.WorkVersion != candidate.TaskRevision ||
            plan.Action.Mode != WorkflowMode.Build || plan.Step.Inputs.Mode != WorkflowMode.Build ||
            !plan.Action.Repositories.SetEquals(candidate.BaseRevisions.Keys) ||
            !plan.Action.Repositories.IsSubsetOf(plan.Step.Repositories)) return null;
        return (review, plan, publication);
    }

    public Task<DraftReviewManifest?> PrepareDraftAsync(Guid workspace, Guid task, Guid principal,
        Guid run, CancellationToken token) => PrepareDraftAsync(workspace,task,principal,run,token,null);

    private async Task<DraftReviewManifest?> PrepareDraftAsync(Guid workspace, Guid task, Guid principal,
        Guid run, CancellationToken token, EngineeringPresentationRows? presentation) =>
        (await PrepareDraftDetailsAsync(workspace, task, principal, run, token, presentation))?.Manifest;

    private sealed record PreparedDraft(DraftReviewManifest Manifest, DraftPublicationPlan? Publication, bool RemoteIntent = false);

    private async Task<PreparedDraft?> PrepareDraftDetailsAsync(Guid workspace, Guid task, Guid principal,
        Guid run, CancellationToken token, EngineeringPresentationRows? presentation = null,
        bool preparePublication = false, PreparedDraft? prior = null)
    {
        if (gitReviews is null) return null;
        if (plans is IIntentDraftPublication intentDrafts &&
            await intentDrafts.PrepareIntentDraftAsync(workspace, task, run, principal, prior?.Manifest, token) is { } remote)
        {
            var remoteReference = presentation?.Binding.CandidateReference ??
                (storage is IDraftPublicationEvidenceReader evidence ? await evidence.ReadPublicationEvidenceAsync(
                    workspace, task, principal, run, remote.TaskRevision, remote.PolicyDigest, token) : null);
            return remoteReference == remote.AcceptedEvidence ? new(remote, null, RemoteIntent: true) : null;
        }
        var candidate = presentation == null ? null : await ReadAcceptedCandidateAsync(presentation,token);
        if (presentation != null && candidate == null) return null;
        if (await InspectReviewAsync(workspace, task, principal, run, token, candidate, preparePublication,
                prior?.Publication) is not { } inspected) return null;
        var (review, plan, publication) = inspected;
        if (!review.Candidate.RequiredChecksPassed(plan.Step.RequiredChecks) ||
            executableCheck is not null && !review.Candidate.Checks.Any(c => c.Name == IEngineeringExecutableCheck.EvidenceName) ||
            !plan.Step.RequiredChecks.SetEquals(plan.Action.Checks)) return null;
        using var publicationSpan = EngineTrace.Start(EngineOperation.PublicationPreparation, run, workspace, task);
        var git = prior is null ? await gitReviews.VerifyAsync(workspace, principal, review, token) :
            gitReviews is ICurrentDraftReview current && await current.IsCurrentAsync(prior.Manifest, token)
                ? prior.Manifest.Git : null;
        if (git is null) return null;
        var report = DraftReviewManifest.Report(review.Candidate);
        var policy = plan.ComputePolicyDigest();
        var requiredChecks = executableCheck is null ? plan.Step.RequiredChecks :
            plan.Step.RequiredChecks.Add(IEngineeringExecutableCheck.EvidenceName);
        var checks = requiredChecks.Order(StringComparer.Ordinal).ToImmutableArray();
        var reference = presentation is not null
            ? presentation.Binding.Policy == policy ? presentation.Binding.CandidateReference : null
            : storage is IDraftPublicationEvidenceReader reader
                ? await reader.ReadPublicationEvidenceAsync(workspace, task, principal, run, review.Candidate.TaskRevision, policy, token)
                : await storage.TransactAsync(tx => tx.PublicationEvidence(workspace, task, principal, run,
                    review.Candidate.TaskRevision, policy), token);
        return reference == null ? null : new(new(workspace, task, run, principal,
            review.Candidate.TaskRevision, git, review.Candidate.DiffDigest, report, policy, reference, checks), publication);
    }

    public Task<DraftReviewManifest?> PresentDraftReviewAsync(Guid workspace, Guid task, Guid principal, Guid run,
        Func<bool> hasCurrentIdentity, CancellationToken token) =>
        PresentDraftReviewAsync(workspace,task,principal,run,hasCurrentIdentity,token,null);

    public async Task<PresentedEngineering<DraftReviewManifest>?> ReadManifestPresentationAsync(Guid workspace,Guid task,Guid actor,Guid run,
        Func<bool> current,CancellationToken token)
    {
        var rows=await ReadPresentationRowsAsync(workspace,task,actor,run,EngineeringPresentationKind.PublicationManifest,token);
        if (rows==null)
        {
            await JournalDraftAsync(DraftGovernanceStage.ReviewDenied,null,null,GovernanceRule.DraftReview,GovernanceOutcome.Denied,actor,Guid.NewGuid(),token);
            return null;
        }
        var manifest=await PresentDraftReviewAsync(workspace,task,actor,run,current,token,rows);
        return manifest != null && manifest.TaskRevision==rows.Binding.Revision && manifest.AcceptedEvidence==rows.Binding.CandidateReference &&
            manifest.PolicyDigest==rows.Binding.Policy ? new(rows.Binding,manifest) : null;
    }

    private async Task<DraftReviewManifest?> PresentDraftReviewAsync(Guid workspace, Guid task, Guid principal, Guid run,
        Func<bool> hasCurrentIdentity, CancellationToken token, EngineeringPresentationRows? presentation)
    {
        var manifest = await PrepareDraftAsync(workspace, task, principal, run, token,presentation);
        if (!hasCurrentIdentity()) manifest = null;
        await JournalDraftAsync(manifest is null ? DraftGovernanceStage.ReviewDenied : DraftGovernanceStage.ReviewPresented,
            manifest, null, GovernanceRule.DraftReview, manifest is null ? GovernanceOutcome.Denied : GovernanceOutcome.Allowed,
            principal, Guid.NewGuid(), token);
        return manifest;
    }

    public Task<SchedulingResult> ApproveDraftAsync(Guid workspace, Guid task, Guid principal, Guid run,
        string reviewedDigest, CancellationToken token) =>
        ApproveDraftAsync(workspace, task, principal, run, reviewedDigest, () => true, token);

    public async Task<SchedulingResult> ApproveDraftAsync(Guid workspace, Guid task, Guid principal, Guid run,
        string reviewedDigest, Func<bool> hasCurrentIdentity, CancellationToken token)
    {
        var request = Guid.NewGuid();
        var manifest = await PrepareDraftAsync(workspace, task, principal, run, token);
        if (manifest is null || manifest.Seal() != reviewedDigest)
        {
            await JournalDraftAsync(DraftGovernanceStage.ApprovalRejected, hasCurrentIdentity() ? manifest : null,
                DraftPublishState.Conflict, GovernanceRule.DraftApproval, GovernanceOutcome.Conflict, principal, request, token);
            return new(SchedulingStatus.Conflict);
        }
        // The synced copy can be older than the issue, so ask its source before recording a person's approval.
        var intent = (await scheduler.ReadEngineeringRunAsync(run, token)).Current?.Inputs.EngineeringIntent?.Intent;
        var source = await CheckTaskSourceAsync(workspace, task, principal, intent, hasCurrentIdentity, token);
        if (source != TaskSourceState.Current)
        {
            var refused = DraftPublishResult.Refused(source);
            var changed = source == TaskSourceState.Changed;
            await JournalDraftAsync(DraftGovernanceStage.ApprovalRejected, hasCurrentIdentity() ? manifest : null, refused.State,
                GovernanceRule.DraftApproval, changed ? GovernanceOutcome.Conflict : GovernanceOutcome.Denied, principal, request, token);
            return new(changed ? SchedulingStatus.Conflict : SchedulingStatus.Denied,
                changed ? SchedulingReason.None : SchedulingReason.WorkUnavailable)
                { BuildReason = refused.BuildReason, TaskSource = source };
        }
        return await scheduler.ApplyAsync(new SchedulingMutation.ApproveDraft(manifest, reviewedDigest, hasCurrentIdentity, request), token);
    }

    public Task<DraftPublishResult> PublishApprovedAsync(Guid workspace, Guid task, Guid principal,
        Guid run, string digest, CancellationToken token) =>
        PublishApprovedAsync(workspace, task, principal, run, digest, () => true, token);

    public async Task<DraftPublishResult> PublishApprovedAsync(Guid workspace, Guid task, Guid principal,
        Guid run, string digest, Func<bool> hasCurrentIdentity, CancellationToken token)
    {
        var request = Guid.NewGuid();
        if (!Controls.PublicationEnabled || publisher is null)
        {
            await PublicationDecision(DraftGovernanceStage.PublicationDenied, null, DraftPublishState.Unavailable, GovernanceOutcome.Denied);
            return new(DraftPublishState.Unavailable);
        }
        var draft = await scheduler.ReadDraftHistoryAsync(digest, token);
        var intent = draft.Intents.SingleOrDefault(i => i.Digest == digest);
        var checkedPublisher = publisher as IEffectCheckedDraftPublisher;
        var useScopedChecks = checkedPublisher is not null && plans is IDraftPublicationPlans && gitReviews is ICurrentDraftReview;
        if (intent is null || intent.Manifest.Workspace != workspace || intent.Manifest.Task != task ||
            intent.Manifest.Run != run || intent.Manifest.Reviewer != principal || !Controls.PublicationEnabled || !hasCurrentIdentity())
        {
            await PublicationDecision(DraftGovernanceStage.PublicationDenied, null, DraftPublishState.Conflict, GovernanceOutcome.Conflict);
            return new(DraftPublishState.Conflict);
        }
        var buildIntent = (await scheduler.ReadEngineeringRunAsync(run, token)).Current?.Inputs.EngineeringIntent?.Intent;
        if (draft.Events.Any(e => e.Digest == digest && e.Receipt is not null))
        {
            // A sealed Build replays its receipt from the recorded commit. Every other run must still prepare the
            // same candidate, so a moved base keeps refusing the replay.
            if (buildIntent?.Policy.BuildPolicy is null &&
                (await PrepareDraftDetailsAsync(workspace, task, principal, run, token, preparePublication: useScopedChecks))
                    ?.Manifest.Seal() != digest)
            {
                await PublicationDecision(DraftGovernanceStage.PublicationDenied, null, DraftPublishState.Conflict, GovernanceOutcome.Conflict);
                return new(DraftPublishState.Conflict);
            }
            var replay = await DiscloseReceiptAsync(workspace, task, principal, run, digest,
                () => Controls.PublicationEnabled && hasCurrentIdentity(), token);
            await PublicationDecision(replay.State == DraftPublishState.Published ? DraftGovernanceStage.PublicationReplayed :
                DraftGovernanceStage.PublicationDenied, replay.State == DraftPublishState.Published ? intent.Manifest : null,
                replay.State, replay.State == DraftPublishState.Published ? GovernanceOutcome.Replayed : GovernanceOutcome.Denied);
            return replay;
        }
        if (buildIntent is { Mode: WorkflowMode.Build, Policy.BuildPolicy: null } legacy &&
            storage is IEngineeringIntentScheduling legacyRuns && await legacyRuns.IsUnclassifiedLegacyBuildAsync(legacy, token))
        {
            await PublicationDecision(DraftGovernanceStage.PublicationDenied, intent.Manifest, DraftPublishState.Conflict, GovernanceOutcome.Conflict);
            return new(DraftPublishState.Conflict) { BuildReason = BuildReasonCode.LegacyStateUnclassified };
        }
        var recordedManifest = buildIntent?.Policy.BuildPolicy is not null && plans is IIntentDraftPublication
            ? new PreparedDraft(intent.Manifest, null, RemoteIntent: true) : null;
        var prepared = await PrepareDraftDetailsAsync(workspace, task, principal, run, token,
            preparePublication: useScopedChecks, prior: recordedManifest);
        if (prepared?.Manifest.Seal() != digest ||
            !Controls.PublicationEnabled || !hasCurrentIdentity())
        {
            await PublicationDecision(DraftGovernanceStage.PublicationDenied, null, DraftPublishState.Conflict, GovernanceOutcome.Conflict);
            return new(DraftPublishState.Conflict);
        }
        var claimed = !draft.Events.IsEmpty;
        var taskSource = TaskSourceState.Current;
        string? taskReference = null;
        // An earlier request may already have opened the pull request. Finding it again needs no check of the issue.
        if (!claimed && !await TaskSourceCurrent(token))
        {
            var refused = DraftPublishResult.Refused(taskSource);
            await PublicationDecision(DraftGovernanceStage.PublicationDenied, intent.Manifest, refused.State,
                taskSource == TaskSourceState.Changed ? GovernanceOutcome.Conflict : GovernanceOutcome.Denied);
            return refused;
        }
        await PublicationDecision(DraftGovernanceStage.PublicationRequested, intent.Manifest, null, GovernanceOutcome.Allowed);
        var continuation = publisher as IContinuableDraftPublisher;
        var stages = draft.Continuations.Select(e => e.Stage).ToHashSet();
        // The source is checked again before the draft intent and once more before the draft request.
        var effect = intent with { ExecutionPolicy = buildIntent?.Policy.BuildPolicy, SourceReference = () => taskReference };
        var result = useScopedChecks
            ? await checkedPublisher!.ContinueWithEffectChecksAsync(effect, claimed, stages, StillCurrent,
                VerifyEffect, ClaimBranch, Advance, token)
            : continuation is null ? await publisher.PublishAsync(effect, StillApproved, ClaimBranch, token, claimed) :
                await continuation.ContinueAsync(effect, claimed, stages, StillApproved, ClaimBranch, Advance, token);

        async Task<bool> ClaimBranch(CancellationToken ct)
        {
            if (claimed || useScopedChecks && !await StillApproved(ct)) return false;
            claimed = (await scheduler.ApplyAsync(new SchedulingMutation.ClaimDraft(run, digest,
                () => Controls.PublicationEnabled && hasCurrentIdentity(), request) { Continuable = continuation is not null },
                ct)).Status == SchedulingStatus.Applied;
            return claimed;
        }

        async Task<bool> Advance(DraftContinuationStage stage, CancellationToken ct)
        {
            // Check the issue before recording the draft intent. After it, a retry only looks for an existing draft.
            if (stage == DraftContinuationStage.DraftIntent && !await VerifyEffect(ct)) return false;
            using var recording = new CancellationTokenSource(DraftRecordingBudget(effect.ExecutionPolicy));
            var status = (await scheduler.ApplyAsync(new SchedulingMutation.AdvanceDraft(run, digest, stage,
                () => Controls.PublicationEnabled && hasCurrentIdentity()),
                stage == DraftContinuationStage.DraftIntent ? ct : recording.Token)).Status;
            return status == SchedulingStatus.Applied ||
                stage != DraftContinuationStage.DraftIntent && status == SchedulingStatus.AlreadyApplied;
        }
        if (result is { State: not DraftPublishState.Published, PullRequest: null, BuildReason: null } &&
            taskSource != TaskSourceState.Current)
            result = DraftPublishResult.Refused(taskSource);
        if (result.State != DraftPublishState.Published)
        {
            if (result.BuildReason == BuildReasonCode.BaseAdvanced && buildIntent is not null &&
                hasCurrentIdentity() && storage is IBuildRunFaultStore faults)
                await faults.RecordBuildRunFaultAsync(buildIntent, BuildReasonCode.BaseAdvanced, token);
            // A claim can survive both a lost acknowledgement and process interruption.
            // The persisted claim, rather than a retryable adapter result, remains authoritative.
            await PublicationDecision(claimed ? DraftGovernanceStage.PublicationUnconfirmed :
                DraftGovernanceStage.PublicationDenied, intent.Manifest, result.State,
                claimed ? GovernanceOutcome.Unconfirmed : GovernanceOutcome.Denied);
            return result.PullRequest is null ? result : new(DraftPublishState.Conflict);
        }
        if (result.PullRequest is not { } receipt) return new(DraftPublishState.Conflict);
        using var recording = new CancellationTokenSource(DraftRecordingBudget(effect.ExecutionPolicy));
        if ((await scheduler.ApplyAsync(new SchedulingMutation.DraftReceipt(run, digest, receipt, request),
                recording.Token)).Status != SchedulingStatus.Applied)
            return new(DraftPublishState.Conflict);
        return await DiscloseReceiptAsync(workspace, task, principal, run, digest, hasCurrentIdentity, recording.Token);

        Task PublicationDecision(DraftGovernanceStage stage, DraftReviewManifest? manifest,
            DraftPublishState? state, GovernanceOutcome outcome) =>
            JournalDraftAsync(stage, manifest, state, GovernanceRule.DraftPublication, outcome, principal, request, token);

        Task<bool> StillCurrent(CancellationToken ct) => CheckApproval(ct, useScopedChecks ? prepared : null);
        Task<bool> StillApproved(CancellationToken ct) => prepared?.RemoteIntent == true
            ? CheckRemoteApprovalAsync(ct) : CheckApproval(ct, null);

        // Each external effect asks the source, also the draft request after its recorded intent. Lookups do not.
        async Task<bool> VerifyEffect(CancellationToken ct) =>
            await StillApproved(ct) && await TaskSourceCurrent(ct) && Controls.PublicationEnabled && hasCurrentIdentity();

        async Task<bool> TaskSourceCurrent(CancellationToken ct)
        {
            taskReference = null;
            taskSource = await CheckTaskSourceAsync(workspace, task, principal, buildIntent, hasCurrentIdentity, ct,
                issue => taskReference = issue);
            return taskSource == TaskSourceState.Current;
        }

        async Task<bool> CheckRemoteApprovalAsync(CancellationToken ct) =>
            await StillCurrent(ct) && plans is IIntentDraftPublication remote &&
            await remote.CheckIntentDraftAuthorityAsync(intent.Manifest, requireCurrentBase: true, ct) &&
            Controls.PublicationEnabled && hasCurrentIdentity();

        async Task<bool> CheckApproval(CancellationToken ct, PreparedDraft? prior) =>
            Controls.PublicationEnabled && hasCurrentIdentity() &&
            (await PrepareDraftDetailsAsync(workspace, task, principal, run, ct, prior: prior))?.Manifest.Seal() == digest &&
            Controls.PublicationEnabled && hasCurrentIdentity();
    }

    public Task<DraftPublishResult> ReconcilePublicationAsync(Guid workspace, Guid task, Guid principal,
        Guid run, string digest, CancellationToken token) =>
        ReconcilePublicationAsync(workspace, task, principal, run, digest, () => true, token);

    public async Task<DraftPublishResult> ReconcilePublicationAsync(Guid workspace, Guid task, Guid principal,
        Guid run, string digest, Func<bool> hasCurrentIdentity, CancellationToken token)
    {
        var request = Guid.NewGuid();
        var claim = await storage.TransactAsync(tx => tx.FindClaimForReconciliation(workspace, task, principal, run, digest), token);
        if (claim is null || !hasCurrentIdentity())
        {
            await ReconciliationDecision(DraftGovernanceStage.ReconciliationUnresolved, null, DraftPublishState.Conflict, GovernanceOutcome.Conflict);
            return new(DraftPublishState.Conflict);
        }
        if (claim.Value.Receipt is not null)
        {
            await ReconciliationDecision(DraftGovernanceStage.ReconciliationCompleted, claim.Value.Intent.Manifest,
                DraftPublishState.Published, GovernanceOutcome.Replayed);
            return await DiscloseReceiptAsync(workspace, task, principal, run, digest, hasCurrentIdentity, token);
        }
        if (!Controls.PublicationEnabled || publisher is not IDraftPublicationLookup lookup)
        {
            await ReconciliationDecision(DraftGovernanceStage.ReconciliationUnresolved, claim.Value.Intent.Manifest,
                DraftPublishState.Unavailable, GovernanceOutcome.Unconfirmed);
            return new(DraftPublishState.Unavailable);
        }
        await ReconciliationDecision(DraftGovernanceStage.ReconciliationRequested, claim.Value.Intent.Manifest, null, GovernanceOutcome.Allowed);
        var effect = claim.Value.Intent with { ExecutionPolicy = await ReadDraftExecutionPolicyAsync(run, token) };
        var result = await lookup.LookupAsync(effect, StillAuthorized, token);
        if (result.State != DraftPublishState.Published)
        {
            await ReconciliationDecision(DraftGovernanceStage.ReconciliationUnresolved, claim.Value.Intent.Manifest, result.State, GovernanceOutcome.Unconfirmed);
            return result.PullRequest is null ? result : new(DraftPublishState.Conflict);
        }
        if (result.PullRequest is not { } receipt) return new(DraftPublishState.Conflict);
        // Persist an exact effect already observed under current authority. A
        // later caller withdrawal or drain still prevents disclosure or a new lookup.
        using var recording = new CancellationTokenSource(DraftRecordingBudget(effect.ExecutionPolicy));
        var saved = await scheduler.ApplyAsync(new SchedulingMutation.DraftReceipt(run, digest, receipt, request)
            { IsReconciliation = true }, recording.Token);
        return saved.Status == SchedulingStatus.Applied
            ? await DiscloseReceiptAsync(workspace, task, principal, run, digest, hasCurrentIdentity, recording.Token)
            : new(DraftPublishState.Conflict);

        Task ReconciliationDecision(DraftGovernanceStage stage, DraftReviewManifest? manifest,
            DraftPublishState? state, GovernanceOutcome outcome) =>
            JournalDraftAsync(stage, manifest, state, GovernanceRule.DraftReconciliation, outcome, principal, request, token);

        async Task<bool> StillAuthorized(CancellationToken ct) => Controls.PublicationEnabled && hasCurrentIdentity() &&
            await storage.TransactAsync(tx => tx.FindClaimForReconciliation(workspace, task, principal, run, digest).HasValue, ct) &&
            ((await scheduler.ReadEngineeringRunAsync(run, ct)).Current?.Inputs.EngineeringIntent is null ||
                plans is IIntentDraftPublication remote && await remote.CheckIntentDraftAuthorityAsync(claim.Value.Intent.Manifest, requireCurrentBase: false, ct)) &&
            Controls.PublicationEnabled && hasCurrentIdentity();
    }

    private async Task<BuildExecutionPolicy?> ReadDraftExecutionPolicyAsync(Guid run, CancellationToken token) =>
        (await scheduler.ReadEngineeringRunAsync(run, token)).Current?.Inputs.EngineeringIntent?.Intent.Policy.BuildPolicy;

    private static TimeSpan DraftRecordingBudget(BuildExecutionPolicy? policy) => TimeSpan.FromSeconds(
        policy?.Stage(BuildStage.CreateDraft).StartToCloseSeconds ?? 5);

    private async Task<DraftPublishResult> DiscloseReceiptAsync(Guid workspace, Guid task, Guid principal, Guid run,
        string digest, Func<bool> hasCurrentIdentity, CancellationToken token)
    {
        if (!hasCurrentIdentity()) return new(DraftPublishState.Conflict);
        var stored = await storage.TransactAsync(tx =>
            tx.FindClaimForReconciliation(workspace, task, principal, run, digest)?.Receipt, token);
        return stored is not null && hasCurrentIdentity() ? new(DraftPublishState.Published, stored) : new(DraftPublishState.Conflict);
    }

    private Task JournalDraftAsync(DraftGovernanceStage stage, DraftReviewManifest? manifest,
        DraftPublishState? state, GovernanceRule rule, GovernanceOutcome outcome, Guid actor, Guid request, CancellationToken token) =>
        storage is IDraftGovernanceJournal journal ? journal.RecordDraftDecisionAsync(stage, manifest, state,
            new(rule, outcome, request, Actor(actor), manifest?.Seal(), manifest?.PolicyDigest), token) : Task.CompletedTask;

    private sealed class InferenceResolver(IEngineeringWorkflowPlans plans, ProviderRegistry registry,
        ScheduledStepInputs registered, TimeProvider clock, Guid? parentRun = null, string? role = null) : IGovernedScheduledExecutionResolver
    {
        public Task<ScheduledStepInputs> ResolveInputsAsync(ScheduledWork work, ClarificationEvent? checkpoint,
            CancellationToken cancellationToken) => Task.FromResult(registered);

        public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, CancellationToken cancellationToken) =>
            Task.FromResult<CoordinatedExecutionRequest?>(null);

        public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, ScheduledStepInputs inputs,
            CancellationToken cancellationToken) => ResolveAsync(work, inputs, cancellationToken, null);

        public async Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, ScheduledStepInputs inputs,
            CancellationToken cancellationToken, Func<CancellationToken, Task<EngineeringInferencePlan?>>? resolveStage)
        {
            using var routingSpan = EngineTrace.Start(EngineOperation.Routing, work.Id);
            var intent = registered.EngineeringIntent;
            if (inputs.EngineeringIntent != intent) return null;
            var proposal = resolveStage is not null ? await resolveStage(cancellationToken) : intent is not null
                ? plans is IEngineeringIntentWorkflowPlans scoped && scoped.IsIntentCurrent(intent)
                    ? await scoped.ResolveIntentAsync(intent, work, inputs, cancellationToken) : null
                : parentRun is { } parent && plans is IEngineeringStagePlans stages
                    ? await stages.ResolveStageAsync(work, inputs, parent, cancellationToken, role)
                    : await plans.ResolveAsync(work, inputs, cancellationToken);
            if (proposal is null || inputs.Definition is not { } definition ||
                (definition.Mode is not (WorkflowMode.Analyze or WorkflowMode.Assist) &&
                    !(definition.Mode == WorkflowMode.Build && intent is not null && plans is IEngineeringIntentBuildPlans)) ||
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
            if (intent is not null)
            {
                var receipt = execution.Execution.ContextReceipt;
                var grant = resolveStage is not null && role is not null ? registered.StageGraph?.Find(role) : null;
                if (proposal.Routing.IsFallback || (grant is { Qualification: { } qualification }
                    ? exact.ProviderId != grant.Provider || exact.Model != grant.Model ||
                        route.Version != qualification || !intent.MatchesStageReceipt(receipt, grant)
                    : exact != intent.Route || (intent.StableRouteVersion is { } stable
                        ? route.StableBinding != stable : route.Version != intent.RouteVersion) || !intent.MatchesReceipt(receipt)))
                    return null;
            }
            return execution;
        }
    }
}
