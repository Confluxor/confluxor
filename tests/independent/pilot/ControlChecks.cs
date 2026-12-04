using System.Collections.Immutable;
using Orchestrix.Core;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

var cases = new (string Name, Func<Task> Run)[]
{
    ("DefaultCompatibilityAndStopMonotonicity", Defaults),
    ("PublicConfigurationRejectsUnknownValues", Configuration),
    ("FrozenDispatchDoesNotAcquireProviderOrLease", Freeze),
    ("DisabledProviderDoesNotAcquire", Disable),
    ("DrainingAllowsAlreadyAdmittedWork", Drain),
    ("StopDuringAwaitedResolutionPreventsAcquisition", Resolve),
    ("StopDuringHealthPreventsInvocationAndSettlesKnownZero", Health),
    ("StopAtDurableStartPreventsNongovernedInvocation", Start),
    ("StopAfterEffectRetainsUnknownReservations", Effect)
};
var failures = 0;
foreach (var test in cases)
{
    try { await test.Run(); Console.WriteLine($"CONTROL PASS {test.Name}"); }
    catch (Exception error) { failures++; Console.WriteLine($"CONTROL FAIL {test.Name}: {error.GetType().Name}"); }
}
Console.WriteLine($"T07 operational controls: {cases.Length - failures} passed, {failures} failed, 0 skipped.");
return failures == 0 ? 0 : 1;
static void Check(bool value) { if (!value) throw new InvalidOperationException("Control assertion failed."); }
static Task Defaults()
{
    var control = new EngineeringOperationalControls();
    Check(control.AdmissionEnabled && control.DispatchEnabled && control.PublicationEnabled && control.MayDispatch("synthetic"));
    control.StopAdmission(); control.StopDispatch(); control.StopPublication(); control.DisableProvider("synthetic");
    ManagementOperationalConfiguration.Read(_ => null).Apply(control);
    Check(!control.AdmissionEnabled && !control.DispatchEnabled && !control.PublicationEnabled && !control.MayDispatch("synthetic"));
    return Task.CompletedTask;
}
static Task Configuration()
{
    foreach (var bad in new[] { "true", "ENABLED", "", "resume" })
    {
        try { ManagementOperationalConfiguration.Read(name => name.EndsWith("DISPATCH") ? bad : null); throw new Exception("Accepted invalid config"); }
        catch (InvalidOperationException) { }
    }
    foreach (var bad in new[] { "a,,b", "../provider", "a,a", " " })
    {
        try { ManagementOperationalConfiguration.Read(name => name.EndsWith("DISABLED_PROVIDERS") ? bad : null); throw new Exception("Accepted invalid provider list"); }
        catch (InvalidOperationException) { }
    }
    var control = new EngineeringOperationalControls();
    ManagementOperationalConfiguration.Read(name => name.EndsWith("DISPATCH") || name.EndsWith("PUBLICATION") ? "disabled" :
        name.EndsWith("DISABLED_PROVIDERS") ? "synthetic,other" : null).Apply(control);
    Check(control.AdmissionEnabled && !control.DispatchEnabled && !control.PublicationEnabled && !control.MayDispatch("synthetic"));
    return Task.CompletedTask;
}
static async Task Freeze()
{
    await using var f = await Fixture.Create(); f.Controls.StopDispatch();
    var result = await f.Run();
    Check(result.Scheduling.Status == SchedulingStatus.Denied && f.Acquisitions == 0 && f.Provider.Calls == 0);
    Check((await f.Scheduling.ReadAsync()).Jobs.Single().State == ScheduledState.Queued);
}
static async Task Disable()
{
    await using var f = await Fixture.Create(); f.Controls.DisableProvider("synthetic");
    Check((await f.Run()).Scheduling.Status == SchedulingStatus.Denied && f.Acquisitions == 0 && f.Provider.Calls == 0);
}
static async Task Drain()
{
    await using var f = await Fixture.Create(); f.Controls.StopAdmission();
    Check((await f.Run()).Execution?.Outcome == CoordinatedExecutionOutcome.Succeeded && f.Provider.Calls == 1);
}
static async Task Resolve()
{
    await using var f = await Fixture.Create();
    f.Resolver.BeforeResolve = async () => { await Task.Yield(); f.Controls.StopDispatch(); };
    Check((await f.Run()).Scheduling.Reason == SchedulingReason.PolicyDeferred && f.Acquisitions == 0 && f.Provider.Calls == 0);
    Check((await f.Scheduling.ReadAsync()).Accounts.All(a => a.Reserved == 0));
}
static async Task Health()
{
    await using var f = await Fixture.Create();
    f.Provider.BeforeHealth = async () => { await Task.Yield(); f.Controls.StopDispatch(); };
    var result = await f.Run();
    Check(result.Execution?.Outcome == CoordinatedExecutionOutcome.ExecutionPolicyDenied && result.Execution.Consumption.Attempts == 0 && f.Provider.Calls == 0);
    Check((await f.Scheduling.ReadAsync()).Accounts.All(a => a.Reserved == 0 && a.Consumed == 0));
}
static async Task Start()
{
    await using var f = await Fixture.Create(); f.Persistence.BeforeStart = f.Controls.StopDispatch;
    var result = await f.Run();
    Check(result.Execution?.Outcome == CoordinatedExecutionOutcome.ExecutionPolicyDenied && result.Execution.Consumption.Attempts == 0 && f.Provider.Calls == 0);
}
static async Task Effect()
{
    await using var f = await Fixture.Create();
    f.Provider.BeforeInvoke = () => { f.Controls.StopDispatch(); return Task.CompletedTask; }; f.Provider.Fails = true;
    Check((await f.Run()).Scheduling.Job!.State == ScheduledState.ReconciliationRequired && f.Provider.Calls == 1);
    Check((await f.Scheduling.ReadAsync()).Accounts.Any(a => a.Reserved > 0));
}

