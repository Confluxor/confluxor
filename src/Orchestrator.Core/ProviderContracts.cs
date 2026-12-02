namespace Orchestrator.Core;

public sealed record ReasoningEffort
{
    public ReasoningEffort(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id;
    }

    public string Id { get; }
}

public sealed record ReasoningEffortOption(ReasoningEffort Effort, string Description);

public sealed record ServiceTier(string Id, string DisplayName, string Description);

public sealed record ModelDescriptor(
    string Id,
    string Model,
    string DisplayName,
    string Description,
    ReasoningEffort DefaultReasoningEffort,
    IReadOnlyList<ReasoningEffortOption> SupportedReasoningEfforts,
    IReadOnlyList<ServiceTier> SupportedServiceTiers,
    IReadOnlyList<string> InputModalities,
    bool Hidden);

public sealed record ProviderCapabilities(
    bool SupportsModelCatalogue,
    bool SupportsSubscriptionQuota,
    bool SupportsAgentExecution,
    bool SupportsWorkspaceWrite);

public enum ProviderHealthStatus
{
    Healthy,
    Unavailable
}

public sealed record ProviderHealth(ProviderHealthStatus Status, string? Detail = null);

public interface IModelCatalogue
{
    Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(
        bool includeHidden = false, CancellationToken cancellationToken = default);
}

public interface IQuotaDiscovery
{
    Task<QuotaSnapshot> ReadQuotaAsync(CancellationToken cancellationToken = default);
}

public interface IAgentExecution
{
    Task<ExecutionResult> ExecuteAsync(
        ExecutionRequest request, CancellationToken cancellationToken = default);
}

public interface IProviderHealthCheck
{
    Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken = default);
}
