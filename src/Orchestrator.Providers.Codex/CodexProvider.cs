using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Orchestrator.Core;

namespace Orchestrator.Providers.Codex;

public sealed class CodexProvider : IModelCatalogue, IQuotaDiscovery, IAgentExecution, IProviderHealthCheck, IAsyncDisposable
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

    public ProviderCapabilities Capabilities { get; } = new(
        SupportsModelCatalogue: true, SupportsSubscriptionQuota: true,
        SupportsAgentExecution: true, SupportsWorkspaceWrite: true);

    /// <summary>The latest full read or merged update on this connection, when available.</summary>
    public QuotaSnapshot? LatestQuota => quota.Latest;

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
