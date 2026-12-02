using System.Collections.Immutable;
using Orchestrator.Core;
using Orchestrator.Providers.Codex;

internal static class RegistryTests
{
    internal static async Task EnumeratesStaticRegistrationsWithoutStartingFactories()
    {
        await using var registry = new ProviderRegistry();
        var descriptor = Describe("zeta");
        var calls = 0;
        Task<IProviderCapabilitySource> Factory(CancellationToken _)
        {
            calls++;
            return Task.FromResult<IProviderCapabilitySource>(new FakeProvider(descriptor));
        }

        registry.Register(descriptor, true, Factory);
        registry.Register(Describe("alpha"), false, Factory);

        Check.Sequence(new[] { "alpha", "zeta" }, Ids(registry.ListRegistered()));
        Check.Sequence(new[] { "zeta" }, Ids(registry.ListEnabled()));
        Check.Equal(false, registry.ListRegistered()[0].Enabled);
        Check.Equal(true, ReferenceEquals(descriptor, registry.GetCapabilities("zeta")));
        Check.Equal("alpha", registry.GetCapabilities("alpha").ProviderId);
        await registry.DisposeAsync();
        Check.Equal(0, calls);
    }

    internal static async Task RejectsDuplicateIdentifiersAndPreservesOriginal()
    {
        await using var registry = new ProviderRegistry();
        var descriptor = Describe("same");
        registry.Register(descriptor, false, UnexpectedFactory);
        await Check.ThrowsAsync<ArgumentException>(() =>
        {
            registry.Register(Describe("same", CapabilitySupport.Supported), true, UnexpectedFactory);
            return Task.CompletedTask;
        });

        Check.Equal(true, ReferenceEquals(descriptor, registry.GetCapabilities("same")));
        Check.Equal(0, registry.ListEnabled().Count);
    }

    internal static async Task RejectsUnknownIdentifiers()
    {
        await using var registry = new ProviderRegistry();
        registry.Register(Describe("fixture"), true, UnexpectedFactory);
        await Check.ThrowsAsync<KeyNotFoundException>(() =>
        {
            registry.GetCapabilities("missing");
            return Task.CompletedTask;
        });
        await Check.ThrowsAsync<KeyNotFoundException>(() => registry.AcquireAsync("Fixture"));
    }

    internal static async Task RejectsDisabledAcquisition()
    {
        await using var registry = new ProviderRegistry();
        registry.Register(Describe("disabled"), false, UnexpectedFactory);
        var error = await Check.ThrowsAsync<InvalidOperationException>(() => registry.AcquireAsync("disabled"));
        Check.Equal("The provider is disabled.", error.Message);
    }

    internal static async Task FiltersOnlyConfirmedExecutionModes()
    {
        await using var registry = new ProviderRegistry();
        registry.Register(Describe("agent", CapabilitySupport.Supported), true, UnexpectedFactory);
        registry.Register(Describe("disabled-agent", CapabilitySupport.Supported), false, UnexpectedFactory);
        registry.Register(Describe("missing"), true, UnexpectedFactory);
        registry.Register(Describe("unknown", CapabilitySupport.Unknown), true, UnexpectedFactory);
        registry.Register(Describe("unverified", CapabilitySupport.Unverified), true, UnexpectedFactory);
        registry.Register(Describe("unsupported", CapabilitySupport.Unsupported), true, UnexpectedFactory);
        var descriptor = Describe("pure");
        registry.Register(descriptor with
        {
            ExecutionModes = descriptor.ExecutionModes.Add(ExecutionMode.PureInference, CapabilitySupport.Supported)
                .Add((ExecutionMode)99, CapabilitySupport.Supported)
        }, true, UnexpectedFactory);

        Check.Sequence(new[] { "agent" }, Ids(registry.FindEnabledByExecutionMode(ExecutionMode.AgentExecution)));
        Check.Sequence(new[] { "pure" }, Ids(registry.FindEnabledByExecutionMode(ExecutionMode.PureInference)));
        Check.Equal(0, registry.FindEnabledByExecutionMode((ExecutionMode)99).Count);
    }

    internal static async Task InitializesLazilyAndReusesInstance()
    {
        await using var registry = new ProviderRegistry();
        var descriptor = Describe("lazy");
        var provider = new FakeProvider(descriptor);
        var calls = 0;
        registry.Register(descriptor, true, _ =>
        {
            calls++;
            return Task.FromResult<IProviderCapabilitySource>(provider);
        });

        Check.Equal(0, calls);
        Check.Equal(true, ReferenceEquals(provider, await registry.AcquireAsync("lazy")));
        Check.Equal(true, ReferenceEquals(provider, await registry.AcquireAsync("lazy")));
        Check.Equal(1, calls);
    }

