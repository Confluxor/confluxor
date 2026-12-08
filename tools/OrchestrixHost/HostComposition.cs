using Orchestrix.Core;
using Orchestrix.Core.Persistence;
using Orchestrix.Core.Scheduling;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Providers.Codex;
using Orchestrix.Providers.OpenAICompatible;

namespace Orchestrix.Host;

/// <summary>Owns provider lifetime. Inspection never acquires providers, credentials or database connections.</summary>
internal sealed class HostComposition : IAsyncDisposable
{
    internal const string LoopbackChatAdapter = "openai-compatible";
    private readonly ProviderRegistry registry;
    private readonly DeploymentConfiguration config;
    private readonly ExecutionCoordinator coordinator;

    internal int RegisteredCount => registry.ListRegistered().Count;
    internal int EnabledCount => registry.ListEnabled().Count;

    internal HostComposition(ProviderRegistry registry, DeploymentConfiguration config, TimeProvider clock)
    {
        this.registry = registry;
        this.config = config;
        coordinator = new(registry, clock);
    }

    internal static HostComposition Create(DeploymentConfiguration config)
    {
        // Both portable entry points use this composition root before creating network clients.
        if (OperatingSystem.IsMacOS())
            AppContext.SetSwitch("System.Net.Security.UseNetworkFramework", true);

        // Validate registrations before constructing the registry. Unknown disabled adapters are
        // representable for planning, but can neither register nor be enabled.
        foreach (var provider in config.Providers)
        {
            if (provider.Adapter == LoopbackChatAdapter)
            {
                if (provider.Endpoint.Kind != EndpointKind.LocalHttp || provider.Endpoint.Executable is not null ||
                    !Uri.TryCreate(provider.Endpoint.Address, UriKind.Absolute, out var endpoint) ||
                    !LoopbackChatProvider.IsSupportedEndpoint(endpoint))
                    throw new ConfigurationException("OpenAI-compatible chat requires a literal loopback HTTP chat endpoint.");
                if (provider.Enabled && (!provider.IsolatedLocalInferenceConfirmed || !config.Resources.AllowLocal ||
                    config.Routing.Strategy == RoutingStrategy.CloudOnly))
                    throw new ConfigurationException("OpenAI-compatible chat requires confirmed isolated local inference and local capacity policy.");
                continue;
            }

            if (provider.IsolatedLocalInferenceConfirmed)
                throw new ConfigurationException("Isolation confirmation applies only to OpenAI-compatible chat.");
            if (provider.Adapter != "codex")
            {
                if (provider.Enabled)
                    throw new ConfigurationException("An enabled provider has no installed adapter.");
                continue;
            }

            if (provider.Id != CodexProvider.Descriptor.ProviderId || provider.Endpoint.Kind != EndpointKind.LocalProcess)
                throw new ConfigurationException("A Codex registration requires the Codex identifier and a local executable.");
            if (provider.Enabled && (!config.Resources.AllowSubscription || !config.Security.AllowAgentExecution))
                throw new ConfigurationException("The configured policies prohibit the enabled adapter's funding or execution mode.");
            if (provider.Enabled && config.Routing.Strategy == RoutingStrategy.OfflineOnly)
                throw new ConfigurationException("The offline-only preference conflicts with an enabled remote inference adapter.");
        }

        var registry = new ProviderRegistry();
        foreach (var provider in config.Providers.Where(provider => provider.Adapter == "codex"))
            CodexProvider.Register(registry, provider.Enabled, new() { ExecutablePath = provider.Endpoint.Executable! });

        foreach (var provider in config.Providers.Where(provider => provider.Adapter == LoopbackChatAdapter))
            LoopbackChatProvider.Register(registry, provider.Id, provider.Enabled, new Uri(provider.Endpoint.Address!),
                TimeSpan.FromSeconds(config.Resources.MaximumDurationSeconds), provider.IsolatedLocalInferenceConfirmed);

        return new(registry, config, TimeProvider.System);
    }

