using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Providers.OpenAICompatible;
using Confluxor.Worker.Transport;

namespace Confluxor.Worker.Inference;

internal sealed class GatewayInferenceProvider : IProviderCapabilitySource, IPolicyBoundExecution, IMonetaryBoundExecution, IProviderHealthCheck, IQuotaDiscovery
{
    internal sealed record Credential(string Endpoint, string CertificateSha256, string Provider, string Token);
    internal sealed record Invocation(int Version, string Qualification, string Provider, string Model, string Recipient,
        string Funding, string PriceVersion, string Currency, decimal MaximumUsd, ScheduledProviderScope Scope,
        DateTimeOffset Deadline, int? MaximumInputTokens, int MaximumOutputTokens, int MaximumOutputBytes, string Input)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? EffectiveInputUpperBound { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SubscriptionInputLimits? LocalSubscriptionInputLimits { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? UpstreamRequestSha256 { get; init; }
    }
    internal sealed record Receipt(int Version, Guid Dispatch, string RequestSha256, string Model, string Funding,
        string PriceVersion, string Currency, decimal ActualUsd, string Text, int InputTokens, int CachedInputTokens, int? CacheWriteInputTokens,
        int OutputTokens, int? ReasoningOutputTokens, decimal? AdditionalUsageCredits = null);

    private readonly QualifiedGateway gateway;
    private readonly Func<HttpMessageHandler> transport;
    private readonly Func<Guid, HttpMessageHandler> reconciliationTransport;
    internal ProviderEpochCredentials? EpochCredentials { get; init; }
    internal NativeOutcomeJournal? OutcomeJournal { get; init; }
    internal DedicatedMeteredOutcomeJournal? MeteredOutcomeJournal { get; init; }
    internal ExclusiveProviderDispatch? ExclusiveDispatch { get; init; }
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
            ? () => HybridCurlTransport.RequireConfigured().Handler(PermitsIssuerInvocation,
                gateway.Evidence.TlsRootDer, gateway.Evidence.CertificateSha256, maximumRequest: gateway.MaximumHybridRequestBytes)
            : () => CreateTransport());
        reconciliationTransport = dispatch => fixtureTransport is not null ? fixtureTransport() :
            gateway.RequiresHybrid
                ? HybridCurlTransport.RequireConfigured().Handler(uri => PermitsIssuerReconciliation(uri, dispatch),
                    gateway.Evidence.TlsRootDer, gateway.Evidence.CertificateSha256)
                : CreateTransport(() => gateway.ReconciliationCurrent);
        this.nativeTransport = nativeTransport ?? (gateway.RequiresHybrid
            ? endpoint => HybridCurlTransport.RequireConfigured().Handler(uri => uri == endpoint)
            : endpoint => NativeInferenceRoute.Transport(endpoint, gateway.TlsProtocols));
        credential = fixtureCredential ?? (() => Environment.GetEnvironmentVariable(gateway.CredentialVariable));
    }

    internal static bool ValidToken(string? value) => value is { Length: > 0 and <= 4096 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '~' or '+' or '/' or '=');

    internal bool PermitsIssuerInvocation(Uri uri) =>
        gateway.ModelQualificationCurrent && uri.AbsoluteUri == gateway.Endpoint.AbsoluteUri;

    internal bool PermitsIssuerReconciliation(Uri uri, Guid dispatch) =>
        gateway.ReconciliationCurrent && gateway.Evidence.Native is not null && dispatch != Guid.Empty &&
        uri.AbsoluteUri == NativeInstrumentExecution.FinalChargeUri(gateway.Endpoint, dispatch).AbsoluteUri;

    public Task<QuotaSnapshot> ReadQuotaAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(gateway.Quota?.Snapshot ?? throw new InvalidOperationException("Current entitlement evidence is unavailable."));
    }

    public Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // An independently observed status with its original time, never a discovery HTTP call.
        var now = gateway.Clock.GetUtcNow();
        var fresh = gateway.Current && now < gateway.StatusExpiresAt && gateway.HasPreventiveLimits(now);
        return Task.FromResult(new ProviderHealth(fresh ? ProviderHealthStatus.Healthy : ProviderHealthStatus.Unavailable));
    }

    public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken token = default) =>
        SendAsync(request, new(ExecutionMode.PureInference), null, null, token);

    public Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, TaskExecutionRequirements requirements,
        ServiceTier? tier, CancellationToken token = default) => SendAsync(request, requirements, tier, null, token);

    public Task<ExecutionResult> ExecuteWithMonetaryLimitAsync(ExecutionRequest request, TaskExecutionRequirements requirements,
        ServiceTier? tier, MonetaryInvocationLimit limit, CancellationToken token) => SendAsync(request, requirements, tier, limit, token);

    internal ISubscriptionInputLimitConfiguration? InputLimits { get; init; }
    internal Guid Deployment { get; init; }

    private async Task<ExecutionResult> SendAsync(ExecutionRequest request, TaskExecutionRequirements requirements,
        ServiceTier? tier, MonetaryInvocationLimit? limit, CancellationToken token)
    {
        var start = Stopwatch.GetTimestamp();
        ExecutionResult Failure(ExecutionStatus status) => new(status, null, null, null, Stopwatch.GetElapsedTime(start), null);
        var now = gateway.Clock.GetUtcNow();
        var duration = request.LimitExecutionDuration(now, request.Timeout ?? TimeSpan.Zero);
        if (!gateway.Current || now >= gateway.StatusExpiresAt ||
            request.ScheduledScope is not { } scope || scope.Dispatch == Guid.Empty
            || scope.Workspace == Guid.Empty || scope.Member == Guid.Empty || scope.WorkId == Guid.Empty
            || !ScopeText(scope.Task) || !ScopeText(scope.Revision)
            || request.Mode != ExecutionMode.PureInference || request.Model != gateway.Route.Model
            || request.WorkingDirectory != null || request.Sandbox != null || request.ReasoningEffort != null
            || request.Timeout is not { } configuredDuration || configuredDuration > gateway.ProviderDuration || duration <= TimeSpan.Zero
            || request.AuthorityExpiresAt is not { } grantExpiry || now + duration > grantExpiry || now + duration > gateway.ExpiresAt
            || string.IsNullOrWhiteSpace(request.Prompt) || gateway.LocalSubscriptionLimits is null &&
                (request.Prompt.Length > gateway.InputBytes || Encoding.UTF8.GetByteCount(request.Prompt) > gateway.InputBytes)
            || requirements.Mode != ExecutionMode.PureInference
            || requirements.RequiredAccess is not { Access: ExecutionAccess.None, WorkspaceRoot: null,
                ReadPaths.Length: 0, WritePaths.Length: 0, McpServers.Length: 0, McpTools.Length: 0 }
            || requirements.Enforcement is not { Sandbox: null, RequireToolActivityTelemetry: false }
            || requirements.Enforcement.RequireStructuredOutput && gateway.Evidence.Native?.OutputSchema == null
            || tier != null || !ValidLimit(scope, limit, now, duration))
            return Failure(ExecutionStatus.PolicyUnavailable);

        var deadline = now + duration;
        int? effectiveInput = null;
        byte[]? subscriptionPayload = null;
        SubscriptionInputDispatchCheck? subscriptionCheck = null;
        SubscriptionInputLimits? localLimits = null;
        if (gateway.LocalSubscriptionLimits is { } baseline)
        {
            SubscriptionInputLimits limits;
            try
            {
                limits = InputLimits is not null && Deployment != Guid.Empty
                    ? await InputLimits.ResolveSubscriptionInputLimitsAsync(Deployment, scope.Workspace,
                        gateway.Route.ProviderId, baseline, token)
                    : baseline;
            }
            catch (Confluxor.Persistence.PostgreSql.PostgreSqlPersistenceException) { return Failure(ExecutionStatus.PolicyUnavailable); }
            limits = gateway.PersonalBuildBudget is not null ? baseline.Tighten(limits) : limits.ForLegacyRoute();
            if (request.WorkspaceSubscriptionInputLimits is { } workspace)
            {
                // The Build plan has sealed the effective installation and workspace intersection.
                if (gateway.PersonalBuildBudget is not null && limits.Tighten(workspace) != workspace)
                    return Failure(ExecutionStatus.PolicyUnavailable);
                limits = limits.Tighten(workspace);
            }
            if (gateway.Evidence.SubscriptionInputLimits is not null) localLimits = limits;
            subscriptionPayload = ProviderPreventiveLimits.LocalSubscriptionPayload(gateway.Route.Model, request.Prompt, limits, out var words, personalBuild: gateway.PersonalBuildBudget is not null);
            if (subscriptionPayload is not null)
                subscriptionCheck = new(gateway.Route.ProviderId, baseline, words, subscriptionPayload.Length, Deployment)
                    { PersonalBuild = gateway.PersonalBuildBudget is not null, PromptSha256 = DedicatedProviderSender.PromptDigest(request.Prompt) };
            if (gateway.LegacySubscriptionBound is { } legacy)
                effectiveInput = ProviderPreventiveLimits.SubscriptionInput(legacy,
                    gateway.Evidence.ModelRevision, request.Prompt, gateway.InputTokens, deadline);
            if (subscriptionPayload is null || gateway.Evidence.SubscriptionInputLimits is null && effectiveInput is null ||
                ExclusiveDispatch is null && gateway.Evidence.DedicatedSubscription is null || gateway.OutputTokens > gateway.SubscriptionOutputTokenCeiling)
                return Failure(ExecutionStatus.PolicyUnavailable);
        }
        if (gateway.RequiresBedrockExposureBound && gateway.Evidence.Native?.LocalInputAccounting is null &&
            ((gateway.Evidence.DedicatedMetered is null ? ExclusiveDispatch is null : MeteredOutcomeJournal is null) ||
                ProviderPreventiveLimits.BedrockExposure(gateway.Evidence.BedrockPricing,
                gateway.Evidence.Native!, gateway.PriceVersion, gateway.InputTokens, gateway.OutputTokens,
                limit!.Authorisation.Maximum.Amount, deadline) is null))
            return Failure(ExecutionStatus.PolicyUnavailable);

        DedicatedProviderSender.Permit? dedicatedPermit = null;
        if (gateway.Evidence.DedicatedSubscription is { } sender)
        {
            if (subscriptionPayload is null || subscriptionCheck is null || localLimits is null ||
                request.DurableProviderDispatch is not { } binding ||
                !DedicatedSubscriptionHandoff.MatchesBinding(binding, scope, gateway))
                return Failure(ExecutionStatus.PolicyUnavailable);
            dedicatedPermit = new(1, "exclusive-provider-send-v1", scope, sender.ConfigurationSha256,
                gateway.DedicatedSubscriptionRoute.Endpoint.AbsoluteUri, gateway.Route.Model, request.Prompt,
                DedicatedProviderSender.Digest(subscriptionPayload), gateway.InputTokens, gateway.OutputTokens,
                gateway.PriceVersion, 0, now, deadline, binding) { WorkspaceSubscriptionInputLimits = localLimits };
            subscriptionCheck = subscriptionCheck with { CommittedDispatch = binding };
        }

        var meteredPermit = gateway.Evidence.DedicatedMetered is null ? null :
            await DedicatedMeteredHandoff.CreatePermitAsync(gateway, request, limit!, now, deadline, token);
        if (gateway.Evidence.DedicatedMetered is not null && (meteredPermit is null || MeteredOutcomeJournal is null ||
            deadline > gateway.StatusExpiresAt))
            return Failure(ExecutionStatus.PolicyUnavailable);

        var remaining = deadline - gateway.Clock.GetUtcNow();
        if (remaining <= TimeSpan.Zero) return Failure(ExecutionStatus.TimedOut);
        using var transportDeadline = new CancellationTokenSource(remaining, gateway.Clock);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token, transportDeadline.Token);
        try
        {
            budget.Token.ThrowIfCancellationRequested();
            using var epochLease = EpochCredentials?.HoldInvocation();
            budget.Token.ThrowIfCancellationRequested();
            string? raw;
            try { raw = EpochCredentials is {} custody ? custody.Read(gateway.Route.ProviderId,gateway.Route.Model,gateway.CredentialVariable) : credential(); }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or DecoderFallbackException)
            { return Failure(ExecutionStatus.AuthenticationUnavailable); }
            if (ReadReceiverCredential(gateway, raw) is not { } auth)
                return Failure(ExecutionStatus.AuthenticationUnavailable);
            if (dedicatedPermit is not null)
            {
                // Before the call, the guard's proof must still have enough time to start it. A refusal here sends
                // nothing: the Build pauses with its work kept and asks again when the guard can sign.
                if (gateway.SenderProof is not null && !await gateway.EnsureCatalogueLaunchWindowAsync(budget.Token))
                    return Failure(ExecutionStatus.PolicyUnavailable);
                return await DedicatedSubscriptionHandoff.SendAsync(gateway, request, dedicatedPermit, auth.Token,
                    transport, subscriptionCheck!, budget.Token);
            }
            if (meteredPermit is not null)
                return await SendMeteredAsync(request, meteredPermit, auth.Token, budget.Token);
            if (gateway.Evidence.Native != null)
                return await NativeInstrumentExecution.SendAsync(gateway, request, limit!, deadline, auth.Token,
                    transport, reconciliationTransport, nativeTransport, budget.Token, OutcomeJournal, ExclusiveDispatch);
            var argument = new Invocation(gateway.Evidence.Version, gateway.EvidenceDigest, gateway.Route.ProviderId, gateway.Route.Model, gateway.Recipient,
                gateway.Evidence.Funding, gateway.PriceVersion, "USD", limit?.Authorisation.Maximum.Amount ?? 0, scope,
                deadline, localLimits is null ? gateway.InputTokens : null, gateway.OutputTokens, gateway.OutputBytes, request.Prompt)
            {
                EffectiveInputUpperBound = effectiveInput,
                LocalSubscriptionInputLimits = localLimits,
                UpstreamRequestSha256 = subscriptionPayload is not null
                    ? Convert.ToHexString(SHA256.HashData(subscriptionPayload)) : null
            };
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
            Task<HttpResponseMessage> Send(CancellationToken ct) =>
                client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
            using var response = await gateway.StartQualifiedOperationAsync(request,
                ct => ExclusiveDispatch is not null && gateway.RequiresSubscriptionInputBound
                    ? ExclusiveDispatch.SendAsync(gateway.LegacySubscriptionBound is null ? scope.WorkId : scope.Dispatch,
                        deadline, input, () => gateway.ModelQualificationCurrent, Send, ct)
                    : Send(ct), budget.Token, subscriptionCheck);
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
            var valid = metered && result.InputTokens is >= 1 &&
                (effectiveInput is { } legacyMaximum ? result.InputTokens <= legacyMaximum :
                    subscriptionPayload is not null || result.InputTokens <= gateway.InputTokens)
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
                Confluxor.Core.Observability.EngineTrace.TransportFailed();
                return Failure(dedicatedPermit is null ? ExecutionStatus.InvalidOutput : ExecutionStatus.UnknownProviderOutcome) with
                    { UnavailableAdapter = Confluxor.Core.Observability.GovernanceAdapter.Network };
            }
            return Failure(dedicatedPermit is null ? ExecutionStatus.InvalidOutput : ExecutionStatus.UnknownProviderOutcome);
        }
    }

    private static bool ScopeText(string? value) => value is { Length: > 0 and <= 256 } && !value.Any(char.IsControl);

    private async Task<ExecutionResult> SendMeteredAsync(ExecutionRequest request, DedicatedProviderSender.Permit permit,
        string authorityToken, CancellationToken token)
    {
        var result = await DedicatedMeteredHandoff.SendAsync(gateway, request, permit, authorityToken, transport, token);
        var pending = new ExecutionResult(ExecutionStatus.UnknownProviderOutcome, null, null, result?.Usage, TimeSpan.Zero, null);
        if (result is not { ProviderRequest: { } providerRequest, Usage: { } use } ||
            providerRequest == Guid.Empty || !DedicatedSubscriptionHandoff.ValidUsage(use) ||
            use.InputTokens > (permit.LocalInputUpperBound ?? gateway.InputTokens) || use.OutputTokens > gateway.OutputTokens)
            return pending;

        decimal? localMaximum = permit.LocalInputUpperBound is { } bound
            ? ProviderPreventiveLimits.BedrockExposure(gateway.Evidence.BedrockPricing, gateway.Evidence.Native!,
                permit.PriceVersion, bound, permit.OutputTokens, permit.ReservedUsd, permit.Deadline)
            : null;
        if (permit.LocalInputUpperBound is not null && localMaximum is null)
            return pending;

        var outcome = result.Status == ExecutionStatus.Succeeded && !string.IsNullOrWhiteSpace(result.Text)
            ? ProviderTerminalOutcome.Succeeded : ProviderTerminalOutcome.Failed;
        using var observe = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await MeteredOutcomeJournal!.WriteObservedAsync(permit.DispatchBinding, result.PermitSha256, providerRequest,
            outcome, use, permit.ReservedUsd, observe.Token,
            response: outcome == ProviderTerminalOutcome.Succeeded ? result.Text : null,
            localInputUpperBound: permit.LocalInputUpperBound, localMaximumUsd: localMaximum,
            requestSha256: permit.RequestSha256);
        var terminal = await MeteredOutcomeJournal.LookupAsync(permit.DispatchBinding, observe.Token);
        if (terminal?.Observations.SingleOrDefault(row => row.Resource == new ResourceKey(ResourceKind.MonetarySpend, "USD"))?.Amount
            is not { } debit)
            return pending;

        return pending with
        {
            Status = outcome == ProviderTerminalOutcome.Succeeded ? ExecutionStatus.Succeeded : ExecutionStatus.InvalidOutput,
            FinalResponse = outcome == ProviderTerminalOutcome.Succeeded ? result.Text : null,
            ChargeReceipt = new(permit.Scope.Dispatch, gateway.Funding, gateway.PriceVersion, new(debit, "USD")),
        };
    }

    private bool ValidLimit(ScheduledProviderScope scope, MonetaryInvocationLimit? limit, DateTimeOffset now, TimeSpan duration)
    {
        if (gateway.Funding == ExecutionFunding.Local) return limit is null;
        if (gateway.Funding == ExecutionFunding.Subscription)
            return limit is null && (gateway.UsesPersonalSubscription || gateway.Quota is { Snapshot: { OrdinaryUsageAllowed: true,
                RateLimits: { SpendControlReached: false, Primary.UsedPercent: <= 95 } } })
                && now + duration <= gateway.StatusExpiresAt;
        return limit is { Authorisation: { } grant } && limit.Dispatch == scope.Dispatch && limit.EvidenceDigest == gateway.EvidenceDigest
            && grant.Route == gateway.Route && grant.Funding == gateway.Funding && grant.WorkId == scope.WorkId
            && grant.Workspace == scope.Workspace && grant.Member == scope.Member && grant.Task == scope.Task && grant.Revision == scope.Revision
            && grant.PriceVersion == gateway.PriceVersion && grant.ValidFrom <= now && grant.ExpiresAt >= now + duration
            && grant.Maximum is { CurrencyCode: "USD", Amount: > 0 } && grant.Maximum.Amount <= gateway.MaximumUsd
            && decimal.Round(grant.Maximum.Amount, 6) == grant.Maximum.Amount
            && (gateway.Funding != ExecutionFunding.PrepaidMonetaryCredit || gateway.PrepaidBalance?.Amount >= grant.Maximum.Amount);
    }

    internal static Credential? ReadReceiverCredential(QualifiedGateway gateway, string? raw) =>
        raw is { Length: > 0 and <= 8192 } && JsonSerializer.Deserialize<Credential>(raw, QualifiedGateway.Json) is { } auth &&
        auth.Endpoint == gateway.Endpoint.AbsoluteUri && auth.CertificateSha256 == gateway.CredentialCertificateSha256 &&
        auth.Provider == gateway.Route.ProviderId && ValidToken(auth.Token) ? auth : null;

    internal SocketsHttpHandler CreateTransport(Func<bool>? current = null) => CreatePinnedTransport(gateway, current);

    internal static SocketsHttpHandler CreatePinnedTransport(QualifiedGateway gateway, Func<bool>? current)
    {
        int connections = 0;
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
                if (current?.Invoke() == false || Interlocked.Increment(ref connections) != 1 || context.DnsEndPoint.Host != gateway.Endpoint.IdnHost
                    || context.DnsEndPoint.Port != gateway.Endpoint.Port) throw new IOException("Gateway connection rejected.");
                // The dedicated native endpoint has the TLS name localhost, but its transport cannot resolve or leave loopback.
                return (gateway.Evidence.DedicatedSubscription is not null || gateway.Evidence.DedicatedMetered is not null)
                    && gateway.Endpoint.IdnHost == "localhost"
                    ? await PendingTlsRecordsStream.ConnectAsync(new IPEndPoint(IPAddress.Loopback, gateway.Endpoint.Port), ct)
                    : await PendingTlsRecordsStream.ConnectAsync(context, ct);
            }
        };
    }

    internal static bool ValidPeer(X509Certificate? cert, SslPolicyErrors errors, string pin) =>
        errors == SslPolicyErrors.None && cert != null
        && CryptographicOperations.FixedTimeEquals(cert.GetCertHash(HashAlgorithmName.SHA256), Convert.FromHexString(pin));
}
