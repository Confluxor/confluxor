using Confluxor.Core.Scheduling;

namespace Confluxor.Core.Workflows;

/// <summary>Resolves an immutable admitted plan and verifies its revision pins against current trusted state.
/// Resolution and freshness checks must not invoke tools or transmit inputs.</summary>
public interface IEngineeringBuildPlans
{
    Task<EngineeringBuildPlan?> ResolveAsync(ScheduledWork work, CancellationToken token);
    Task<bool> IsCurrentAsync(EngineeringBuildJob job, CancellationToken token);
}

public sealed record EngineeringBuildPlan(EngineeringBuildJob Job, EngineeringWorkflowStep Step, EngineeringWorkflowAction Action);

public interface IEngineeringCandidateStore
{
    Task<string> StageAsync(EngineeringCandidate candidate, CancellationToken token);
    Task<EngineeringCandidate?> ReadAcceptedAsync(SchedulingSnapshot snapshot, Guid run, CancellationToken token);
}

public interface IEngineeringReviewStore : IEngineeringCandidateStore
{
    Task<string> StageReviewAsync(ReviewedBuild build, CancellationToken token);
    Task<ReviewedBuild?> ReadReviewAsync(EngineeringCandidate accepted, CancellationToken token);
}

/// <summary>Only a scheduler-accepted artifact reference denotes a completed candidate.
/// With no provider call, an interrupted attempt can retry from a fresh disposable workspace.</summary>
public sealed class ScheduledEngineeringBuild(DurableScheduling scheduler, IEngineeringBuildBackend? backend,
    IEngineeringBuildPlans plans, IEngineeringCandidateStore candidates, ProviderRegistry registry,
    EngineeringOperationalControls? controls = null)
{
    internal Task<EngineeringCandidate?> ReadAcceptedAsync(SchedulingSnapshot snapshot, Guid run, CancellationToken token) =>
        candidates.ReadAcceptedAsync(snapshot, run, token);

    internal Task<ReviewedBuild?> ReadReviewAsync(EngineeringCandidate accepted, CancellationToken token) =>
        candidates is IEngineeringReviewStore reviews ? reviews.ReadReviewAsync(accepted, token) :
            Task.FromResult<ReviewedBuild?>(null);

    public async Task<SchedulingResult> RunAsync(ScheduledWork work, string worker, CancellationToken token,
        EngineeringOperationalControls? operationControls = null, Func<bool>? hasCurrentIdentity = null)
    {
        bool MayDispatch() => (controls?.MayDispatch(work.ProviderId) ?? true) &&
            (operationControls?.MayDispatch(work.ProviderId) ?? true) && hasCurrentIdentity?.Invoke() != false;
        token.ThrowIfCancellationRequested();
        if (!MayDispatch()) return new(SchedulingStatus.Denied, SchedulingReason.PolicyDeferred);
        var context = await scheduler.ReadCheckpointAsync(work.Id, 0, token);
        var checkpoint = context.Current;
        if (backend?.ContainmentApproved != true || work.Funding != ExecutionFunding.Local ||
            context.Job?.Work is not { } stored ||
            stored.WorkReference != work.WorkReference || stored.WorkVersion != work.WorkVersion ||
            checkpoint?.Inputs.Definition?.Mode != WorkflowMode.Build || checkpoint.Inputs.EngineeringPolicyDigest is null)
            return new(SchedulingStatus.Denied, SchedulingReason.PolicyDenied);

        var resolved = await plans.ResolveAsync(stored, token);
        if (resolved is not { Job: var plan, Step: var step, Action: var action } ||
            step.Bind(action) != checkpoint.Inputs.EngineeringPolicyDigest ||
            registry.FindRegistration(stored.ProviderId) is not { Enabled: true } registration ||
            registration.Capabilities.Funding != stored.Funding || !step.Allows(action, registration.Capabilities) ||
            action.Mode != WorkflowMode.Build || action.Publishes || action.Egress.Count != 0 ||
            !action.Checks.SetEquals(step.RequiredChecks) || !plan.Checks.SetEquals(action.Checks) ||
            !action.Repositories.SetEquals(plan.BaseRevisions.Keys) || !action.Repositories.IsSubsetOf(step.Repositories) ||
            !action.Tools.IsEmpty || action.Provider != stored.ProviderId ||
            step.Inputs.DefinitionRevision != checkpoint.Inputs.Definition.DefinitionRevision ||
            step.Inputs.Step != checkpoint.Inputs.Definition.Step ||
            plan.Run != stored.Id || plan.TaskRevision != stored.WorkVersion ||
            !EngineeringBuild.Valid(plan) || action.BuildInputDigest != EngineeringBuild.InputDigest(plan) ||
            !backend.SupportsChecks(plan.Checks) || !await plans.IsCurrentAsync(plan, token))
            return new(SchedulingStatus.Denied, SchedulingReason.WorkUnavailable);

        if (!MayDispatch()) return new(SchedulingStatus.Denied, SchedulingReason.PolicyDeferred);
        // While the checks of another Build are running, this one stays queued and keeps its claims.
        using var checkReservation = backend.TryReserveCheck();
        if (checkReservation is null) return new(SchedulingStatus.Deferred, context.Job.Reason, context.Job);
        var acquired = await scheduler.AcquireAsync(stored.Id, worker, Guid.NewGuid(),
            plan.Timeout + TimeSpan.FromSeconds(20), token);
        if (acquired is not { Status: SchedulingStatus.Applied, Job: { } job }) return acquired;

        // Pause again if required evidence expired after enqueue or during restart.
        var boundary = job.Claims > 1 ? WorkflowBoundary.Retry : WorkflowBoundary.Dispatch;
        var prerequisites = await scheduler.CheckPrerequisitesAsync(job, checkpoint.Inputs, boundary, token);
        if (prerequisites.Status != SchedulingStatus.Applied) return prerequisites;
        if (boundary == WorkflowBoundary.Retry)
        {
            prerequisites = await scheduler.CheckPrerequisitesAsync(job, checkpoint.Inputs, WorkflowBoundary.Dispatch, token);
            if (prerequisites.Status != SchedulingStatus.Applied) return prerequisites;
        }
        var scoped = plan with
        {
            Workspace = Guid.TryParse(checkpoint.Inputs.Authority.Scope.Workspace, out var workspace) ? workspace : Guid.Empty,
            VerificationPolicyDigest = checkpoint.Inputs.EngineeringPolicyDigest, CheckReservation = checkReservation
        };
        var candidate = await EngineeringBuild.RunWithDiffAsync(backend, scoped, CurrentAsync, token);
        checkReservation.Dispose();
        if (candidate is null || !await CurrentAsync(token))
            return new(SchedulingStatus.Denied, SchedulingReason.StaleLease);
        var reference = candidates is IEngineeringReviewStore reviews
            ? await reviews.StageReviewAsync(candidate, token)
            : await candidates.StageAsync(candidate.Candidate, token);
        token.ThrowIfCancellationRequested();
        if (!await CurrentAsync(token)) return new(SchedulingStatus.Denied, SchedulingReason.StaleLease);
        return await scheduler.AcceptBuildCandidateAsync(job, reference, token);

        async Task<bool> CurrentAsync(CancellationToken cancellationToken) =>
            MayDispatch() && await plans.IsCurrentAsync(plan, cancellationToken) &&
            await scheduler.MayRunBuildChecksAsync(job, cancellationToken) && MayDispatch();
    }
}
