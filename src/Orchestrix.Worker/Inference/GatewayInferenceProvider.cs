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
using Orchestrix.Providers.OpenAICompatible;
using Orchestrix.Worker.Transport;

namespace Orchestrix.Worker.Inference;

internal sealed class GatewayInferenceProvider : IProviderCapabilitySource, IPolicyBoundExecution, IMonetaryBoundExecution, IProviderHealthCheck, IQuotaDiscovery
{
    internal sealed record Credential(string Endpoint, string CertificateSha256, string Provider, string Token);
    internal sealed record Invocation(int Version, string Qualification, string Provider, string Model, string Recipient,
        string Funding, string PriceVersion, string Currency, decimal MaximumUsd, ScheduledProviderScope Scope,
        DateTimeOffset Deadline, int MaximumInputTokens, int MaximumOutputTokens, int MaximumOutputBytes, string Input);
    internal sealed record Receipt(int Version, Guid Dispatch, string RequestSha256, string Model, string Funding,
        string PriceVersion, string Currency, decimal ActualUsd, string Text, int InputTokens, int CachedInputTokens, int? CacheWriteInputTokens,
        int OutputTokens, int? ReasoningOutputTokens, decimal? AdditionalUsageCredits = null);

    private readonly QualifiedGateway gateway;
    private readonly Func<HttpMessageHandler> transport;
    internal ProviderEpochCredentials? EpochCredentials { get; init; }
    private readonly Func<string?> credential;
    private readonly Func<Uri, HttpMessageHandler> nativeTransport;
    public ProviderCapabilities Capabilities { get; }

    internal GatewayInferenceProvider(QualifiedGateway gateway, ProviderCapabilities capabilities,
        Func<HttpMessageHandler>? fixtureTransport = null, Func<string?>? fixtureCredential = null,
        Func<Uri, HttpMessageHandler>? nativeTransport = null)
    {
        this.gateway = gateway;
        Capabilities = capabilities;
        transport = fixtureTransport ?? (gateway.RequiresHybrid
            ? () => HybridCurlTransport.RequireConfigured().Handler(PermitsIssuerRequest,
                gateway.Evidence.TlsRootDer, gateway.Evidence.CertificateSha256)
            : CreateTransport);
        this.nativeTransport = nativeTransport ?? (gateway.RequiresHybrid
            ? endpoint => HybridCurlTransport.RequireConfigured().Handler(uri => uri == endpoint)
            : endpoint => NativeInferenceRoute.Transport(endpoint, gateway.TlsProtocols));
        credential = fixtureCredential ?? (() => Environment.GetEnvironmentVariable(gateway.CredentialVariable));
    }

    internal static bool ValidToken(string? value) => value is { Length: > 0 and <= 4096 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '~' or '+' or '/' or '=');

    private bool PermitsIssuerRequest(Uri uri)
    {
        if (!gateway.Current) return false;
        if (uri == gateway.Endpoint) return true;
        var prefix = gateway.Endpoint.AbsolutePath + "/";
        return gateway.Evidence.Native is not null && uri.Authority == gateway.Endpoint.Authority &&
            uri.Query.Length == 0 && uri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(uri.AbsolutePath[prefix.Length..], "D", out var dispatch) && dispatch != Guid.Empty;
    }

