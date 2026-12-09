using System.Collections.Immutable;
using Orchestrix.Core;
using Orchestrix.Core.Context;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

foreach (var scenario in Enum.GetValues<Scenario>())
    await CheckAsync(scenario);
Console.WriteLine("8 passed, 0 failed, 0 skipped");

static async Task CheckAsync(Scenario scenario)
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var token = deadline.Token;
    var now = DateTimeOffset.UtcNow;
    var workspace = Guid.NewGuid();
    var admin = Guid.NewGuid();
    var member = Guid.NewGuid();
    var work = new ScheduledWork(Guid.NewGuid(), "fixture", Guid.NewGuid().ToString("D"), null, "synthetic", "v1",
        ExecutionFunding.Local, [new(new(ResourceKind.OutputTokens), 10)], now);
    var scope = new StepInputScope(workspace.ToString("D"), work.TaskId, work.WorkVersion);
    var inputs = new ScheduledStepInputs(new(1, "synthetic", "analyze", WorkflowMode.Analyze,
        [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch],
        [new("ready", "Ready?", TimeSpan.FromHours(1), [new(ContextOrigin.Repository, "synthetic")], ["yes"])]),
        new(scope, member, member, []), "synthetic",
        [new(scope, "ready", "yes", new(ContextOrigin.Repository, "synthetic", now, "v1"))]);

    using var store = new SerializedStore();
    var timed = scenario == Scenario.ExpiredLaunch;
    var clock = new DispatchClock();
    await store.TransactAsync(tx =>
    {
        tx.BootstrapWorkspace(workspace, admin);
        tx.ChangeMembership(workspace, admin, member, 0, MembershipChange.Invite);
        tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept);
        foreach (var level in new[] { CapacityScope.Global, CapacityScope.Provider })
        foreach (var resource in work.Resources.Select(q => q.Resource).Append(new(ResourceKind.ConcurrentExecutions)))
            tx.Configure(new(Guid.NewGuid(), level, level == CapacityScope.Global ? null : work.ProviderId, resource, 10));
        return true;
    }, token);
    var scheduler = new DurableScheduling(scenario == Scenario.UnsupportedStore ? new TransitionOnlyStore(store) : store);
    Require((await scheduler.EnqueueWorkspaceAsync(work, inputs, token)).Status == SchedulingStatus.Applied, "enqueue");

    var request = new CoordinatedExecutionRequest(work.ProviderId, work.TaskId,
        ExecutionRequest.ForPureInference("synthetic", "fixture"), new(ExecutionMode.PureInference),
        new() { AllowedModes = [ExecutionMode.PureInference] }, new() { MaximumOutputTokens = 10 },
        new(), new() { LocalComputeSlots = 1, OutputTokens = 10 }, TimeSpan.FromSeconds(7)) { LocalComputeSlotsAvailable = 1 };
    var persistence = new FixtureExecutionPersistence();
    var provider = new SyntheticProvider(scenario, work.ProviderId, timed ? store.Arm : null);
    var factories = 0;
    await using var registry = new ProviderRegistry();
    registry.Register(provider.Capabilities, true, _ =>
    {
        Interlocked.Increment(ref factories);
        return Task.FromResult<IProviderCapabilitySource>(provider);
    });

    if (scenario is Scenario.BeforeAcquisition or Scenario.BeforeInvocation)
        store.PauseRead = async snapshot =>
        {
            var job = snapshot.Jobs.Single();
            if (job.State != ScheduledState.Dispatching ||
                (await persistence.GetExecutionAsync(job.DispatchId!.Value, token)) is not { } execution ||
                (scenario == Scenario.BeforeInvocation) != (execution.Attempt is not null) ||
                !store.BeforeRevoke.TrySetResult()) return;
            await store.Revoked.Task.WaitAsync(token);
        };
    var runner = new ScheduledExecution(scheduler, persistence, registry, new Resolver(request), clock);
    var run = runner.RunAsync(work.Id, "fixture", TimeSpan.FromSeconds(30), token);
    if (scenario is Scenario.BeforeAcquisition or Scenario.BeforeInvocation)
    {
        await store.BeforeRevoke.Task.WaitAsync(token);
        if (scenario == Scenario.BeforeAcquisition)
            Require((await store.TransactAsync(tx => tx.ChangeMembership(workspace, admin, member, 2,
                MembershipChange.Disable), token)) == SchedulingStatus.Applied, "withdraw membership");
        else
            await store.RestrictAsync(workspace, token);
        store.Revoked.SetResult();
    }
    else if (scenario is Scenario.BeforeTransport or Scenario.InFlight or Scenario.OrderedLaunch or Scenario.ExpiredLaunch)
    {
        await provider.Reached.Task.WaitAsync(token);
        if (scenario == Scenario.OrderedLaunch)
        {
            // The provider has entered the synchronous handoff, but the outbound effect is paused.
            // The mutator reaches the same lease and cannot commit until that handoff returns its task.
            var withdrawal = store.RestrictAsync(workspace, token);
            Require(!withdrawal.IsCompleted, "withdrawal committed during handoff");
            provider.Continue.SetResult();
            Require(await withdrawal.WaitAsync(token) == 1, "withdrawal revision");
            Require(provider.Sends == 1, "launch before committed withdrawal");
            await clock.PollAsync(token);
        }
        else
        {
            if (timed) store.ExpireLaunch();
            Require(await store.RestrictAsync(workspace, token) == 1, "withdrawal revision");
            if (scenario is Scenario.BeforeTransport or Scenario.ExpiredLaunch) provider.Continue.SetResult();
            if (scenario == Scenario.ExpiredLaunch) await provider.StallReturned.Task.WaitAsync(token);
            if (scenario == Scenario.InFlight) await clock.PollAsync(token);
        }
    }

    var result = await run.WaitAsync(token);
    var snapshot = await store.ReadAsync(token);
    var expectedAttempts = scenario is Scenario.BeforeAcquisition or Scenario.BeforeInvocation or Scenario.UnsupportedStore ? 0 : 1;
    var expectedSends = scenario is Scenario.Success or Scenario.InFlight or Scenario.OrderedLaunch ? 1 : 0;
    Require(factories == (scenario is Scenario.BeforeAcquisition or Scenario.UnsupportedStore ? 0 : 1), $"{scenario} factory count {factories}, {result.Execution?.Reason}");
    Require(result.Execution?.Consumption.Attempts == expectedAttempts, $"{scenario} attempt count {result.Execution?.Consumption.Attempts}, {result.Execution?.Reason}");
    Require(provider.Sends == expectedSends, $"{scenario} transport count");
    Require(result.Execution?.Outcome == (scenario switch
    {
        Scenario.Success => CoordinatedExecutionOutcome.Succeeded,
        Scenario.InFlight or Scenario.OrderedLaunch or Scenario.ExpiredLaunch => CoordinatedExecutionOutcome.Cancelled,
        _ => CoordinatedExecutionOutcome.ExecutionPolicyDenied
    }), $"{scenario} outcome {result.Execution?.Outcome} {result.Execution?.Reason}");
    bool uncertain = scenario is Scenario.BeforeTransport or Scenario.InFlight or Scenario.OrderedLaunch or Scenario.ExpiredLaunch;
    Require(snapshot.Jobs.Single().State == (uncertain ? ScheduledState.ReconciliationRequired : ScheduledState.Completed),
        $"{scenario} state {snapshot.Jobs.Single().State}");
    var holds = snapshot.Reservations.Where(hold => snapshot.Accounts.Single(a =>
        a.Definition.Id == hold.AccountId).Definition.Resource.Kind == ResourceKind.OutputTokens).ToArray();
    Require(holds.Length == 2 && holds.All(hold => uncertain ? hold.Held == 10 && hold.Actual is null : hold.Held == 0),
        $"{scenario} held exposure");
    Console.WriteLine($"PASS {scenario}");
}