sealed class Fixture : IAsyncDisposable
{
    public EngineeringOperationalControls Controls { get; } = new();
    public int Acquisitions;
    public TestStorage Store { get; } = new();
    public DurableScheduling Scheduling { get; private set; } = null!;
    public ProviderRegistry Registry { get; } = new();
    public TestProvider Provider { get; private set; } = null!;
    public Resolver Resolver { get; } = new();
    public EvidenceStorage Persistence { get; } = new();
    public ScheduledExecution Dispatcher { get; private set; } = null!;
    public ScheduledWork Work { get; private set; } = null!;
    public static async Task<Fixture> Create(bool monetary = false)
    {
        var f = new Fixture(); f.Scheduling = new(f.Store);
        var funding = monetary ? ExecutionFunding.MeteredMonetary : ExecutionFunding.Subscription;
        var capabilities = new ProviderCapabilities("synthetic", ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, CapabilitySupport.Supported),
            CapabilitySupport.Unsupported, CapabilitySupport.Supported, CapabilitySupport.Supported, CapabilitySupport.Unsupported,
            CapabilitySupport.Supported, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
            Enum.GetValues<ToolIsolationGuarantee>().ToImmutableDictionary(x => x, _ => CapabilitySupport.Supported)) { Funding = funding };
        f.Provider = new(capabilities); f.Registry.Register(capabilities, true, _ => { f.Acquisitions++; return Task.FromResult<IProviderCapabilitySource>(f.Provider); });
        var key = monetary ? new ResourceKey(ResourceKind.MonetarySpend, "USD") : new(ResourceKind.TotalTokens);
        foreach (var scope in new[] { CapacityScope.Global, CapacityScope.Provider })
        {
            var id = scope == CapacityScope.Provider ? "synthetic" : null;
            await f.Scheduling.ConfigureAsync(new(Guid.NewGuid(), scope, id, new(ResourceKind.ConcurrentExecutions), 1));
            await f.Scheduling.ConfigureAsync(new(Guid.NewGuid(), scope, id, key, 100));
        }
        f.Work = new(Guid.NewGuid(), "synthetic", "task", null, "work:fixture", "v1", funding, [new(key, 20)], f.Store.Now);
        await f.Scheduling.EnqueueAsync(f.Work);
        f.Resolver.Request = new("synthetic", "task", ExecutionRequest.ForPureInference("synthetic prompt", "synthetic-model"),
            new(ExecutionMode.PureInference), new() { AllowedModes = [ExecutionMode.PureInference] }, new() { MaximumTotalTokens = 20,
                MonetaryLimits = monetary ? [new(new(MonetaryBudgetScope.Global), new(100, "USD"), 100), new(new(MonetaryBudgetScope.Provider, "synthetic"), new(100, "USD"), 100)] : [] },
            new() { SubscriptionInference = true, MonetaryApiSpending = monetary, MonetaryCeiling = monetary ? new(20, "USD") : null },
            new() { InputTokens = 10, OutputTokens = 5, MeteredSpend = monetary ? new(2, "USD") : null }, TimeSpan.FromSeconds(5));
        f.Dispatcher = new(f.Scheduling, f.Persistence, f.Registry, f.Resolver, TimeProvider.System, f.Controls);
        return f;
    }
    public Task<ScheduledExecutionResult> Run() => Dispatcher.RunAsync(Work.Id, "worker", TimeSpan.FromSeconds(30));
    public ValueTask DisposeAsync() => Registry.DisposeAsync();
}
sealed class Resolver : IScheduledExecutionResolver
{
    public CoordinatedExecutionRequest? Request { get; set; }
    public Func<Task>? BeforeResolve;
    public async Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, CancellationToken token)
    { if (BeforeResolve is not null) await BeforeResolve(); return Request; }
}
sealed class TestProvider(ProviderCapabilities capabilities) : IProviderCapabilitySource, IProviderHealthCheck, IQuotaDiscovery, IExecutionProvider, IAsyncDisposable
{
    public ProviderCapabilities Capabilities => capabilities;
    public int Calls { get; private set; }
    public bool Fails { get; set; }
    public Func<Task>? BeforeInvoke { get; set; }
    public Func<Task>? BeforeHealth;
    public async Task<ProviderHealth> CheckHealthAsync(CancellationToken token)
    { if (BeforeHealth is not null) await BeforeHealth(); return new(ProviderHealthStatus.Healthy); }
    public Task<QuotaSnapshot> ReadQuotaAsync(CancellationToken token) => Task.FromResult(new QuotaSnapshot(true,
        new(Primary: new(10, 5, DateTimeOffset.UtcNow.AddMinutes(10)), SpendControlReached: false),
        ImmutableDictionary<string, RateLimitBucket>.Empty, null) { ObservedAt = DateTimeOffset.UtcNow });
    public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken token)
    {
        if (BeforeInvoke is not null) await BeforeInvoke(); Calls++;
        return new(Fails ? ExecutionStatus.AgentFailed : ExecutionStatus.Succeeded, null, "synthetic output", new(10, 0, null, 5, null), TimeSpan.FromMilliseconds(10), Fails ? 1 : 0);
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
sealed class TestStorage : IAtomicSchedulingStorage
{
    private SchedulingSnapshot state = SchedulingSnapshot.Empty;
    private readonly SemaphoreSlim gate = new(1);
    public DateTimeOffset Now { get; } = new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
    public bool LoseIntentAcknowledgement { get; set; }
    public async Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default)
    {
        await gate.WaitAsync(token);
        try
        {
            var tx = new SchedulingTransaction(state, Now); var result = transition(tx); state = tx.Snapshot;
            if (LoseIntentAcknowledgement && state.Jobs.Any(x => x.State == ScheduledState.Dispatching))
            { LoseIntentAcknowledgement = false; throw new IOException("Synthetic lost acknowledgement."); }
            return result;
        }
        finally { gate.Release(); }
    }
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => Task.FromResult(state);
}
sealed class EvidenceStorage : IOrchestrationPersistence
{
    public Action? BeforeStart;
    public int Started { get; private set; }
    public int Finished { get; private set; }
    private static Task<PersistenceWriteResult> Applied() => Task.FromResult(PersistenceWriteResult.Applied);
    public Task<PersistenceWriteResult> RegisterProjectAsync(ProjectMetadata value, CancellationToken token) => Applied();
    public Task<PersistenceWriteResult> RegisterTaskAsync(TaskMetadata value, CancellationToken token) => Applied();
    public Task<PersistenceWriteResult> CreateExecutionAsync(ExecutionRecord value, CancellationToken token) => Applied();
    public Task<PersistenceWriteResult> StartExecutionAsync(Guid id, long version, Guid attempt, DateTimeOffset at, ImmutableArray<ExecutionStageEvidence> stages, CancellationToken token)
    { BeforeStart?.Invoke(); Started++; return Applied(); }
    public Task<PersistenceWriteResult> FinishExecutionAsync(Guid id, long version, DateTimeOffset at, ExecutionCompletion completion, ImmutableArray<ExecutionStageEvidence> stages, CancellationToken token)
    { Finished++; return Applied(); }
    public Task<PersistenceWriteResult> AppendQuotaObservationAsync(ProviderQuotaObservation value, CancellationToken token) => Applied();
    public Task<ExecutionRecord?> GetExecutionAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    public Task<HistoryPage<ExecutionRecord, HistoryCursor>> ReadExecutionHistoryAsync(string task, string? project, HistoryQuery query, CancellationToken token) => throw new NotSupportedException();
    public Task<HistoryPage<PersistedStageEvidence, StageHistoryQuery>> ReadStageHistoryAsync(Guid id, StageHistoryQuery query, CancellationToken token) => throw new NotSupportedException();
    public Task<HistoryPage<ProviderQuotaObservation, HistoryCursor>> ReadQuotaHistoryAsync(string provider, HistoryQuery query, CancellationToken token) => throw new NotSupportedException();
}