    public Task<QuotaSnapshot> ReadQuotaAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(gateway.Quota?.Snapshot ?? throw new InvalidOperationException("Current entitlement evidence is unavailable."));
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
            || requirements.Enforcement is not { Sandbox: null, RequireToolActivityTelemetry: false }
            || requirements.Enforcement.RequireStructuredOutput && gateway.Evidence.Native?.OutputSchema == null
            || tier != null || !ValidLimit(scope, limit, now, duration))
            return Failure(ExecutionStatus.PolicyUnavailable);

        var deadline = now + duration;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(duration);
        try
        {
            budget.Token.ThrowIfCancellationRequested();
            using var epochLease = EpochCredentials?.HoldInvocation();
            budget.Token.ThrowIfCancellationRequested();
            string? raw;
            try { raw = EpochCredentials is {} custody ? custody.Read(gateway.Route.ProviderId,gateway.Route.Model,gateway.CredentialVariable) : credential(); }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or DecoderFallbackException)
            { return Failure(ExecutionStatus.AuthenticationUnavailable); }
            if (raw is not { Length: > 0 and <= 8192 }
                || JsonSerializer.Deserialize<Credential>(raw, QualifiedGateway.Json) is not { } auth
                || auth.Endpoint != gateway.Endpoint.AbsoluteUri || auth.CertificateSha256 != gateway.Evidence.CertificateSha256
                || auth.Provider != gateway.Route.ProviderId || !ValidToken(auth.Token))
                return Failure(ExecutionStatus.AuthenticationUnavailable);
            if (gateway.Evidence.Native != null)
                return await NativeInstrumentExecution.SendAsync(gateway, request, limit!, deadline, auth.Token,
                    transport, nativeTransport, budget.Token);
            var argument = new Invocation(gateway.Evidence.Version, gateway.EvidenceDigest, gateway.Route.ProviderId, gateway.Route.Model, gateway.Recipient,
                gateway.Evidence.Funding, gateway.PriceVersion, "USD", limit?.Authorisation.Maximum.Amount ?? 0, scope,
                deadline, gateway.InputTokens, gateway.OutputTokens, gateway.OutputBytes, request.Prompt);
            byte[] input = gateway.NativeChat
                ? JsonSerializer.SerializeToUtf8Bytes(new { model = argument.Model, n = 1, stream = false,
                    max_tokens = argument.MaximumOutputTokens, messages = new[] { new { role = "user", content = argument.Input } } })
                : JsonSerializer.SerializeToUtf8Bytes(argument, QualifiedGateway.Json);
            string fingerprint = Convert.ToHexString(SHA256.HashData(input));
            using var client = new HttpClient(transport()) { Timeout = Timeout.InfiniteTimeSpan };
            using var message = new HttpRequestMessage(HttpMethod.Post, gateway.Endpoint)
            {
                Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact,
                Content = new ByteArrayContent(input)
            };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
            // On macOS, let disposal close the per-request connection after the response.
            // A prompt peer close can interrupt Network.framework before the reply is observed.
            if (!OperatingSystem.IsMacOS())
                message.Headers.ConnectionClose = true;
            message.Content.Headers.ContentType = new("application/json");
            using var response = await gateway.StartQualifiedOperationAsync(request,
                ct => client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct), budget.Token);
            if (response.StatusCode != HttpStatusCode.OK) return Failure(NativeInferenceRoute.Map(response.StatusCode));
            if (response.Content.Headers.ContentType?.MediaType != "application/json"
                || response.Content.Headers.ContentEncoding.Count != 0) return Failure(ExecutionStatus.InvalidOutput);
            int size = 6 * gateway.OutputBytes + 4096;
            if (response.Content.Headers.ContentLength > size) return Failure(ExecutionStatus.InvalidOutput);
            await using var stream = await response.Content.ReadAsStreamAsync(budget.Token);
            byte[] body = new byte[size + 1];
            int count = await stream.ReadAtLeastAsync(body, body.Length, throwOnEndOfStream: false, cancellationToken: budget.Token);
            if (count > size) return Failure(ExecutionStatus.InvalidOutput);
            if (gateway.NativeChat)
            {
                using var reply = JsonDocument.Parse(body.AsMemory(0, count), new() { AllowDuplicateProperties = false, MaxDepth = 16 });
                var root = reply.RootElement;
                if (!root.TryGetProperty("model", out var model) || model.GetString() != argument.Model ||
                    !root.TryGetProperty("object", out var kind) || kind.GetString() != "chat.completion")
                    return Failure(ExecutionStatus.InvalidOutput);
                var (text, usage) = LoopbackChatProvider.ReadCompletion(root);
                var ok = text != null && usage is { InputTokens: > 0, OutputTokens: > 0 }
                    && usage.InputTokens <= gateway.InputTokens && usage.OutputTokens <= gateway.OutputTokens
                    && Encoding.UTF8.GetByteCount(text) <= gateway.OutputBytes;
                return new ExecutionResult(ok ? ExecutionStatus.Succeeded : ExecutionStatus.InvalidOutput, null,
                    ok ? text : null, usage, Stopwatch.GetElapsedTime(start), null) { LocalComputeSlotsUsed = 1 };
            }
            var result = JsonSerializer.Deserialize<Receipt>(body.AsSpan(0, count), QualifiedGateway.Json);
            if (result is null || result.Version != argument.Version || result.Dispatch != scope.Dispatch || result.RequestSha256 != fingerprint
                || result.Model != argument.Model || result.Funding != argument.Funding || result.Currency != "USD"
                || result.PriceVersion != argument.PriceVersion || result.ActualUsd < 0 || decimal.Round(result.ActualUsd, 6) != result.ActualUsd
                || limit is null && result.ActualUsd != 0 || (gateway.Funding == ExecutionFunding.Subscription
                    ? result.AdditionalUsageCredits is null or < 0 : result.AdditionalUsageCredits != null)) return Failure(ExecutionStatus.InvalidOutput);
            var actual = limit is null ? null : new MonetaryChargeReceipt(scope.Dispatch, gateway.Funding, gateway.PriceVersion, new(result.ActualUsd, "USD"));
            var metered = result.InputTokens >= 0 && result.OutputTokens >= 0 && result.CachedInputTokens >= 0
                && result.CachedInputTokens <= result.InputTokens && result.CacheWriteInputTokens is not < 0
                && !(result.CacheWriteInputTokens > result.InputTokens) && result.ReasoningOutputTokens is not < 0
                && !(result.ReasoningOutputTokens > result.OutputTokens);
            var valid = metered && result.InputTokens is >= 1 && result.InputTokens <= gateway.InputTokens
                && result.OutputTokens is >= 1 && result.OutputTokens <= gateway.OutputTokens && !string.IsNullOrWhiteSpace(result.Text)
                && Encoding.UTF8.GetByteCount(result.Text) <= gateway.OutputBytes && result.ActualUsd <= argument.MaximumUsd
                && result.AdditionalUsageCredits is null or 0;
            return new(valid ? ExecutionStatus.Succeeded : ExecutionStatus.InvalidOutput, null, valid ? result.Text : null,
                metered ? new(result.InputTokens, result.CachedInputTokens, result.CacheWriteInputTokens, result.OutputTokens, result.ReasoningOutputTokens) : null,
                Stopwatch.GetElapsedTime(start), null)
            { ChargeReceipt = actual, AdditionalUsageCreditsConsumed = result.AdditionalUsageCredits, LocalComputeSlotsUsed = gateway.Funding == ExecutionFunding.Local ? 1 : null };
        }
        catch (ModelQualificationUnavailableException) { return Failure(ExecutionStatus.PolicyUnavailable); }
        catch (OperationCanceledException) { return Failure(token.IsCancellationRequested ? ExecutionStatus.Cancelled : ExecutionStatus.TimedOut); }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or InvalidOperationException or CryptographicException)
        {
            if (e is HttpRequestException or IOException)
            {
                Orchestrix.Core.Observability.EngineTrace.TransportFailed();
                return Failure(ExecutionStatus.InvalidOutput) with
                    { UnavailableAdapter = Orchestrix.Core.Observability.GovernanceAdapter.Network };
            }
            return Failure(ExecutionStatus.InvalidOutput);
        }
    }

    private static bool ScopeText(string? value) => value is { Length: > 0 and <= 256 } && !value.Any(char.IsControl);

    private bool ValidLimit(ScheduledProviderScope scope, MonetaryInvocationLimit? limit, DateTimeOffset now, TimeSpan duration)
    {
        if (gateway.Funding == ExecutionFunding.Local) return limit is null;
        if (gateway.Funding == ExecutionFunding.Subscription)
            return limit is null && gateway.Quota is { Snapshot: { OrdinaryUsageAllowed: true,
                RateLimits: { SpendControlReached: false, Primary.UsedPercent: <= 95 } } }
                && now + duration <= gateway.StatusExpiresAt;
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
        bool drainTlsRecords = UsesMacNetworkFramework();
        var chain = new X509ChainPolicy
        {
            DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.Offline,
            ApplicationPolicy = { new Oid("1.3.6.1.5.5.7.3.1") }
        };
        if (gateway.Evidence.TlsRootDer is { } root)
        {
            chain.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.CustomTrustStore.Add(X509CertificateLoader.LoadCertificate(root));
        }
        return new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false, Credentials = null,
            AutomaticDecompression = DecompressionMethods.None, MaxResponseHeadersLength = 16,
            ActivityHeadersPropagator = null, MaxResponseDrainSize = 0,
            SslOptions = new()
            {
                EnabledSslProtocols = gateway.TlsProtocols,
                CertificateChainPolicy = chain,
                RemoteCertificateValidationCallback = (_, cert, _, errors) => ValidPeer(cert, errors, gateway.Evidence.CertificateSha256)
            },
            ConnectCallback = async (context, ct) =>
            {
                if (Interlocked.Increment(ref connections) != 1 || context.DnsEndPoint.Host != gateway.Endpoint.IdnHost
                    || context.DnsEndPoint.Port != gateway.Endpoint.Port) throw new IOException("Gateway connection rejected.");
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(context.DnsEndPoint, ct);
                    return drainTlsRecords ? new PendingTlsRecordsStream(socket) : new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        };
    }

    private static bool UsesMacNetworkFramework()
    {
        if (!OperatingSystem.IsMacOS()) return false;
        if (AppContext.TryGetSwitch("System.Net.Security.UseNetworkFramework", out bool enabled)) return enabled;
        var value = Environment.GetEnvironmentVariable("DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK");
        return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class PendingTlsRecordsStream(Socket socket) : NetworkStream(socket, ownsSocket: true)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int count = await base.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            // .NET 10 cancels Network.framework on TCP EOF, even with TLS records awaiting decryption.
            // Let the TLS close alert or HTTP framing complete the response. If neither establishes
            // completeness, the request deadline fails the read and disposal cancels the TLS pump.
            if (count == 0 && !buffer.IsEmpty)
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return count;
        }
    }

    internal static bool ValidPeer(X509Certificate? cert, SslPolicyErrors errors, string pin) =>
        errors == SslPolicyErrors.None && cert != null
        && CryptographicOperations.FixedTimeEquals(cert.GetCertHash(HashAlgorithmName.SHA256), Convert.FromHexString(pin));
}
