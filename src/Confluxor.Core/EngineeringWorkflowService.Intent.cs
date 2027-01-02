using Confluxor.Core.Observability;
using Confluxor.Core.Context;
using Confluxor.Core.Scheduling;

namespace Confluxor.Core.Workflows;

/// <summary>The durable input and exact qualified route for profile-bound inference.</summary>
public sealed record EngineeringIntentExecution(EngineeringRunIntent Intent, EngineeringSourceBaseline Source,
    RouteIdentity Route, string RouteVersion, string GrantRevision, decimal MaximumAllowanceUsd)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AcceptedAuthorRecovery? AuthorRecovery { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? StableRouteVersion { get; init; }

    internal bool MatchesReceipt(ExecutionContextReceipt? receipt) =>
        receipt is { } && receipt.RepositoryRevision == Source.Digest &&
        receipt.Model == Route.Model && receipt.Recipient == Route.ProviderId;

    internal bool MatchesStageReceipt(ExecutionContextReceipt? receipt, EngineeringStageGrant grant) =>
        grant.Qualification is null ? MatchesReceipt(receipt) :
        receipt is not null && receipt.RepositoryRevision == Source.Digest && receipt.Model == grant.Model &&
        receipt.Recipient == grant.Recipient && receipt.ModelRevisionReference == grant.Qualification;
}

/// <summary>Normalized plan and independently authorized exact per-run grant from trusted composition.</summary>
public sealed record EngineeringIntentPlan(EngineeringSubmissionPlan Plan, string GrantRevision, decimal MaximumAllowanceUsd)
{
    public AcceptedAuthorRecovery? AuthorRecovery { get; init; }
    public string? StableRouteVersion { get; init; }
}

public sealed record AdmittedReviewRenewal(EngineeringIntentExecution Binding, EngineeringStageGraph Graph);

/// <summary>
/// Trusted server composition for a profile-bound run. Read only from the verified source artifact,
/// and check the current profile, artifact and grant without starting any effect.
/// </summary>
public interface IEngineeringIntentWorkflowPlans : IEngineeringWorkflowPlans
{
    Task<EngineeringIntentPlan?> PrepareIntentAsync(EngineeringRunIntent intent, EngineeringSourceBaseline source,
        StepInputAuthority authority, CancellationToken token);

    bool IsIntentCurrent(EngineeringIntentExecution admission);

    bool IsIntentInvocationCurrent(EngineeringIntentExecution admission) => IsIntentCurrent(admission);

    Task<bool> CheckIntentSourceAuthorityAsync(EngineeringIntentExecution admission, CancellationToken token) =>
        Task.FromResult(IsIntentCurrent(admission));

    Task<EngineeringInferencePlan?> ResolveIntentAsync(EngineeringIntentExecution admission,
        ScheduledWork work, ScheduledStepInputs inputs, CancellationToken token);
}

public sealed record EngineeringIntentVerification(SchedulingResult Result, string? CandidateReference = null);

public interface IEngineeringIntentBuildPlans : IEngineeringIntentWorkflowPlans
{
    IEngineeringBuildBackend? IntentBuildBackend(EngineeringRunIntent intent);

    Task<bool> IsIntentBuildReadyAsync(EngineeringRunIntent intent, CancellationToken token) =>
        Task.FromResult(false);

    Task<EngineeringCandidate?> ReadAcceptedIntentCandidateAsync(EngineeringRunIntent intent, string reference,
        CancellationToken token) => Task.FromResult<EngineeringCandidate?>(null);

    Task<GeneratedBuildPolicy?> ResolveIntentBuildPolicyAsync(EngineeringIntentExecution binding, CancellationToken token) =>
        Task.FromResult<GeneratedBuildPolicy?>(null);

    Task<string?> StageIntentBuildReviewAsync(EngineeringIntentExecution binding, ReviewedBuild review, CancellationToken token) =>
        Task.FromResult<string?>(null);

