#:project ../../../src/Orchestrix.Core/Orchestrix.Core.csproj

using System.Collections.Immutable;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

var clock = new FixtureClock();
var now = clock.GetUtcNow();
var store = new TestStorage(clock);
var scheduler = new DurableScheduling(store);
await using var registry = new ProviderRegistry();
var capabilities = new ProviderCapabilities("fixture",
    ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, CapabilitySupport.Supported),
    CapabilitySupport.Unsupported, CapabilitySupport.Supported, CapabilitySupport.Supported, CapabilitySupport.Unsupported,
    CapabilitySupport.Supported, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
    Enum.GetValues<ToolIsolationGuarantee>().ToImmutableDictionary(x => x, _ => CapabilitySupport.Supported))
    { Funding = ExecutionFunding.Subscription };
var provider = new TestProvider(capabilities, clock);
registry.Register(capabilities, true, _ => Task.FromResult<IProviderCapabilitySource>(provider));
var totalTokens = new ResourceKey(ResourceKind.TotalTokens);
foreach (var capacity in new[] { CapacityScope.Global, CapacityScope.Provider })
{
    var target = capacity == CapacityScope.Provider ? "fixture" : null;
    await scheduler.ConfigureAsync(new(Guid.NewGuid(), capacity, target, new(ResourceKind.ConcurrentExecutions), 1));
    await scheduler.ConfigureAsync(new(Guid.NewGuid(), capacity, target, totalTokens, 100));
}

var request = new CoordinatedExecutionRequest("fixture", "csv", ExecutionRequest.ForPureInference("fixture", "model"),
    new(ExecutionMode.PureInference), new() { AllowedModes = [ExecutionMode.PureInference] }, new() { MaximumTotalTokens = 20 },
    new() { SubscriptionInference = true }, new() { InputTokens = 10, OutputTokens = 5 }, TimeSpan.FromSeconds(5));
var resolver = new Resolver(request);
var worker = new ScheduledExecution(scheduler, new EvidenceStorage(), registry, resolver, clock);
var calls = 0;
foreach (var mode in Enum.GetValues<WorkflowMode>())
{
    var scope = new StepInputScope("workspace", "csv", "revision");
    var owner = Guid.NewGuid();
    var rule = new StepInputRequirement("archive", "Include archive?", TimeSpan.FromMinutes(15),
        [new(ContextOrigin.Repository, "policy"), new(ContextOrigin.OwnerDecision, "question-answer")], ["yes", "no"]);
    var inputs = new ScheduledStepInputs(
        new(1, "workflow", "export", mode, Enum.GetValues<WorkflowBoundary>().ToImmutableArray(), [rule]),
        new(scope, Guid.NewGuid(), owner, []), "checkpoint",
        [new(scope, "archive", "no", new(ContextOrigin.Repository, "policy", now, "document"))]);
    var work = new ScheduledWork(Guid.NewGuid(), "fixture", "csv", null, "work", scope.Revision,
        ExecutionFunding.Subscription, [new(totalTokens, 20)], now);
    Check((await scheduler.EnqueueGovernedAsync(work, inputs)).Status == SchedulingStatus.Applied);
    resolver.Inputs = inputs with { Evidence = [] };
    Check((await worker.RunAsync(work.Id, "worker", TimeSpan.FromSeconds(30))).Scheduling.Job?.State ==
        ScheduledState.AwaitingClarification);
    Check(provider.Calls == calls && (await scheduler.ReadAsync()).Accounts.All(account => account.Reserved == 0));
    var paused = (await scheduler.ReadAsync()).Jobs.Single(job => job.Work.Id == work.Id);
    var answer = await store.TransactAsync(tx => tx.AnswerQuestion(work.Id, paused.Version, scope, owner,
        new Dictionary<string, string> { ["archive"] = "no" }));
    Check(answer.Status == SchedulingStatus.Applied);
    var completed = await worker.RunAsync(work.Id, "worker", TimeSpan.FromSeconds(30));
    Check(completed.Execution?.Outcome == CoordinatedExecutionOutcome.Succeeded && provider.Calls == ++calls);
    Check((await worker.RunAsync(work.Id, "worker", TimeSpan.FromSeconds(30))).Execution is null && provider.Calls == calls);
    var version = completed.Scheduling.Job!.Version;
    var ready = inputs with { Evidence = [] };
    Check(await store.TransactAsync(tx => tx.CanPreparePublication(work.Id, version, ready, owner)));
    Check(!await store.TransactAsync(tx => tx.CanPreparePublication(work.Id, version, inputs, owner)));
    Check((await store.TransactAsync(tx => tx.Supersede(work.Id, version, scope, owner, "next"))).Status ==
        SchedulingStatus.Applied);
    Check(!await store.TransactAsync(tx => tx.CanPreparePublication(work.Id, version, inputs, owner)));
}

