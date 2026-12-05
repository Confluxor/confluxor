using System.Collections.Immutable;
using Orchestrix.Core;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

internal sealed class FixtureClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

internal sealed class FixtureWorkflowPlans(DateTimeOffset now) : IEngineeringWorkflowPlans
{
    public Dictionary<Guid, EngineeringSubmissionPlan> Proposals { get; } = [];
    public DateTimeOffset ObservedAt { get; set; } = now;
    public string AnalyzeOutput { get; set; } = "";
    public string AssistOutput { get; set; } = "";

    public Task<EngineeringSubmissionPlan?> PrepareAsync(StepInputAuthority requester, WorkflowMode mode, Guid run,
        CancellationToken token) => Task.FromResult(Proposals.GetValueOrDefault(run));

    public Task<EngineeringInferencePlan?> ResolveAsync(ScheduledWork work, ScheduledStepInputs current,
        CancellationToken token)
    {
        var plan = Proposals[work.Id];
        var response = plan.Action.Mode == WorkflowMode.Analyze ? AnalyzeOutput : AssistOutput;
        if (plan.Action.Mode == WorkflowMode.Assist && !current.Evidence.Any(item =>
            item.Key == "engineer-direction" && item.Provenance.Origin == Orchestrix.Core.Context.ContextOrigin.OwnerDecision))
            return Task.FromResult<EngineeringInferencePlan?>(null);
        var route = new RouteIdentity(work.ProviderId, "fixture-model");
        var requirements = new TaskExecutionRequirements(ExecutionMode.PureInference);
        var authorization = new ExecutionAuthorisation { AllowedModes = [ExecutionMode.PureInference] };
        var spending = new SpendingAuthorisation { RequireNoUsageCreditConsumption = true };
        var budget = new BudgetPolicy { MaximumOutputTokens = 32 };
        var estimate = new EstimatedExecutionResources { LocalComputeSlots = 1, OutputTokens = 32 };
        var routing = new RoutingRequest(work.TaskId, "fixture-bug", ObservedAt, requirements, authorization, budget,
            spending, new("fixture-preferences"),
            [new(route, "fixture-snapshot", ObservedAt, true, true, true, true, estimate) { LocalComputeSlotsAvailable = 1 }],
            new("fixture-comparison", "fixture-bug", ExecutionMode.PureInference, ["one", "two"],
                [new(route, "one", "fixture-review", now, true, TimeSpan.FromSeconds(1), 15),
                 new(route, "two", "fixture-review", now, true, TimeSpan.FromSeconds(1), 20)]));
        var execution = new CoordinatedExecutionRequest(work.ProviderId, work.TaskId,
            ExecutionRequest.ForPureInference(response, route.Model), requirements, authorization, budget,
            spending, estimate, TimeSpan.FromSeconds(10)) { LocalComputeSlotsAvailable = 1 };
        return Task.FromResult<EngineeringInferencePlan?>(new(plan.Step, plan.Action, routing, execution));
    }
}

internal sealed class FixtureInference(ProviderCapabilities capabilities)
    : IProviderCapabilitySource, IExecutionProvider, IProviderHealthCheck
{
    public ProviderCapabilities Capabilities => capabilities;
    public Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy));

    public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new ExecutionResult(ExecutionStatus.Succeeded, null, request.Prompt,
            new(7, 0, null, 9, null), TimeSpan.Zero, null) { LocalComputeSlotsUsed = 1 });
    }
}

internal sealed class FixtureExecutionPersistence : IOrchestrationPersistence
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, ExecutionRecord> records = new();

    public Task<PersistenceWriteResult> CreateExecutionAsync(ExecutionRecord execution, CancellationToken token) =>
        Task.FromResult(records.TryAdd(execution.ExecutionId, execution)
            ? PersistenceWriteResult.Applied : PersistenceWriteResult.AlreadyApplied);

    public Task<PersistenceWriteResult> StartExecutionAsync(Guid id, long version, Guid attemptId, DateTimeOffset at,
        ImmutableArray<ExecutionStageEvidence> evidence, CancellationToken token)
    {
        records[id] = records[id].Start(version, attemptId, at);
        return Task.FromResult(PersistenceWriteResult.Applied);
    }

    public Task<PersistenceWriteResult> FinishExecutionAsync(Guid id, long version, DateTimeOffset at,
        ExecutionCompletion completion, ImmutableArray<ExecutionStageEvidence> evidence, CancellationToken token)
    {
        records[id] = records[id].Finish(version, at, completion);
        return Task.FromResult(PersistenceWriteResult.Applied);
    }

    public Task<PersistenceWriteResult> RegisterProjectAsync(ProjectMetadata project, CancellationToken token) => throw new NotSupportedException();
    public Task<PersistenceWriteResult> RegisterTaskAsync(TaskMetadata task, CancellationToken token) => throw new NotSupportedException();
    public Task<PersistenceWriteResult> AppendQuotaObservationAsync(ProviderQuotaObservation observation, CancellationToken token) => throw new NotSupportedException();
    public Task<ExecutionRecord?> GetExecutionAsync(Guid id, CancellationToken token) => Task.FromResult(records.GetValueOrDefault(id));
    public Task<HistoryPage<ExecutionRecord, HistoryCursor>> ReadExecutionHistoryAsync(string taskId, string? projectId,
        HistoryQuery query, CancellationToken token) => throw new NotSupportedException();
    public Task<HistoryPage<PersistedStageEvidence, StageHistoryQuery>> ReadStageHistoryAsync(Guid id,
        StageHistoryQuery query, CancellationToken token) => throw new NotSupportedException();
    public Task<HistoryPage<ProviderQuotaObservation, HistoryCursor>> ReadQuotaHistoryAsync(string providerId,
        HistoryQuery query, CancellationToken token) => throw new NotSupportedException();
}
