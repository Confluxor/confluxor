using System.Collections.Concurrent;
using System.Collections.Immutable;
using Orchestrix.Core;

namespace Orchestrix.Host.Verification;

/// <summary>A tool-free in-process fixture. No process, network, model or credential is involved.</summary>
internal sealed class NativeInferenceFixture : IAsyncDisposable
{
    private const string ProviderId = "fixture-native";
    private readonly HostComposition host;
    private readonly ProviderRegistry registry = new();
    private int acquisitions;
    private int alternativeAcquisitions;
    private int transportCalls;

    internal TaskCompletionSource Dispatched { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource TransportCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal int Acquisitions => Volatile.Read(ref acquisitions);
    internal int AlternativeAcquisitions => Volatile.Read(ref alternativeAcquisitions);
    internal int TransportCalls => Volatile.Read(ref transportCalls);
    internal ProviderRegistration StaticRegistration => registry.ListRegistered()
        .Single(item => item.Capabilities.ProviderId == ProviderId);
    internal CapabilitySupport ModeSupport(ExecutionMode mode) => StaticRegistration.Capabilities.ExecutionModes[mode];

    internal NativeInferenceFixture(Func<CancellationToken, Task<ExecutionResult>>? transport = null,
        CapabilitySupport pureSupport = CapabilitySupport.Supported, TimeProvider? clock = null)
    {
        var capabilities = new ProviderCapabilities(ProviderId,
            ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty
                .Add(ExecutionMode.PureInference, pureSupport)
                .Add(ExecutionMode.AgentExecution, CapabilitySupport.Unsupported),
            CapabilitySupport.Unsupported, CapabilitySupport.Unsupported, CapabilitySupport.Supported,
            CapabilitySupport.Unsupported, CapabilitySupport.Unsupported,
            ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
            ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty
                .Add(ToolIsolationGuarantee.BlocksAllToolExecution, CapabilitySupport.Supported)
                .Add(ToolIsolationGuarantee.BlocksExternalDataDisclosure, CapabilitySupport.Supported)
                .Add(ToolIsolationGuarantee.BlocksExternalSideEffects, CapabilitySupport.Supported))
        {
            Funding = ExecutionFunding.Local
        };

        registry.Register(capabilities, true, _ =>
        {
            Interlocked.Increment(ref acquisitions);
            return Task.FromResult<IProviderCapabilitySource>(new NativeAdapter(capabilities, DispatchAsync));
        });
        registry.Register(capabilities with { ProviderId = "fixture-alternative" }, true, _ =>
        {
            Interlocked.Increment(ref alternativeAcquisitions);
            throw new InvalidOperationException("Fallback must never acquire this fixture.");
        });

        var config = DeploymentConfiguration.Load(null, _ => null);
        host = new(registry, config with { Resources = config.Resources with { AllowLocal = true } }, clock ?? TimeProvider.System);

        async Task<ExecutionResult> DispatchAsync(CancellationToken token)
        {
            Interlocked.Increment(ref transportCalls);
            Dispatched.TrySetResult();
            try
            {
                return transport is null ? Success() : await transport(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                TransportCancelled.TrySetResult();
                throw;
            }
        }
    }

    internal Task<CoordinatedExecutionResult> Run(CoordinatedExecutionRequest request, CancellationToken token = default) =>
        host.ExecuteAsync(request, token);

    internal static CoordinatedExecutionRequest Request(TimeSpan? timeout = null) => new(
        ProviderId, "fixture-task", ExecutionRequest.ForPureInference("fixture-input", "fixture-model", timeout),
        ExecutionPolicyProfiles.PureInference(),
        new() { AllowedModes = [ExecutionMode.PureInference], HumanApprovalGranted = true },
        new(), new(), new() { LocalComputeSlots = 1, Duration = TimeSpan.FromMilliseconds(500) }, TimeSpan.FromSeconds(30))
    {
        LocalComputeSlotsAvailable = 1
    };

    internal static ExecutionResult Success() => new(
        ExecutionStatus.Succeeded, null, "fixture-output", new(3, 0, null, 4, null), TimeSpan.Zero, null)
    {
        LocalComputeSlotsUsed = 1
    };

    internal static async Task<ExecutionResult> Hold(CancellationToken token)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
        throw new InvalidOperationException("A held fixture must be cancelled.");
    }

    public ValueTask DisposeAsync() => host.DisposeAsync();

    private sealed class NativeAdapter(ProviderCapabilities capabilities, Func<CancellationToken, Task<ExecutionResult>> transport)
        : IProviderCapabilitySource, IExecutionProvider, IProviderHealthCheck
    {
        public ProviderCapabilities Capabilities => capabilities;

        public Task<ProviderHealth> CheckHealthAsync(CancellationToken token) =>
            Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy));

        public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken token)
        {
            if (request is not { Mode: ExecutionMode.PureInference, WorkingDirectory: null, Sandbox: null, ReasoningEffort: null })
                return Task.FromResult<ExecutionResult>(new(ExecutionStatus.UnsupportedExecutionMode, null, null, null, TimeSpan.Zero, null));
            return transport(token);
        }
    }
}

internal sealed class FixtureClock : TimeProvider
{
    private readonly ConcurrentBag<OneShot> timers = [];
    private long ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Interlocked.Read(ref ticks);
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new OneShot(this, callback, state);
        timer.Change(dueTime, period);
        timers.Add(timer);
        return timer;
    }

    internal void Advance(TimeSpan elapsed)
    {
        var now = Interlocked.Add(ref ticks, elapsed.Ticks);
        foreach (var timer in timers)
            timer.Fire(now);
    }

    private sealed class OneShot(FixtureClock clock, TimerCallback callback, object? state) : ITimer
    {
        private long due = long.MaxValue;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (period != Timeout.InfiniteTimeSpan)
                throw new NotSupportedException("The fixture expects one-shot deadlines.");
            Interlocked.Exchange(ref due, dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock.GetTimestamp() + dueTime.Ticks);
            return true;
        }

        internal void Fire(long now)
        {
            var target = Interlocked.Read(ref due);
            if (target <= now && Interlocked.CompareExchange(ref due, long.MaxValue, target) == target)
                callback(state);
        }

        public void Dispose() => Interlocked.Exchange(ref due, long.MaxValue);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