static void Require(bool success, string assertion)
{
    if (!success) throw new InvalidOperationException(assertion);
}

enum Scenario { Success, BeforeAcquisition, BeforeInvocation, BeforeTransport, InFlight, OrderedLaunch, ExpiredLaunch, UnsupportedStore }

sealed class SerializedStore : IAtomicSchedulingStorage, IDispatchHandoffStorage, IDisposable
{
    private readonly SemaphoreSlim lease = new(1);
    private SchedulingSnapshot snapshot = SchedulingSnapshot.Empty;
    internal Func<SchedulingSnapshot, Task>? PauseRead { get; set; }
    internal TaskCompletionSource BeforeRevoke { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Revoked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> action, CancellationToken token = default)
    {
        await lease.WaitAsync(token);
        try
        {
            var transaction = new SchedulingTransaction(snapshot, DateTimeOffset.UtcNow);
            var result = action(transaction);
            snapshot = transaction.Snapshot;
            return result;
        }
        finally { lease.Release(); }
    }

    public async Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default)
    {
        await lease.WaitAsync(token);
        var before = snapshot;
        lease.Release();
        if (PauseRead is { } pause) await pause(before);
        return before;
    }

    internal async Task<long> RestrictAsync(Guid workspace, CancellationToken token)
    {
        await lease.WaitAsync(token);
        try
        {
            snapshot = snapshot with { ProviderPolicies = [new(workspace, 1, Guid.NewGuid(), [], new string('a', 64))] };
            return snapshot.ProviderPolicies.Single().Revision;
        }
        finally { lease.Release(); }
    }

    private readonly CancellationTokenSource cutoff = new();
    private int expireNext;

    internal void Arm() => Interlocked.Exchange(ref expireNext, 1);
    internal void ExpireLaunch() => cutoff.Cancel();
    public void Dispose()
    {
        cutoff.Dispose();
        lease.Dispose();
    }

    // Expire just the indicated launch while the provider is blocked synchronously.
    // Native PostgreSQL lock and timeout behavior has its own qualification.
    public async Task<Task<T>?> BeginDispatchHandoffAsync<T>(LeaseIdentity identity, Guid dispatch,
        Func<CancellationToken, Task<T>> begin, CancellationToken token)
    {
        await lease.WaitAsync(token);
        try
        {
            var transaction = new SchedulingTransaction(snapshot, DateTimeOffset.UtcNow);
            if (!transaction.MayBeginProviderHandoff(identity, dispatch)) return null;
            var launchToken = Interlocked.Exchange(ref expireNext, 0) == 1 ? cutoff.Token : token;
            var started = Task.Factory.StartNew(() => begin(launchToken), launchToken,
                TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
            return await started.WaitAsync(launchToken);
        }
        finally { lease.Release(); }
    }
}