    internal static async Task SharesConcurrentAcquisitions()
    {
        await using var registry = new ProviderRegistry();
        var descriptor = Describe("shared");
        var result = NewResult();
        var calls = 0;
        registry.Register(descriptor, true, _ =>
        {
            Interlocked.Increment(ref calls);
            return result.Task;
        });

        var first = registry.AcquireAsync("shared");
        var second = registry.AcquireAsync("shared");
        Check.Equal(false, second.IsCompleted);
        var provider = new FakeProvider(descriptor);
        result.SetResult(provider);

        Check.Equal(true, (await Task.WhenAll(first, second)).All(item => ReferenceEquals(provider, item)));
        Check.Equal(1, calls);
    }

    internal static async Task SharesFailureAndAllowsExplicitRetry()
    {
        await using var registry = new ProviderRegistry();
        var descriptor = Describe("retry");
        var firstResult = NewResult();
        var provider = new FakeProvider(descriptor);
        var calls = 0;
        registry.Register(descriptor, true, _ => ++calls == 1
            ? firstResult.Task
            : Task.FromResult<IProviderCapabilitySource>(provider));

        var first = registry.AcquireAsync("retry");
        var second = registry.AcquireAsync("retry");
        var failure = new InvalidOperationException("Synthetic startup failure.");
        firstResult.SetException(failure);
        Check.Equal(failure, await Check.ThrowsAsync<InvalidOperationException>(() => first));
        Check.Equal(failure, await Check.ThrowsAsync<InvalidOperationException>(() => second));
        Check.Equal(1, calls);
        Check.Equal(descriptor, registry.GetCapabilities("retry"));
        Check.Equal(true, ReferenceEquals(provider, await registry.AcquireAsync("retry")));
        Check.Equal(2, calls);
    }

    internal static async Task PrecancelledAcquisitionDoesNotInitialize()
    {
        await using var registry = new ProviderRegistry();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        registry.Register(Describe("cancelled"), true, UnexpectedFactory);

        await Check.ThrowsAsync<OperationCanceledException>(
            () => registry.AcquireAsync("cancelled", cancellation.Token));
    }

    internal static async Task CancellingOneWaiterPreservesSharedInitialization()
    {
        await using var registry = new ProviderRegistry();
        using var cancellation = new CancellationTokenSource();
        var descriptor = Describe("waiters");
        var result = NewResult();
        CancellationToken factoryToken = default;
        var calls = 0;
        registry.Register(descriptor, true, token =>
        {
            factoryToken = token;
            calls++;
            return result.Task;
        });

        var first = registry.AcquireAsync("waiters", cancellation.Token);
        var second = registry.AcquireAsync("waiters");
        try
        {
            cancellation.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(() => first);
            Check.Equal(false, factoryToken.IsCancellationRequested);
            Check.Equal(false, second.IsCompleted);
        }
        finally
        {
            result.SetResult(new FakeProvider(descriptor));
        }

        Check.Equal(descriptor, (await second).Capabilities);
        Check.Equal(1, calls);
    }

    internal static async Task ShutdownCancelsCooperativeFactory()
    {
        await using var registry = new ProviderRegistry();
        var partialResourceCleanups = 0;
        registry.Register(Describe("cooperative"), true, async token =>
        {
            try
            {
                return await NewResult().Task.WaitAsync(token);
            }
            finally
            {
                partialResourceCleanups++;
            }
        });

        var pending = registry.AcquireAsync("cooperative");
        await registry.DisposeAsync();
        await Check.ThrowsAsync<OperationCanceledException>(() => pending);
        Check.Equal(1, partialResourceCleanups);
    }

    internal static async Task ShutdownDisposesLateFactoryResult()
    {
        await using var registry = new ProviderRegistry();
        var descriptor = Describe("late");
        var result = NewResult();
        var provider = new FakeProvider(descriptor);
        var cancellationSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        registry.Register(descriptor, true, async token =>
        {
            using var registration = token.Register(() => cancellationSeen.SetResult());
            return await result.Task;
        });

        var pending = registry.AcquireAsync("late");
        var shutdown = registry.DisposeAsync().AsTask();
        try
        {
            await cancellationSeen.Task;
            Check.Equal(false, shutdown.IsCompleted);
            await Check.ThrowsAsync<ObjectDisposedException>(() => registry.AcquireAsync("late"));
        }
        finally
        {
            result.SetResult(provider);
        }

        await shutdown;
        await Check.ThrowsAsync<ObjectDisposedException>(() => pending);
        Check.Equal(1, provider.AsyncDisposals);
        Check.Equal(0, provider.SyncDisposals);
    }

