using Confluxor.Core;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Workflows;

public static class EngineeringWorkflowComposition
{
    /// <summary>Uses the management host's stores and an engine-owned plan, estimate and provider catalog.</summary>
    public static EngineeringWorkflowService Create(IAtomicSchedulingStorage storage, IOrchestrationPersistence persistence,
        ProviderRegistry providers, IEngineeringWorkflowEstimate estimates, IEngineeringWorkflowPlans plans,
        TimeProvider clock, BuildBackendConfiguration? buildConfiguration = null,
        IEngineeringBuildPlans? buildPlans = null, IEngineeringCandidateStore? candidates = null,
        IGitReviewBindings? gitReviews = null, IDraftPublisher? publisher = null, EngineeringOperationalControls? controls = null)
    {
        controls ??= new();
        var backend = buildConfiguration?.CreateBackend();
        var build = backend is not null && buildPlans is not null && candidates is not null
            ? new ScheduledEngineeringBuild(new DurableScheduling(storage), backend, buildPlans, candidates, providers, controls)
            : null;
        return new(storage, persistence, providers, estimates, plans, clock, build, backend, gitReviews, publisher, controls);
    }
}
