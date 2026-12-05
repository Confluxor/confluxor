using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Orchestrix.Core;

namespace Orchestrix.Worker.Inference;

internal sealed class GatewayInferenceProvider : IProviderCapabilitySource, IPolicyBoundExecution, IMonetaryBoundExecution, IProviderHealthCheck
{
    internal sealed record Credential(string Endpoint, string CertificateSha256, string Provider, string Token);
    internal sealed record Invocation(int Version, string Qualification, string Provider, string Model, string Recipient,
        string Funding, string PriceVersion, string Currency, decimal MaximumUsd, ScheduledProviderScope Scope,
        DateTimeOffset Deadline, int MaximumInputTokens, int MaximumOutputTokens, int MaximumOutputBytes, string Input);
    internal sealed record Receipt(int Version, Guid Dispatch, string RequestSha256, string Model, string Funding,
        string PriceVersion, string Currency, decimal ActualUsd, string Text, int InputTokens, int CachedInputTokens, int? CacheWriteInputTokens,
        int OutputTokens, int? ReasoningOutputTokens);

    private readonly QualifiedGateway gateway;
    private readonly Func<HttpMessageHandler> transport;
    private readonly Func<string?> credential;
    public ProviderCapabilities Capabilities { get; }

    internal GatewayInferenceProvider(QualifiedGateway gateway, ProviderCapabilities capabilities,
        Func<HttpMessageHandler>? fixtureTransport = null, Func<string?>? fixtureCredential = null)
    {
        this.gateway = gateway;
        Capabilities = capabilities;
        transport = fixtureTransport ?? CreateTransport;
        credential = fixtureCredential ?? (() => Environment.GetEnvironmentVariable(gateway.CredentialVariable));
    }