    internal static async Task DisposesEachOwnedInstanceOnceEvenWhenDisposalFails()
    {
        var registry = new ProviderRegistry();
        var asyncProvider = new FakeProvider(Describe("async"), failDisposal: true);
        var syncProvider = new SyncProvider(Describe("sync"));
        registry.Register(asyncProvider.Capabilities, true, _ =>
            Task.FromResult<IProviderCapabilitySource>(asyncProvider));
        registry.Register(syncProvider.Capabilities, true, _ =>
            Task.FromResult<IProviderCapabilitySource>(syncProvider));
        registry.Register(Describe("unused"), true, UnexpectedFactory);
        await registry.AcquireAsync("async");
        await registry.AcquireAsync("sync");

        var first = registry.DisposeAsync().AsTask();
        var second = registry.DisposeAsync().AsTask();
        Check.Equal(true, ReferenceEquals(first, second));
        var error = await Check.ThrowsAsync<AggregateException>(() => first);
        Check.Equal(1, error.InnerExceptions.Count);
        Check.Equal(1, asyncProvider.AsyncDisposals);
        Check.Equal(0, asyncProvider.SyncDisposals);
        Check.Equal(1, syncProvider.Disposals);
    }

    internal static async Task DiscoversCodexWithoutConnecting()
    {
        await using var registry = new ProviderRegistry();
        // Even validating these options during registration would fail.
        CodexProvider.Register(registry, enabled: true, options: new CodexOptions { ExecutablePath = "" });

        Check.Equal(CodexProvider.Descriptor, registry.GetCapabilities("codex"));
        Check.Sequence(new[] { "codex" }, Ids(registry.FindEnabledByExecutionMode(ExecutionMode.AgentExecution)));
        Check.Equal(0, registry.FindEnabledByExecutionMode(ExecutionMode.PureInference).Count);
    }

    internal static async Task AcquiresCodexThroughFixtureProcess()
    {
        await using var registry = new ProviderRegistry();
        CodexProvider.Register(registry, enabled: true, options: TestData.Options());

        var provider = await registry.AcquireAsync("codex");
        Check.Equal(true, provider is IAgentExecution);
        Check.Equal(CodexProvider.Descriptor, provider.Capabilities);
        Check.Equal(1, (await ((IModelCatalogue)provider).ListModelsAsync()).Count);
    }

    private static IEnumerable<string> Ids(IReadOnlyList<ProviderRegistration> registrations) =>
        registrations.Select(registration => registration.Capabilities.ProviderId);

    private static ProviderCapabilities Describe(string id, CapabilitySupport? agent = null)
    {
        var modes = ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty;
        return new(id, agent.HasValue ? modes.Add(ExecutionMode.AgentExecution, agent.Value) : modes,
            CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown,
            CapabilitySupport.Unknown, CapabilitySupport.Unknown,
            ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
            ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty);
    }

    private static Task<IProviderCapabilitySource> UnexpectedFactory(CancellationToken _) =>
        throw new Exception("The provider factory should not be invoked.");

    private static TaskCompletionSource<IProviderCapabilitySource> NewResult() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class FakeProvider(ProviderCapabilities capabilities, bool failDisposal = false)
        : IProviderCapabilitySource, IAsyncDisposable, IDisposable
    {
        public ProviderCapabilities Capabilities { get; } = capabilities;
        internal int AsyncDisposals { get; private set; }
        internal int SyncDisposals { get; private set; }

        public ValueTask DisposeAsync()
        {
            AsyncDisposals++;
            return failDisposal
                ? ValueTask.FromException(new InvalidOperationException("Synthetic disposal failure."))
                : ValueTask.CompletedTask;
        }

        public void Dispose() => SyncDisposals++;
    }

    private sealed class SyncProvider(ProviderCapabilities capabilities) : IProviderCapabilitySource, IDisposable
    {
        public ProviderCapabilities Capabilities { get; } = capabilities;
        internal int Disposals { get; private set; }
        public void Dispose() => Disposals++;
    }
}