// Strict delegated mode is unavailable on this native provider profile.
var delegated = request with
{
    Execution = new("fixture", "model", new ReasoningEffort("medium"), Path.GetTempPath()),
    Requirements = new(ExecutionMode.AgentExecution),
    ExecutionAuthorisation = new() { AllowedModes = [ExecutionMode.AgentExecution] }
};
var denial = await new ExecutionCoordinator(registry, clock).ExecuteAsync(delegated);
Check(denial.Outcome == CoordinatedExecutionOutcome.CapabilityIncompatible && provider.Calls == calls);
Console.WriteLine("PASS CoreScheduledExecutionChecks scenario");
return 0;

static void Check(bool condition)
{
    if (!condition) throw new InvalidOperationException("Governed dispatch contract failed.");
}

sealed class Resolver(CoordinatedExecutionRequest request) : IGovernedScheduledExecutionResolver
{
    public ScheduledStepInputs Inputs { get; set; } = null!;
    public Task<ScheduledStepInputs> ResolveInputsAsync(ScheduledWork work, ClarificationEvent? checkpoint, CancellationToken token) =>
        Task.FromResult(Inputs);
    public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, CancellationToken token) =>
        throw new InvalidOperationException("Governed work must use the checkpoint resolver.");
    public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, ScheduledStepInputs inputs, CancellationToken token) =>
        Task.FromResult<CoordinatedExecutionRequest?>(inputs.Checkpoint == "checkpoint" ? request : null);
}

sealed class FixtureClock : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
}

sealed class TestProvider(ProviderCapabilities capabilities, TimeProvider clock) : IProviderCapabilitySource, IProviderHealthCheck, IQuotaDiscovery, IExecutionProvider, IAsyncDisposable
{
    public ProviderCapabilities Capabilities => capabilities;
    public int Calls { get; private set; }
    public Task<ProviderHealth> CheckHealthAsync(CancellationToken token) => Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy));
    public Task<QuotaSnapshot> ReadQuotaAsync(CancellationToken token) => Task.FromResult(new QuotaSnapshot(true,
        new(Primary: new(10, 5, clock.GetUtcNow().AddMinutes(10)), SpendControlReached: false),
        ImmutableDictionary<string, RateLimitBucket>.Empty, null) { ObservedAt = clock.GetUtcNow() });
    public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken token)
    {
        Calls++;
        return Task.FromResult(new ExecutionResult(ExecutionStatus.Succeeded, null, "fixture output",
            new(10, 0, null, 5, null), TimeSpan.FromMilliseconds(10), 0));
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
sealed class TestStorage(TimeProvider clock) : IAtomicSchedulingStorage
{
    private SchedulingSnapshot state = SchedulingSnapshot.Empty;

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default)
    {
        var tx = new SchedulingTransaction(state, clock.GetUtcNow());
        var result = transition(tx);
        state = tx.Snapshot;
        return Task.FromResult(result);
    }

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(state);
}

sealed class EvidenceStorage : IOrchestrationPersistence
{
    public int Started { get; private set; }
    public int Finished { get; private set; }
    private static Task<PersistenceWriteResult> Applied() => Task.FromResult(PersistenceWriteResult.Applied);
    public Task<PersistenceWriteResult> RegisterProjectAsync(ProjectMetadata value, CancellationToken token) => Applied();
    public Task<PersistenceWriteResult> RegisterTaskAsync(TaskMetadata value, CancellationToken token) => Applied();
    public Task<PersistenceWriteResult> CreateExecutionAsync(ExecutionRecord value, CancellationToken token) => Applied();
    public Task<PersistenceWriteResult> StartExecutionAsync(Guid id, long version, Guid attempt, DateTimeOffset at, ImmutableArray<ExecutionStageEvidence> stages, CancellationToken token)
    { Started++; return Applied(); }
    public Task<PersistenceWriteResult> FinishExecutionAsync(Guid id, long version, DateTimeOffset at, ExecutionCompletion completion, ImmutableArray<ExecutionStageEvidence> stages, CancellationToken token)
    { Finished++; return Applied(); }
    public Task<PersistenceWriteResult> AppendQuotaObservationAsync(ProviderQuotaObservation value, CancellationToken token) => Applied();
    public Task<ExecutionRecord?> GetExecutionAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    public Task<HistoryPage<ExecutionRecord, HistoryCursor>> ReadExecutionHistoryAsync(string task, string? project, HistoryQuery query, CancellationToken token) => throw new NotSupportedException();
    public Task<HistoryPage<PersistedStageEvidence, StageHistoryQuery>> ReadStageHistoryAsync(Guid id, StageHistoryQuery query, CancellationToken token) => throw new NotSupportedException();
    public Task<HistoryPage<ProviderQuotaObservation, HistoryCursor>> ReadQuotaHistoryAsync(string provider, HistoryQuery query, CancellationToken token) => throw new NotSupportedException();
}