    Task<EngineeringIntentVerification> VerifyIntentBuildAsync(EngineeringIntentExecution binding, Guid dispatch, string response,
        Func<Task<bool>> currentAuthority, CancellationToken token);

    /// <summary>
    /// Cancels the outstanding checks of a Build whose author has settled. Applied or AlreadyApplied, or null when nothing is
    /// outstanding or the checks are running now.
    /// </summary>
    Task<SchedulingStatus?> CancelIntentBuildChecksAsync(EngineeringIntentExecution binding, Guid dispatch, CancellationToken token) =>
        Task.FromResult<SchedulingStatus?>(null);
}

/// <summary>Resolves individual child authority for a qualified imported Build.</summary>
public interface IQualifiedImportedBuildStages : IEngineeringIntentBuildPlans
{
    Task<AdmittedReviewRenewal?> PrepareAdmittedReviewRenewalAsync(EngineeringIntentExecution binding,
        EngineeringStageGraph admitted, CancellationToken token) => Task.FromResult<AdmittedReviewRenewal?>(null);
    /// <summary>Prepares a renewal for the given inference role of an admitted Build (as for its review).</summary>
    Task<AdmittedReviewRenewal?> PrepareAdmittedStageRenewalAsync(EngineeringIntentExecution binding,
        EngineeringStageGraph admitted, string role, CancellationToken token) =>
        role == "review" ? PrepareAdmittedReviewRenewalAsync(binding, admitted, token) : Task.FromResult<AdmittedReviewRenewal?>(null);
    bool MatchesAdmittedBuild(EngineeringIntentExecution binding) => IsIntentCurrent(binding);

    bool MatchesSealedLocalBuild(EngineeringIntentExecution binding, EngineeringStageGraph graph) => MatchesAdmittedBuild(binding);

    Task<GeneratedBuildPolicy?> ReadAdmittedBuildInputsAsync(EngineeringIntentExecution binding, EngineeringStageGraph graph,
        CancellationToken token) => ResolveIntentBuildPolicyAsync(binding, token);

    Task<EngineeringSubmissionPlan?> ReadAdmittedBuildPlanAsync(EngineeringIntentExecution binding,
        ScheduledJob parent, ClarificationEvent checkpoint, GeneratedBuildPolicy policy, CancellationToken token) =>
        Task.FromResult<EngineeringSubmissionPlan?>(null);

    Task<BuildReasonCode> CheckImportedBuildStageWindowAsync(EngineeringIntentExecution binding, string role, CancellationToken token,
        bool closedReviewRenewal = false) =>
        Task.FromResult(BuildReasonCode.None);

    Task<EngineeringSubmissionPlan?> PrepareImportedStageAsync(EngineeringIntentExecution binding,
        StepInputAuthority authority, Guid child, string role, CancellationToken token);

    Task<EngineeringInferencePlan?> ResolveImportedStageAsync(EngineeringIntentExecution binding, ScheduledWork child,
        ScheduledStepInputs inputs, string role, System.Text.Json.Nodes.JsonObject payload, CancellationToken token);

    /// <summary>Resolves the stage, and names a refusal that is durable for these exact inputs.</summary>
    /// <remarks>Only <see cref="BuildReasonCode.InputLimitExceeded"/> is reported: the complete request exceeds an
    /// enforced byte or word limit. Every other refusal remains transient and reports <see cref="BuildReasonCode.None"/>.</remarks>
    async Task<ImportedStageResolution> ResolveImportedStageWithRefusalAsync(EngineeringIntentExecution binding,
        ScheduledWork child, ScheduledStepInputs inputs, string role, System.Text.Json.Nodes.JsonObject payload,
        CancellationToken token) =>
        new(await ResolveImportedStageAsync(binding, child, inputs, role, payload, token));
}

public readonly record struct ImportedStageResolution(EngineeringInferencePlan? Plan,
    BuildReasonCode Refusal = BuildReasonCode.None);

