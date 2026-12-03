using Orchestrix.Core;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Providers.Codex;

namespace Orchestrix.Host;

/// <summary>Owns provider lifetime. Inspection never acquires providers, credentials or database connections.</summary>
internal sealed class HostComposition : IAsyncDisposable
{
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
        // Validate registrations before constructing the registry. Unknown disabled adapters are
        // representable for planning, but can neither register nor be enabled.
        foreach (var provider in config.Providers)
        {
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

        return new(registry, config, TimeProvider.System);
    }

    internal Task<CoordinatedExecutionResult> ExecuteAsync(CoordinatedExecutionRequest request, CancellationToken token)
    {
        var authorisation = request.ExecutionAuthorisation;
        var scope = authorisation.GrantedAccess;
        var limit = TimeSpan.FromSeconds(config.Resources.MaximumDurationSeconds);
        var budget = request.Budget;
        var constrained = request with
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
                MaximumAttempts = Math.Min(budget.MaximumAttempts, 1)
            },
            SpendingAuthorisation = new()
            {
                SubscriptionInference = config.Resources.AllowSubscription && request.SpendingAuthorisation.SubscriptionInference,
                RequireNoUsageCreditConsumption = true
            },
            LocalComputeSlotsAvailable = config.Resources.AllowLocal ? request.LocalComputeSlotsAvailable : 0
        };
        return coordinator.ExecuteAsync(constrained, token);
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