    public Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // An independently observed status with its original time, never a discovery HTTP call.
        var fresh = gateway.Current && gateway.Clock.GetUtcNow() < gateway.StatusExpiresAt;
        return Task.FromResult(new ProviderHealth(fresh ? ProviderHealthStatus.Healthy : ProviderHealthStatus.Unavailable));
    }

    public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken token = default) =>
        SendAsync(request, new(ExecutionMode.PureInference), null, null, token);

    public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, TaskExecutionRequirements requirements,
        ServiceTier? tier, CancellationToken token = default) => SendAsync(request, requirements, tier, null, token);

    public Task<ExecutionResult> ExecuteWithMonetaryLimitAsync(ExecutionRequest request, TaskExecutionRequirements requirements,
        ServiceTier? tier, MonetaryInvocationLimit limit, CancellationToken token) => SendAsync(request, requirements, tier, limit, token);

    private async Task<ExecutionResult> SendAsync(ExecutionRequest request, TaskExecutionRequirements requirements,
        ServiceTier? tier, MonetaryInvocationLimit? limit, CancellationToken token)
    {
        var start = Stopwatch.GetTimestamp();
        ExecutionResult Failure(ExecutionStatus status) => new(status, null, null, null, Stopwatch.GetElapsedTime(start), null);
        var now = gateway.Clock.GetUtcNow();
        if (!gateway.Current || now >= gateway.StatusExpiresAt || request.ScheduledScope is not { } scope || scope.Dispatch == Guid.Empty
            || scope.Workspace == Guid.Empty || scope.Member == Guid.Empty || scope.WorkId == Guid.Empty
            || !ScopeText(scope.Task) || !ScopeText(scope.Revision)
            || request.Mode != ExecutionMode.PureInference || request.Model != gateway.Route.Model
            || request.WorkingDirectory != null || request.Sandbox != null || request.ReasoningEffort != null
            || request.Timeout is not { } duration || duration <= TimeSpan.Zero || duration > TimeSpan.FromSeconds(30)
            || request.AuthorityExpiresAt is not { } grantExpiry || now + duration > grantExpiry || now + duration > gateway.ExpiresAt
            || string.IsNullOrWhiteSpace(request.Prompt) || request.Prompt.Length > gateway.InputBytes
            || Encoding.UTF8.GetByteCount(request.Prompt) > gateway.InputBytes || requirements.Mode != ExecutionMode.PureInference
            || requirements.RequiredAccess is not { Access: ExecutionAccess.None, WorkspaceRoot: null,
                ReadPaths.Length: 0, WritePaths.Length: 0, McpServers.Length: 0, McpTools.Length: 0 }
            || requirements.Enforcement is not { Sandbox: null, RequireStructuredOutput: false, RequireToolActivityTelemetry: false }
            || tier != null || !ValidLimit(scope, limit, now, duration))
            return Failure(ExecutionStatus.PolicyUnavailable);

        var deadline = now + duration;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(duration);
        try
        {
            budget.Token.ThrowIfCancellationRequested();
            var raw = credential();
            if (raw is not { Length: > 0 and <= 8192 }
                || JsonSerializer.Deserialize<Credential>(raw, QualifiedGateway.Json) is not { } auth
                || auth.Endpoint != gateway.Endpoint.AbsoluteUri || auth.CertificateSha256 != gateway.Evidence.CertificateSha256
                || auth.Provider != gateway.Route.ProviderId || auth.Token is not { Length: > 0 and <= 4096 }
                || !auth.Token.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '~' or '+' or '/' or '='))
                return Failure(ExecutionStatus.AuthenticationUnavailable);
            var argument = new Invocation(1, gateway.EvidenceDigest, gateway.Route.ProviderId, gateway.Route.Model, gateway.Recipient,
                gateway.Evidence.Funding, gateway.PriceVersion, "USD", limit?.Authorisation.Maximum.Amount ?? 0, scope,
                deadline, gateway.InputTokens, gateway.OutputTokens, gateway.OutputBytes, request.Prompt);
            byte[] input = JsonSerializer.SerializeToUtf8Bytes(argument, QualifiedGateway.Json);
            string fingerprint = Convert.ToHexString(SHA256.HashData(input));
            using var client = new HttpClient(transport()) { Timeout = Timeout.InfiniteTimeSpan };
            using var message = new HttpRequestMessage(HttpMethod.Post, gateway.Endpoint)
            {
                Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact,
                Content = new ByteArrayContent(input)
            };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
            message.Headers.ConnectionClose = true;
            message.Content.Headers.ContentType = new("application/json");
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, budget.Token);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "application/json"
                || response.Content.Headers.ContentEncoding.Count != 0) return Failure(ExecutionStatus.InvalidOutput);
            int size = 6 * gateway.OutputBytes + 4096;
            if (response.Content.Headers.ContentLength > size) return Failure(ExecutionStatus.InvalidOutput);
            await using var stream = await response.Content.ReadAsStreamAsync(budget.Token);
            byte[] body = new byte[size + 1];
            int count = await stream.ReadAtLeastAsync(body, body.Length, throwOnEndOfStream: false, cancellationToken: budget.Token);
            if (count > size) return Failure(ExecutionStatus.InvalidOutput);
            var result = JsonSerializer.Deserialize<Receipt>(body.AsSpan(0, count), QualifiedGateway.Json);
            if (result is null || result.Version != 1 || result.Dispatch != scope.Dispatch || result.RequestSha256 != fingerprint
                || result.Model != argument.Model || result.Funding != argument.Funding || result.Currency != "USD"
                || result.PriceVersion != argument.PriceVersion || result.ActualUsd < 0 || decimal.Round(result.ActualUsd, 6) != result.ActualUsd
                || limit is null && result.ActualUsd != 0) return Failure(ExecutionStatus.InvalidOutput);
            var actual = limit is null ? null : new MonetaryChargeReceipt(scope.Dispatch, gateway.Funding, gateway.PriceVersion, new(result.ActualUsd, "USD"));
            var metered = result.InputTokens >= 0 && result.OutputTokens >= 0 && result.CachedInputTokens >= 0
                && result.CachedInputTokens <= result.InputTokens && result.CacheWriteInputTokens is not < 0
                && !(result.CacheWriteInputTokens > result.InputTokens) && result.ReasoningOutputTokens is not < 0
                && !(result.ReasoningOutputTokens > result.OutputTokens);
            var valid = metered && result.InputTokens is >= 1 && result.InputTokens <= gateway.InputTokens
                && result.OutputTokens is >= 1 && result.OutputTokens <= gateway.OutputTokens && !string.IsNullOrWhiteSpace(result.Text)
                && Encoding.UTF8.GetByteCount(result.Text) <= gateway.OutputBytes && result.ActualUsd <= argument.MaximumUsd;
            return new(valid ? ExecutionStatus.Succeeded : ExecutionStatus.InvalidOutput, null, valid ? result.Text : null,
                metered ? new(result.InputTokens, result.CachedInputTokens, result.CacheWriteInputTokens, result.OutputTokens, result.ReasoningOutputTokens) : null,
                Stopwatch.GetElapsedTime(start), null)
            { ChargeReceipt = actual, LocalComputeSlotsUsed = gateway.Funding == ExecutionFunding.Local ? 1 : null };
        }
        catch (OperationCanceledException) { return Failure(token.IsCancellationRequested ? ExecutionStatus.Cancelled : ExecutionStatus.TimedOut); }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or InvalidOperationException)
        { return Failure(ExecutionStatus.InvalidOutput); }
    }

    private static bool ScopeText(string? value) => value is { Length: > 0 and <= 256 } && !value.Any(char.IsControl);

    private bool ValidLimit(ScheduledProviderScope scope, MonetaryInvocationLimit? limit, DateTimeOffset now, TimeSpan duration)
    {
        if (gateway.Funding == ExecutionFunding.Local) return limit is null;
        return limit is { Authorisation: { } grant } && limit.Dispatch == scope.Dispatch && limit.EvidenceDigest == gateway.EvidenceDigest
            && grant.Route == gateway.Route && grant.Funding == gateway.Funding && grant.WorkId == scope.WorkId
            && grant.Workspace == scope.Workspace && grant.Member == scope.Member && grant.Task == scope.Task && grant.Revision == scope.Revision
            && grant.PriceVersion == gateway.PriceVersion && grant.ValidFrom <= now && grant.ExpiresAt >= now + duration
            && grant.Maximum is { CurrencyCode: "USD", Amount: > 0 } && grant.Maximum.Amount <= gateway.MaximumUsd
            && (gateway.Funding != ExecutionFunding.PrepaidMonetaryCredit || gateway.PrepaidBalance?.Amount >= grant.Maximum.Amount);
    }

    internal SocketsHttpHandler CreateTransport()
    {
        int connections = 0;
        return new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false, Credentials = null,
            AutomaticDecompression = DecompressionMethods.None, MaxResponseHeadersLength = 16,
            ActivityHeadersPropagator = null, MaxResponseDrainSize = 0,
            SslOptions = new()
            {
                CertificateChainPolicy = new()
                {
                    DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.Offline,
                    ApplicationPolicy = { new Oid("1.3.6.1.5.5.7.3.1") }
                },
                RemoteCertificateValidationCallback = (_, cert, _, errors) => ValidPeer(cert, errors, gateway.Evidence.CertificateSha256)
            },
            ConnectCallback = async (context, ct) =>
            {
                if (Interlocked.Increment(ref connections) != 1 || context.DnsEndPoint.Host != gateway.Endpoint.IdnHost
                    || context.DnsEndPoint.Port != gateway.Endpoint.Port) throw new IOException("Gateway connection rejected.");
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                try { await socket.ConnectAsync(context.DnsEndPoint, ct); return new NetworkStream(socket, ownsSocket: true); }
                catch { socket.Dispose(); throw; }
            }
        };
    }

    internal static bool ValidPeer(X509Certificate? cert, SslPolicyErrors errors, string pin) =>
        errors == SslPolicyErrors.None && cert != null
        && CryptographicOperations.FixedTimeEquals(cert.GetCertHash(HashAlgorithmName.SHA256), Convert.FromHexString(pin));
}