public sealed partial class EngineeringWorkflowService
{
    public async Task<SchedulingResult> SubmitIntentAsync(EngineeringRunIntent intent, EngineeringSourceBaseline source,
        Func<EngineeringProfileBinding, EngineeringProfilePolicy?> resolvePolicy, Func<bool> hasCurrentIdentity,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(resolvePolicy);
        ArgumentNullException.ThrowIfNull(hasCurrentIdentity);
        if (plans is not IEngineeringIntentWorkflowPlans scoped || storage is not IEngineeringIntentScheduling intents ||
            (intent.Imported && intent.Policy.WorkSource is null) ||
            intent.Mode is not (WorkflowMode.Analyze or WorkflowMode.Assist or WorkflowMode.Build) ||
            !Controls.AdmissionEnabled || !hasCurrentIdentity() ||
            source is not { Valid: true } || source.Workspace != intent.Workspace || source.Run != intent.Run ||
            source.Repository != intent.Policy.Repository || source.SourcePolicy != intent.Policy.SourcePolicy)
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);

        if (!await intents.IsEngineeringIntentCurrentAsync(intent, source, token) ||
            !hasCurrentIdentity() || resolvePolicy(intent.Policy.Binding) != intent.Policy)
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);

        // Imported Builds must reconcile the durable task head before preparing a replacement.
        // Direct intents still revalidate their current grant before replaying admission.
        if (intent is { Imported: true, Mode: WorkflowMode.Build } &&
            await intents.ReadEngineeringAdmissionAsync(intent, token) is { } existing)
        {
            if (!hasCurrentIdentity() || resolvePolicy(intent.Policy.Binding) != intent.Policy)
                return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
            if (existing.Reason == SchedulingReason.TaskExecutionConflict)
                await intents.RecordEngineeringTaskConflictAsync(intent, token);
            return hasCurrentIdentity() && resolvePolicy(intent.Policy.Binding) == intent.Policy
                ? existing : new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);
        }

        var authority = intent.Imported && intent.AcceptedProjection is null
            ? await scheduler.ReadBacklogAuthorityAsync(intent.Workspace, intent.Task, intent.Principal, token)
            : intent.DirectAuthority();
        if (authority?.Scope.Revision != intent.TaskRevision)
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);

        // A legacy successor cannot use the dispatch-closed adoption path without
        // the typed policy that carries its durable stage and run deadlines.
        if (intent is { Imported: true, Mode: WorkflowMode.Build, Supersedes: not null,
            Policy.BuildPolicy: null } && !Controls.DispatchEnabled)
            return new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable)
            {
                AdmissionRefusalCode = "PendingAdoptionRequiresTypedBuildPolicy"
            };

        // Only a replacement of a sealed run can continue one.
        if (intent is { Policy.BuildPolicy.ContinuePredecessor: true, Supersedes: null })
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);

        using var span = EngineTrace.Start(EngineOperation.Admission, intent.Run, intent.Workspace, intent.Task);
        var authorized = await scoped.PrepareIntentAsync(intent, source, authority, token);
        if (authorized?.Plan is not { } plan || !WorkspaceProviderPolicy.ValidRevision(authorized.GrantRevision) ||
            !SchedulingTransaction.IsAllowanceUsd(authorized.MaximumAllowanceUsd) ||
            plan.Step.MaximumAllowanceUsd > authorized.MaximumAllowanceUsd || plan.Work.Id != intent.Run || plan.Work.ProjectId != intent.Project.ToString("D") ||
            plan.Work.TaskId != authority.Scope.Task || plan.Work.WorkVersion != intent.TaskRevision ||
            plan.Work.WorkReference.StartsWith("v02-stage:", StringComparison.Ordinal) ||
            plan.Action.Mode != intent.Mode || plan.Step.Inputs.Mode != intent.Mode ||
            plan.Step.FallbackFrom is not null ||
            plan.Step.StageGraph is { } graph && (intent.Mode != WorkflowMode.Build ||
                (!graph.ParallelAuthors && intent is not { Imported: true, Policy.SourceKind: "remote-git" }) ||
                plan.Work.Funding != ExecutionFunding.Local || !graph.Within(authorized.MaximumAllowanceUsd) ||
                (graph.QualifiedIntentGrant is { } grantRevision
                    ? scoped is not IQualifiedImportedBuildStages || !intent.Imported || graph.ParallelAuthors ||
                        grantRevision != authorized.GrantRevision || plan.Action.InferenceFunding is not
                            (ExecutionFunding.Local or ExecutionFunding.Subscription or ExecutionFunding.MeteredMonetary) ||
                        graph.Grants.Sum(grant => grant.MaximumUsd) != authorized.MaximumAllowanceUsd
                    : authorized.MaximumAllowanceUsd != 0) ||
                (graph.HasQualifiedPair()
                    ? graph.Find("author") is not { } author || author.Provider != plan.Work.ProviderId ||
                        author.Funding != plan.Action.InferenceFunding ||
                        author.Model != plan.Step.RoutingEvidence?.ProposedRoute?.Model ||
                        plan.Step.RoutingEvidence is not { ProposedRoute: { } authorRoute, Assessments.IsDefaultOrEmpty: false } authorDecision ||
                        !authorDecision.Assessments.Any(item => item.Route == authorRoute && item.Gate == RouteGate.Eligible &&
                            item.SnapshotVersion == author.Qualification)
                    : graph.Grants.Any(grant => grant.Funding != (graph.QualifiedIntentGrant is null
                            ? ExecutionFunding.Local : plan.Action.InferenceFunding) ||
                        grant.Provider != plan.Work.ProviderId || grant.Model != plan.Step.RoutingEvidence?.ProposedRoute?.Model))) ||
            plan.Step.RoutingEvidence is not { ProposedRoute: { } route } decision ||
            decision.TaskId != plan.Work.TaskId || route.ProviderId != plan.Work.ProviderId ||
            string.IsNullOrWhiteSpace(route.Model) || decision.Assessments.IsDefaultOrEmpty)
            return new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable);

        var eligible = decision.Assessments.Where(entry => entry.Route == route && entry.Gate == RouteGate.Eligible &&
            entry.Funding == (plan.Step.StageGraph?.QualifiedIntentGrant is null ? plan.Work.Funding : plan.Action.InferenceFunding)).Take(2).ToArray();
        if (eligible is not [{ SnapshotVersion.Length: > 0 and <= 256 } assessment] ||
            authorized.StableRouteVersion is { } stable && (intent.Policy.BuildPolicy is null ||
                !WorkspaceProviderPolicy.ValidRevision(stable) ||
                plan.Step.StageGraph is not { ProviderManagedSubscriptionCompute: true, QualifiedIntentGrant: not null }))
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);

        var binding = new EngineeringIntentExecution(intent, source, route, assessment.SnapshotVersion,
            authorized.GrantRevision, authorized.MaximumAllowanceUsd)
        {
            AuthorRecovery = authorized.AuthorRecovery,
            StableRouteVersion = authorized.StableRouteVersion
        };
        bool Current() => hasCurrentIdentity() && Controls.AdmissionEnabled &&
            (Controls.MayAdmitPendingAdoption(intent, plan.Work.ProviderId) ||
             Controls.MayDispatch(plan.Work.ProviderId)) &&
            scoped.IsIntentCurrent(binding);

        if (binding.AuthorRecovery is not null && !await scoped.CheckIntentSourceAuthorityAsync(binding, token))
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);

        var verification = intent.Mode == WorkflowMode.Build && scoped is IEngineeringIntentBuildPlans localBuild
            ? localBuild.IntentBuildBackend(intent) : backend;
        if (plan.Step.StageGraph is not null && (scoped is not IEngineeringIntentBuildPlans builds ||
            !await builds.IsIntentBuildReadyAsync(intent, token)))
            return new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable);
        return await new EngineeringWorkflowAdmission(scheduler, registry, estimates, verification, Controls)
            .EnqueueIntentAsync(binding, plan, resolvePolicy, Current, token);
    }
}
