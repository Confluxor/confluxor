using Confluxor.Core.Observability;
namespace Confluxor.Core;

/// <summary>Static registration metadata. Runtime health belongs to the provider's health check.</summary>
public sealed record ProviderRegistration(ProviderCapabilities Capabilities, bool Enabled)
{
    public VerifiedUsageCreditRoute? UsageCreditEvidence { get; init; }
    public VerifiedMonetaryRoute? MonetaryEvidence { get; init; }
    public Scheduling.IProviderOutcomeAuthority? OutcomeAuthority { get; init; }
    internal string? CommittedDispatchQualification { get; init; }
    internal bool PersonalProviderManagedSubscription { get; init; }
    internal Guid? CredentialGeneration { get; init; }
    internal string? StableBuildRoute { get; init; }
}

/// <summary>Stores provider declarations and owns instances created by its factories.</summary>
public sealed class ProviderRegistry : IAsyncDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource lifetime = new();
    private readonly HashSet<Task> coordinatedOperations = [];
    private Task? disposal;

    /// <summary>
    /// Registers a factory without calling it. Each successful factory call transfers a distinct,
    /// exclusively owned provider with the declared capabilities to the registry.
    /// The factory must clean up partial resources on failure or cancellation.
    /// </summary>
    public void Register(ProviderCapabilities capabilities, bool enabled,
        Func<CancellationToken, Task<IProviderCapabilitySource>> factory) =>
        Register(capabilities, enabled, factory, null);

    /// <summary>Register deployment-verified upstream funding controls for the exact provider/model route.</summary>
    public void Register(ProviderCapabilities capabilities, bool enabled,
        Func<CancellationToken, Task<IProviderCapabilitySource>> factory, VerifiedMonetaryRoute? monetaryEvidence,
        VerifiedUsageCreditRoute? usageCreditEvidence = null,
        Scheduling.IProviderOutcomeAuthority? outcomeAuthority = null) =>
        Register(capabilities, enabled, factory, monetaryEvidence, usageCreditEvidence, outcomeAuthority, null);

    /// <summary>Register a verified route which refuses execution without a committed reservation binding.</summary>
    public void Register(ProviderCapabilities capabilities, bool enabled,
        Func<CancellationToken, Task<IProviderCapabilitySource>> factory, VerifiedMonetaryRoute? monetaryEvidence,
        VerifiedUsageCreditRoute? usageCreditEvidence, Scheduling.IProviderOutcomeAuthority? outcomeAuthority,
        string? committedDispatchQualification, bool personalProviderManagedSubscription = false, Guid? credentialGeneration = null) =>
        Register(capabilities, enabled, factory, monetaryEvidence, usageCreditEvidence, outcomeAuthority,
            committedDispatchQualification, personalProviderManagedSubscription, credentialGeneration, null);

    /// <summary>Register the active qualification and the durable binding for an installed personal Build route.</summary>
    public void Register(ProviderCapabilities capabilities, bool enabled,
        Func<CancellationToken, Task<IProviderCapabilitySource>> factory, VerifiedMonetaryRoute? monetaryEvidence,
        VerifiedUsageCreditRoute? usageCreditEvidence, Scheduling.IProviderOutcomeAuthority? outcomeAuthority,
        string? committedDispatchQualification, bool personalProviderManagedSubscription, Guid? credentialGeneration,
        string? stableBuildRoute) => Register(capabilities, enabled, factory, monetaryEvidence, usageCreditEvidence,
            outcomeAuthority, committedDispatchQualification, personalProviderManagedSubscription, credentialGeneration,
            stableBuildRoute, null);

    /// <summary>Registers a route with a synchronous readiness check that does not acquire resources or start work.</summary>
    public void Register(ProviderCapabilities capabilities, bool enabled,
        Func<CancellationToken, Task<IProviderCapabilitySource>> factory, VerifiedMonetaryRoute? monetaryEvidence,
        VerifiedUsageCreditRoute? usageCreditEvidence, Scheduling.IProviderOutcomeAuthority? outcomeAuthority,
        string? committedDispatchQualification, bool personalProviderManagedSubscription, Guid? credentialGeneration,
        string? stableBuildRoute, Func<bool>? availability)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentException.ThrowIfNullOrWhiteSpace(capabilities.ProviderId);
        ArgumentNullException.ThrowIfNull(factory);
        if (committedDispatchQualification is not null &&
            (committedDispatchQualification.Length != 64 || !committedDispatchQualification.All(char.IsAsciiHexDigit) ||
             outcomeAuthority is not null && outcomeAuthority.Qualification != committedDispatchQualification))
            throw new ArgumentException("The committed dispatch requires the exact route qualification digest.",
                nameof(committedDispatchQualification));

        if (personalProviderManagedSubscription && (capabilities.Funding != ExecutionFunding.Subscription ||
            committedDispatchQualification is null || capabilities.SupportsSubscriptionQuota || usageCreditEvidence is not null ||
            capabilities.PreventsAdditionalUsageCredits == CapabilitySupport.Supported))
            throw new ArgumentException("Personal subscription requires a committed route with provider-managed admission.");
        if (credentialGeneration == Guid.Empty || credentialGeneration is not null && committedDispatchQualification is null)
            throw new ArgumentException("Credential metadata requires a committed route and an opaque generation.", nameof(credentialGeneration));
        if (stableBuildRoute is not null && (!personalProviderManagedSubscription ||
            !Scheduling.WorkspaceProviderPolicy.ValidRevision(stableBuildRoute)))
            throw new ArgumentException("A stable Build route requires a committed personal subscription.", nameof(stableBuildRoute));

        lock (gate)
        {
            ThrowIfDisposing();
            var registration = new ProviderRegistration(capabilities, enabled)
            {
                MonetaryEvidence = monetaryEvidence, UsageCreditEvidence = usageCreditEvidence,
                OutcomeAuthority = outcomeAuthority, CommittedDispatchQualification = committedDispatchQualification,
                PersonalProviderManagedSubscription = personalProviderManagedSubscription, CredentialGeneration = credentialGeneration,
                StableBuildRoute = stableBuildRoute
            };
            if (!entries.TryAdd(capabilities.ProviderId, new(registration, factory, availability)))
                throw new ArgumentException("The provider identifier is already registered.", nameof(capabilities));
        }
    }

    /// <summary>Register a bounded metadata-only operation independently of inference acquisition.</summary>
    public void RegisterModelDiscovery(string providerId, Func<int, Func<bool>, CancellationToken, Task<PublicModelPage>> discover)
    {
        ArgumentNullException.ThrowIfNull(discover);
        lock (gate)
        {
            ThrowIfDisposing();
            var entry = GetEntry(providerId);
            if (!entry.Registration.Capabilities.SupportsModelCatalogue || entry.Discover is not null)
                throw new InvalidOperationException("Model discovery is unavailable or already registered.");
            entry.Discover = discover;
        }
    }

    public bool HasModelDiscovery(string providerId)
    {
        lock (gate)
        {
            ThrowIfDisposing();
            return entries.TryGetValue(providerId, out var entry) && entry.Discover is not null;
        }
    }

    public Task<PublicModelPage> DiscoverModelsAsync(string providerId, int limit, Func<bool> current, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (limit is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(limit));
        lock (gate)
        {
            ThrowIfDisposing();
            var entry = GetEntry(providerId);
            var discover = entry.Discover ?? throw new InvalidOperationException("Model discovery is unavailable.");
            return RunBorrowedAsync(async () =>
            {
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
                budget.Token.ThrowIfCancellationRequested();
                if (!current()) throw new UnauthorizedAccessException("Model discovery authority changed.");
                if (Interlocked.CompareExchange(ref entry.Discovering, 1, 0) != 0)
                    throw new ModelDiscoveryBusyException();
                try { return await discover(limit, current, budget.Token).ConfigureAwait(false); }
                finally { Volatile.Write(ref entry.Discovering, 0); }
            }, token);
        }
    }

    public IReadOnlyList<ProviderRegistration> ListRegistered() => Snapshot(_ => true);

    public IReadOnlyList<ProviderRegistration> ListEnabled() => Snapshot(registration => registration.Enabled);

    internal ProviderRegistration? FindRegistration(string providerId)
    {
        lock (gate)
        {
            ThrowIfDisposing();
            return entries.GetValueOrDefault(providerId)?.EffectiveRegistration;
        }
    }

    public ProviderCapabilities GetCapabilities(string providerId)
    {
        lock (gate)
        {
            ThrowIfDisposing();
            return GetEntry(providerId).Registration.Capabilities;
        }
    }

    public IReadOnlyList<ProviderRegistration> FindEnabledByExecutionMode(ExecutionMode mode) =>
        Snapshot(registration => registration.Enabled && Enum.IsDefined(mode)
            && registration.Capabilities.SupportsExecutionMode(mode));

    /// <summary>
    /// Borrows a shared instance until registry shutdown. Cancellation stops this caller's wait.
    /// Only registry shutdown cancels the factory token. Callers must finish using the instance
    /// before disposing the registry and must leave provider disposal to the registry.
    /// </summary>
    public Task<IProviderCapabilitySource> AcquireAsync(
        string providerId, CancellationToken cancellationToken = default) =>
        AcquireAsync(providerId, cancellationToken, cancelFactoryOnWithdrawal: false);

    internal async Task<IProviderCapabilitySource> AcquireAsync(
        string providerId, CancellationToken cancellationToken, bool cancelFactoryOnWithdrawal)
    {
        using var acquisitionSpan = EngineTrace.Start(EngineOperation.ProviderAcquisition);
        Entry entry;
        TaskCompletionSource<IProviderCapabilitySource> attempt;
        bool start;
        lock (gate)
        {
            ThrowIfDisposing();
            entry = GetEntry(providerId);
            if (!entry.EffectiveRegistration.Enabled)
                throw new InvalidOperationException("The provider is disabled.");
            cancellationToken.ThrowIfCancellationRequested();

            start = entry.Attempt is null;
            attempt = entry.Attempt ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        if (start)
            _ = InitializeAsync(entry, attempt, cancelFactoryOnWithdrawal ? cancellationToken : CancellationToken.None);

        var provider = await attempt.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        lock (gate)
        {
            ThrowIfDisposing();
            if (!entry.EffectiveRegistration.Enabled)
                throw new InvalidOperationException("The provider is disabled.");
            cancellationToken.ThrowIfCancellationRequested();
            return provider;
        }
    }

    // A coordinator may stop waiting while a provider still uses its registry-owned resources.
    internal Task<T> RunBorrowedAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            ThrowIfDisposing();
            cancellationToken.ThrowIfCancellationRequested();
            var task = Task.Run(operation, cancellationToken);
            coordinatedOperations.Add(task);
            _ = ReleaseBorrowAsync(task);
            return task;
        }
    }

    private async Task ReleaseBorrowAsync(Task operation)
    {
        await operation.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        lock (gate)
            coordinatedOperations.Remove(operation);
    }

    public ValueTask DisposeAsync()
    {
        TaskCompletionSource completion;
        Task<IProviderCapabilitySource>[] attempts;
        Task[] operations;
        lock (gate)
        {
            if (disposal is not null)
                return new(disposal);

            attempts = entries.Values.Select(entry => entry.Attempt?.Task).OfType<Task<IProviderCapabilitySource>>()
                .ToArray();
            operations = coordinatedOperations.ToArray();
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            disposal = completion.Task;
            entries.Clear();
        }

        _ = DisposeOwnedAsync(attempts, operations, completion);
        return new(completion.Task);
    }

    private IReadOnlyList<ProviderRegistration> Snapshot(Func<ProviderRegistration, bool> predicate)
    {
        lock (gate)
        {
            ThrowIfDisposing();
            return entries.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Value.EffectiveRegistration).Where(predicate).ToArray();
        }
    }

    private Entry GetEntry(string providerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        return entries.TryGetValue(providerId, out var entry)
            ? entry
            : throw new KeyNotFoundException("The provider identifier is not registered.");
    }

    private void ThrowIfDisposing() => ObjectDisposedException.ThrowIf(disposal is not null, this);

    private async Task InitializeAsync(Entry entry, TaskCompletionSource<IProviderCapabilitySource> attempt,
        CancellationToken acquisitionToken)
    {
        using var acquisition = acquisitionToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, acquisitionToken) : null;
        var token = acquisition?.Token ?? lifetime.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            var provider = await entry.Factory(token).ConfigureAwait(false);
            attempt.SetResult(provider ?? throw new InvalidOperationException("The provider factory returned null."));
        }
        catch (Exception error)
        {
            lock (gate)
            {
                entry.Attempt = null;
                if (error is OperationCanceledException cancelled)
                    attempt.SetCanceled(cancelled.CancellationToken);
                else
                {
                    attempt.SetException(error);
                    // Every caller may have stopped waiting before the factory failed.
                    _ = attempt.Task.Exception;
                }
            }
        }
    }

    private async Task DisposeOwnedAsync(Task<IProviderCapabilitySource>[] attempts, Task[] operations, TaskCompletionSource completion)
    {
        var errors = new List<Exception>();
        try
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            errors.Add(error);
        }

        // Callers may have returned on a deadline. Drain active operations before disposing their providers.
        await Task.WhenAll(operations).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        foreach (var attempt in attempts)
        {
            IProviderCapabilitySource provider;
            try
            {
                provider = await attempt.ConfigureAwait(false);
            }
            catch
            {
                // Failed factories retain responsibility for partial resources.
                continue;
            }

            try
            {
                if (provider is IAsyncDisposable asyncDisposable)
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                else if (provider is IDisposable disposable)
                    disposable.Dispose();
            }
            catch (Exception error)
            {
                errors.Add(error);
            }
        }

        lifetime.Dispose();
        if (errors.Count == 0)
            completion.SetResult();
        else
            completion.SetException(new AggregateException(errors));
    }

    private sealed class Entry(ProviderRegistration registration,
        Func<CancellationToken, Task<IProviderCapabilitySource>> factory, Func<bool>? availability)
    {
        internal int Discovering;
        internal Func<int, Func<bool>, CancellationToken, Task<PublicModelPage>>? Discover { get; set; }
        internal ProviderRegistration Registration { get; } = registration;
        internal ProviderRegistration EffectiveRegistration => Registration.Enabled && availability?.Invoke() == false
            ? Registration with { Enabled = false } : Registration;
        internal Func<CancellationToken, Task<IProviderCapabilitySource>> Factory { get; } = factory;
        internal TaskCompletionSource<IProviderCapabilitySource>? Attempt { get; set; }
    }
}
