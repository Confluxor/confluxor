using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Orchestrix.Core;

namespace Orchestrix.Providers.Codex;

public sealed class CodexProvider : IProviderCapabilitySource, IModelCatalogue, IQuotaDiscovery, IAgentExecution,
    IProviderHealthCheck, IAsyncDisposable
{
    private readonly CodexJsonRpcClient client;
    private readonly CodexModels models;
    private readonly CodexQuota quota;
    private readonly CodexExecutionAdapter execution;
    private int disposed;

    private CodexProvider(CodexJsonRpcClient client, CodexOptions options, ILogger logger)
    {
        this.client = client;
        models = new CodexModels(client);
        quota = new CodexQuota(client);
        execution = new CodexExecutionAdapter(options, logger);
    }

    public static ProviderCapabilities Descriptor { get; } = new(
        ProviderId: "codex",
        ExecutionModes: ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty
            .Add(ExecutionMode.AgentExecution, CapabilitySupport.Supported)
            .Add(ExecutionMode.PureInference, CapabilitySupport.Unsupported),
        ModelDiscovery: CapabilitySupport.Supported,
        QuotaDiscovery: CapabilitySupport.Supported,
        TokenUsageReporting: CapabilitySupport.Supported,
        MonetaryCostReporting: CapabilitySupport.Unsupported,
        ToolActivityReporting: CapabilitySupport.Supported,
        Sandboxes: ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty
            .Add(ExecutionSandbox.ReadOnly, CapabilitySupport.Supported)
            .Add(ExecutionSandbox.WorkspaceWrite, CapabilitySupport.Supported),
        ToolIsolation: ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty
            .Add(ToolIsolationGuarantee.BlocksShellExecution, CapabilitySupport.Unsupported)
            .Add(ToolIsolationGuarantee.BlocksExternalToolAccess, CapabilitySupport.Unverified)
            .Add(ToolIsolationGuarantee.BlocksAllToolExecution, CapabilitySupport.Unsupported))
    {
        Funding = ExecutionFunding.Subscription,
        PreventsAdditionalUsageCredits = CapabilitySupport.Unverified,
        PolicyBoundExecution = CapabilitySupport.Unsupported,
        StructuredOutput = CapabilitySupport.Unsupported
    };

    public ProviderCapabilities Capabilities => Descriptor;

    /// <summary>The latest full read or merged update on this connection, when available.</summary>
    public QuotaSnapshot? LatestQuota => quota.Latest;

    /// <summary>Registers Codex's static capabilities and defers connection until acquisition.</summary>
    public static void Register(ProviderRegistry registry, bool enabled,
        CodexOptions? options = null, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Register(Descriptor, enabled,
            async cancellationToken => await ConnectAsync(options, logger, cancellationToken).ConfigureAwait(false));
        registry.RegisterModelDiscovery(Descriptor.ProviderId, async (limit, current, token) =>
        {
            await using var provider = await ConnectAsync(options, logger, token).ConfigureAwait(false);
            if (!current()) throw new UnauthorizedAccessException("Catalogue authority changed.");
            var page = await provider.models.ReadPageAsync((uint)limit, null, false, token).ConfigureAwait(false);
            if (page.Models.Count > limit) throw new InvalidDataException("Catalogue page exceeds its requested size.");
            var visible = page.Models.Where(m => !m.Hidden).Select(m => new PublicModelIdentifier(m.Id, m.Model)).ToArray();
            return new PublicModelPage(visible, page.NextCursor is not null);
        });
    }

    public static async Task<CodexProvider> ConnectAsync(
        CodexOptions? options = null, ILogger? logger = null, CancellationToken cancellationToken = default)
    {
        options ??= new CodexOptions();
        options.Validate();
        logger ??= NullLogger.Instance;
        var client = await CodexJsonRpcClient.ConnectAsync(options, logger, cancellationToken).ConfigureAwait(false);
        return new(client, options, logger);
    }

    public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(
        bool includeHidden = false, CancellationToken cancellationToken = default) =>
        models.ListModelsAsync(includeHidden, cancellationToken);

    public Task<QuotaSnapshot> ReadQuotaAsync(CancellationToken cancellationToken = default) =>
        quota.ReadQuotaAsync(cancellationToken);

    public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        return execution.ExecuteAsync(request, cancellationToken);
    }

    public async Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await models.ReadPageAsync(1, null, false, cancellationToken).ConfigureAwait(false);
            return new(ProviderHealthStatus.Healthy);
        }
        catch (CodexProtocolException error)
        {
            return new(ProviderHealthStatus.Unavailable, error.Kind.ToString());
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0)
            quota.Dispose();
        await client.DisposeAsync().ConfigureAwait(false);
    }
}