    internal Task<CoordinatedExecutionResult> ExecuteAsync(CoordinatedExecutionRequest request, CancellationToken token) =>
        coordinator.ExecuteAsync(Constrain(request), token);

    internal ScheduledExecution CreateScheduledExecution(DurableScheduling scheduling,
        IOrchestrationPersistence persistence, IScheduledExecutionResolver resolver, TimeProvider clock) =>
        new(scheduling, persistence, registry, new ConstrainedResolver(this, resolver), clock);

    private sealed class ConstrainedResolver(HostComposition host, IScheduledExecutionResolver resolver)
        : IScheduledExecutionResolver
    {
        public async Task<CoordinatedExecutionRequest?> ResolveAsync(ScheduledWork work, CancellationToken cancellationToken)
        {
            var request = await resolver.ResolveAsync(work, cancellationToken).ConfigureAwait(false);
            return request is null ? null : host.Constrain(request);
        }
    }

    private CoordinatedExecutionRequest Constrain(CoordinatedExecutionRequest request)
    {
        var authorisation = request.ExecutionAuthorisation;
        var scope = authorisation.GrantedAccess;
        var limit = TimeSpan.FromSeconds(config.Resources.MaximumDurationSeconds);
        var budget = request.Budget;
        var usesSubscription = registry.ListEnabled().Any(registration =>
            registration.Capabilities.ProviderId == request.ProviderId &&
            registration.Capabilities.Funding == ExecutionFunding.Subscription);
        return request with
        {
            ExecutionAuthorisation = authorisation with
            {
                RequiresHumanApproval = config.Security.RequireHumanApproval || authorisation.RequiresHumanApproval,
                AllowedModes = !config.Security.AllowAgentExecution && !authorisation.AllowedModes.IsDefault
                    ? authorisation.AllowedModes.RemoveAll(mode => mode == ExecutionMode.AgentExecution) : authorisation.AllowedModes,
                GrantedAccess = !config.Security.AllowOnwardDisclosure && scope is not null
                    ? scope with { Access = scope.Access & ~ExecutionAccess.ExternalDataDisclosure } : scope!
            },
            Budget = budget with
            {
                MaximumDuration = budget.MaximumDuration is { } current && current < limit ? current : limit,
                MaximumAttempts = Math.Min(budget.MaximumAttempts, 1),
                MaximumAdditionalUsageCredits = 0
            },
            SpendingAuthorisation = new()
            {
                SubscriptionInference = usesSubscription && config.Resources.AllowSubscription &&
                    request.SpendingAuthorisation.SubscriptionInference,
                RequireNoUsageCreditConsumption = usesSubscription
            },
            LocalComputeSlotsAvailable = config.Resources.AllowLocal ? request.LocalComputeSlotsAvailable : 0
        };
    }

    // Produces a lazy pool for exactly one explicit purpose. No database is contacted here.
    internal async ValueTask<PostgreSqlConnectionSource> CreateDatabaseSourceAsync(
        PostgreSqlConnectionPurpose purpose, CancellationToken token)
    {
        var database = config.Database;
        var connection = database?.Connections.SingleOrDefault(item => item.Purpose == purpose);
        if (database is null || connection is null)
            throw new ConfigurationException("The requested database purpose is unconfigured.");

        var options = database.OptionsFor(connection);
        options.ValidateSettings();
        ICredentialReader reader = database.Credentials switch
        {
            CredentialBackend.Environment => new EnvironmentCredentials(database.Connections),
            CredentialBackend.LegacyKeychain => new LegacyKeychainCredentials(database.Connections),
            CredentialBackend.MountedSecret => new MountedSecretCredentials(database.MountedSecretDirectory!, database.Connections),
            _ => throw new ConfigurationException("The requested database credential backend is unavailable.")
        };
        var password = await reader.ReadAsync(purpose, token).ConfigureAwait(false);
        return new(options, password);
    }

    public ValueTask DisposeAsync() => registry.DisposeAsync();
}
