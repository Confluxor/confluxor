using System.Collections.Immutable;

namespace Orchestrix.Core;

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

public sealed record ServiceTier(string Id, string DisplayName, string Description)
{
    public ServiceTierKind Kind { get; init; } = ServiceTierKind.Unknown;
}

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

public enum CapabilitySupport
{
    Unknown,
    Unsupported,
    Unverified,
    Supported
}

/// <summary>
/// Preventive controls for task-attributable activity across all available tool paths.
/// Scope controls accept the effective policy boundary or exact allowlist.
/// </summary>
public enum ToolIsolationGuarantee
{
    BlocksShellExecution,
    BlocksExternalToolAccess,
    BlocksAllToolExecution,
    BlocksFilesystemRead,
    BlocksFilesystemWrite,
    RestrictsFilesystemReadPaths,
    RestrictsFilesystemWritePaths,
    RestrictsWorkspaceBoundary,
    /// <summary>Prevents task-initiated networking across tool paths.</summary>
    BlocksNetworkAccess,
    BlocksMcpAccess,
    RestrictsMcpAllowlist,
    BlocksWebSearch,
    BlocksBrowserAutomation,
    /// <summary>Prevents onward task disclosure beyond the authorised inference submission.</summary>
    BlocksExternalDataDisclosure,
    BlocksExternalSideEffects
}

/// <summary>The inference recipient's position relative to the authorized deployment boundary.</summary>
public enum InferenceLocation { Unspecified, InsideDeployment, OutsideDeployment }

/// <summary>Adapter capabilities. Omitted map entries are unknown.</summary>
public sealed record ProviderCapabilities(
    string ProviderId,
    ImmutableDictionary<ExecutionMode, CapabilitySupport> ExecutionModes,
    CapabilitySupport ModelDiscovery,
    CapabilitySupport QuotaDiscovery,
    CapabilitySupport TokenUsageReporting,
    CapabilitySupport MonetaryCostReporting,
    CapabilitySupport ToolActivityReporting,
    ImmutableDictionary<ExecutionSandbox, CapabilitySupport> Sandboxes,
    ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport> ToolIsolation)
{
    /// <summary>Support for individual access dimensions. Keys are single ExecutionAccess flags.</summary>
    public ImmutableDictionary<ExecutionAccess, CapabilitySupport> ExecutionAccessSupport { get; init; } =
        ImmutableDictionary<ExecutionAccess, CapabilitySupport>.Empty;

    public InferenceLocation InferenceLocation { get; init; }
    public ExecutionFunding Funding { get; init; } = ExecutionFunding.Unknown;

    /// <summary>Preventive guarantee for the registered execution configuration.</summary>
    public CapabilitySupport PreventsAdditionalUsageCredits { get; init; } = CapabilitySupport.Unknown;

    /// <summary>Applies exact per-request policy bounds and explicit service tiers through the policy-bound overload.</summary>
    public CapabilitySupport PolicyBoundExecution { get; init; } = CapabilitySupport.Unknown;

    public CapabilitySupport PerInvocationUsageCreditLimit { get; init; } = CapabilitySupport.Unknown;
    public CapabilitySupport PerInvocationMonetaryLimit { get; init; } = CapabilitySupport.Unknown;

    public CapabilitySupport StructuredOutput { get; init; } = CapabilitySupport.Unknown;

    public bool SupportsModelCatalogue => ModelDiscovery == CapabilitySupport.Supported;
    public bool SupportsSubscriptionQuota => QuotaDiscovery == CapabilitySupport.Supported;
    public bool SupportsAgentExecution => SupportsExecutionMode(ExecutionMode.AgentExecution);
    public bool SupportsWorkspaceWrite =>
        Sandboxes.GetValueOrDefault(ExecutionSandbox.WorkspaceWrite) == CapabilitySupport.Supported;

    internal bool Matches(ProviderCapabilities? other) =>
        other is not null && (this == other ||
            (this with
            {
                ExecutionModes = other.ExecutionModes, Sandboxes = other.Sandboxes, ToolIsolation = other.ToolIsolation,
                ExecutionAccessSupport = other.ExecutionAccessSupport
            }) == other &&
            EqualSupport(ExecutionModes, other.ExecutionModes) && EqualSupport(Sandboxes, other.Sandboxes) &&
            EqualSupport(ToolIsolation, other.ToolIsolation) && EqualSupport(ExecutionAccessSupport, other.ExecutionAccessSupport));

    private static bool EqualSupport<T>(ImmutableDictionary<T, CapabilitySupport> left,
        ImmutableDictionary<T, CapabilitySupport> right) where T : notnull =>
        left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var value) && pair.Value == value);

    public bool SupportsExecutionMode(ExecutionMode mode) =>
        ExecutionModes.GetValueOrDefault(mode) == CapabilitySupport.Supported;
}

public interface IProviderCapabilitySource
{
    ProviderCapabilities Capabilities { get; }
}

public enum ProviderHealthStatus
{
    Healthy,
    Unavailable
}

public sealed record ProviderHealth(ProviderHealthStatus Status, string? Detail = null);

public sealed class ModelDiscoveryBusyException : InvalidOperationException;
public sealed record PublicModelIdentifier(string Id, string Model);
public sealed record PublicModelPage(IReadOnlyList<PublicModelIdentifier> Models, bool HasMore);

public interface IModelCatalogue
{
    Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(
        bool includeHidden = false, CancellationToken cancellationToken = default);
}

public interface IQuotaDiscovery
{
    Task<QuotaSnapshot> ReadQuotaAsync(CancellationToken cancellationToken = default);
}

/// <summary>Executes the specified mode and request settings, or rejects settings it cannot honour.</summary>
public interface IExecutionProvider
{
    Task<ExecutionResult> ExecuteAsync(
        ExecutionRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Opt-in execution with enforceable per-request controls beyond the default configured guarantees.</summary>
public interface IPolicyBoundExecution : IExecutionProvider
{
    Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, TaskExecutionRequirements effectiveRequirements,
        ServiceTier? tier, CancellationToken cancellationToken = default);
}

public interface IAgentExecution : IExecutionProvider
{
    new Task<ExecutionResult> ExecuteAsync(
        ExecutionRequest request, CancellationToken cancellationToken = default);

    Task<ExecutionResult> IExecutionProvider.ExecuteAsync(
        ExecutionRequest request, CancellationToken cancellationToken) =>
        ExecuteAsync(request, cancellationToken);
}

public interface IProviderHealthCheck
{
    Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken = default);
}