sealed class TransitionOnlyStore(SerializedStore store) : IAtomicSchedulingStorage
{
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default) =>
        store.TransactAsync(transition, token);
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) => store.ReadAsync(token);
}

sealed class DispatchClock : TimeProvider
{
    private readonly TaskCompletionSource<ManualTimer> watcher = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan due, TimeSpan period)
    {
        if (due != TimeSpan.FromSeconds(1)) return TimeProvider.System.CreateTimer(callback, state, due, period);
        var timer = new ManualTimer(callback, state);
        watcher.TrySetResult(timer);
        return timer;
    }

    internal async Task PollAsync(CancellationToken token) => (await watcher.Task.WaitAsync(token)).Fire();

    private sealed class ManualTimer(TimerCallback callback, object? state) : ITimer
    {
        internal void Fire() => callback(state);
        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

sealed class Resolver(CoordinatedExecutionRequest request) : IGovernedScheduledExecutionResolver
{
    public Task<ScheduledStepInputs> ResolveInputsAsync(ScheduledWork work, ClarificationEvent? checkpoint,
        CancellationToken token) => Task.FromResult(checkpoint!.Inputs);
    public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, CancellationToken token) =>
        Task.FromResult<CoordinatedExecutionRequest?>(null);
    public Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, ScheduledStepInputs inputs,
        CancellationToken token) => Task.FromResult<CoordinatedExecutionRequest?>(request);
}

sealed class SyntheticProvider(Scenario scenario, string providerId, Action? armCutoff) : IProviderHealthCheck, IExecutionProvider, IProviderCapabilitySource
{
    private int sends;
    internal int Sends => Volatile.Read(ref sends);
    internal TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource StallReturned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ProviderCapabilities Capabilities { get; } = new(providerId,
        ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, CapabilitySupport.Supported),
        CapabilitySupport.Unsupported, CapabilitySupport.Unsupported, CapabilitySupport.Supported,
        CapabilitySupport.Unsupported, CapabilitySupport.Unsupported, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
        ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty
            .Add(ToolIsolationGuarantee.BlocksAllToolExecution, CapabilitySupport.Supported)
            .Add(ToolIsolationGuarantee.BlocksExternalDataDisclosure, CapabilitySupport.Supported)
            .Add(ToolIsolationGuarantee.BlocksExternalSideEffects, CapabilitySupport.Supported)) { Funding = ExecutionFunding.Local, InferenceLocation = InferenceLocation.InsideDeployment };

    public Task<ProviderHealth> CheckHealthAsync(CancellationToken token) => Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy));

    public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken token)
    {
        if (scenario == Scenario.BeforeTransport)
        {
            Reached.SetResult();
            await Continue.Task.WaitAsync(token);
        }
        armCutoff?.Invoke();
        return await request.StartProviderOperationAsync(StartTransport, token);
    }

    private Task<ExecutionResult> StartTransport(CancellationToken token)
    {
        if (scenario is Scenario.OrderedLaunch or Scenario.ExpiredLaunch)
        {
            Reached.SetResult();
            try
            {
                // Simulate a stalled synchronous preparation that checks the token before sending.
                Continue.Task.GetAwaiter().GetResult();
                token.ThrowIfCancellationRequested();
            }
            finally { StallReturned.SetResult(); }
        }
        Interlocked.Increment(ref sends);
        return FinishTransportAsync(token);
    }

    private async Task<ExecutionResult> FinishTransportAsync(CancellationToken token)
    {
        if (scenario is Scenario.InFlight or Scenario.OrderedLaunch)
        {
            Reached.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        }
        return new(ExecutionStatus.Succeeded, null, "synthetic", new(1, 0, null, 1, null), TimeSpan.Zero, null)
            { LocalComputeSlotsUsed = 1 };
    }
}
