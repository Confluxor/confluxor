using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Management;
using Confluxor.Worker.Transport;
using Microsoft.Win32.SafeHandles;

namespace Confluxor.Worker.Inference;

/// <summary>One operation using the dedicated sender configuration and its upstream credentials.</summary>
internal sealed class DedicatedProviderSender(string directory, TimeProvider clock, Func<Uri, string, HttpMessageHandler> transport,
    bool pinnedPersonalTransport = false)
{
    internal sealed record Configuration(int Version, uint SenderUid, uint WorkerUid, NativeInferenceRoute Route,
        string AuthorizationKeySha256, int InputTokens, string? ModelRevision, string PriceVersion,
        ProviderPreventiveLimits.SubscriptionBound? EffectiveInput, ProviderPreventiveLimits.BedrockTariff? Tariff,
        string? SubscriptionCredentialSha256 = null, AwsIdentityBinding? Counter = null, AwsIdentityBinding? Sender = null,
        string TransportPolicy = "tls13", string? PermitLedgerDirectory = null, string? PermitLedgerIdentity = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? SubscriptionGrantBindingSha256 = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        bool RequireCommittedHandoff = false)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public PersonalSenderInstallation? PersonalInstallation { get; init; }
    }

    internal static string PromptDigest(string prompt) => Digest(new System.Text.UTF8Encoding(false, true).GetBytes(prompt));

    internal sealed record AwsIdentityBinding(string AssumedRoleArn, string CredentialSha256);

    internal sealed record Permit(int Version, string Operation, ScheduledProviderScope Scope, string ConfigurationSha256,
        string Endpoint, string Model, string Prompt, string RequestSha256, int InputTokens, int OutputTokens,
        string PriceVersion, decimal ReservedUsd, DateTimeOffset Issued, DateTimeOffset Deadline, ProviderDispatchBinding DispatchBinding)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public SubscriptionInputLimits? WorkspaceSubscriptionInputLimits { get; init; }

        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public int? LocalInputUpperBound { get; init; }
    }

    // The standalone command has no committed receiver authority.
    [UnsupportedOSPlatform("windows")]
    internal static async Task<int> RunAsync(string directory)
    {
        try
        {
            var sender = new DedicatedProviderSender(directory, TimeProvider.System, (endpoint, policy) => policy switch
            {
                "tls13" => NativeInferenceRoute.Transport(endpoint, SslProtocols.Tls13),
                "hybrid-required" => HybridCurlTransport.RequireConfigured().Handler(uri => uri == endpoint),
                _ => throw new InvalidOperationException("Unsupported dedicated transport policy.")
            });
            var result = await sender.ExecuteAsync(Console.OpenStandardInput(), CancellationToken.None);
            if (result.Status == ExecutionStatus.Succeeded)
            {
                Console.WriteLine(JsonSerializer.Serialize(result, QualifiedGateway.Json));
                return 0;
            }
            Console.Error.WriteLine("Provider sender status: " + result.Status);
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or CryptographicException or JsonException or OperationCanceledException or ArgumentException)
        {
            Console.Error.WriteLine("Provider sender refused the operation.");
            return 1;
        }
    }

    [UnsupportedOSPlatform("windows")]
    internal async Task<ExecutionResult> ExecuteAsync(Stream input, CancellationToken token,
        Func<Func<CancellationToken, Task<HttpResponseMessage>>, CancellationToken, Task<HttpResponseMessage>>? committedLaunch = null,
        Action<Guid>? observeProviderRequest = null, PersonalSenderInstallation? personalInstallation = null,
        Action? recordSubscriptionNotSent = null, PersonalGuardedRoute? guarded = null, SenderProof.Refusal? guardProof = null,
        Action<string>? recordGuardRefusal = null)
    {
        ExecutionResult Refused(ExecutionStatus status = ExecutionStatus.PolicyUnavailable) =>
            new(status, null, null, null, TimeSpan.Zero, null);

        using var root = PosixPrivateStorage.OpenDirectory(directory);
        PosixPrivateStorage.RequireExclusiveAcl(root);
        var encoded = Read(root, "configuration.json", 16384);
        var configurationDigest = Digest(encoded);
        var configuration = JsonSerializer.Deserialize<Configuration>(encoded, QualifiedGateway.Json)
            ?? throw new InvalidDataException("Missing dedicated sender configuration.");
        var route = configuration.Route;
        route.Validate();
        if (configuration.PermitLedgerDirectory is not { Length: > 0 } ledgerPath ||
            configuration.PermitLedgerIdentity is not { Length: > 0 } ledgerIdentity ||
            PosixPrivateStorage.DirectoryTreesOverlap(directory, ledgerPath))
            return Refused();
        if (configuration.Version != 1 || !PersonalSenderInstallation.Allows(configuration, personalInstallation, directory, guarded?.Service) ||
            configuration.RequireCommittedHandoff && committedLaunch is null ||
            guarded is not null && !guarded.Matches(configuration) ||
            route.UsesPrivateQwenEnvelope && (personalInstallation is null || !configuration.RequireCommittedHandoff) ||
            configuration.InputTokens < 1 || configuration.InputTokens > route.MaximumMeteredInputTokens ||
            route.OutputTokens < 1 || route.OutputTokens > route.MaximumDedicatedOutputTokens ||
            (route.PersonalBuildBudget is null && route.TimeoutSeconds != PersonalBuildLimits.Compatibility.ExecutionSeconds ||
                route.PersonalBuildBudget is not null && (personalInstallation is null || !configuration.RequireCommittedHandoff)) || route.OutputSchema is not null || route.RegistrationDirectory is not null ||
            configuration.TransportPolicy is not ("tls13" or "hybrid-required") ||
            // The unpinned hybrid transfer keeps the native library's fixed bound; a longer route would be cut short.
            configuration.TransportPolicy == "hybrid-required" &&
                route.TimeoutSeconds > PersonalBuildTechnicalBounds.FixedNativeTransferSeconds ||
            route.Protocol is not (NativeInferenceRoute.ChatGpt or NativeInferenceRoute.Converse) || !Current())
            return Refused();

        using var standaloneDeadline = committedLaunch is null
            ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
        if (standaloneDeadline is not null)
        {
            // Allow the bounded invocation plus time to read its single envelope.
            standaloneDeadline.CancelAfter(TimeSpan.FromSeconds(route.TimeoutSeconds) +
                PersonalBuildTechnicalBounds.SenderProcessOverhead);
            token = standaloneDeadline.Token;
        }

        using var subscriptionLedger = route.Protocol == NativeInferenceRoute.ChatGpt
            ? PosixPrivateStorage.OpenDirectory(ledgerPath) : null;
        if (subscriptionLedger is not null &&
            (!PosixPrivateStorage.TryLock(subscriptionLedger, shared: true) || !Current()))
            return Refused();

        var key = Read(root, "authorization.der", 4096);
        if (Digest(key) != configuration.AuthorizationKeySha256)
            return Refused();
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(key, out var consumed);
        if (consumed != key.Length || verifier.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
            return Refused();
        var permitPayloadLimit = route.PersonalBuildBudget is null
            ? NativeInstrumentExecution.MaximumAttestationPayloadBytes :
                PersonalBuildTechnicalBounds.PermitBytes(route.SubscriptionInputLimits!.MaximumSerializedBytes);
        // The signed envelope carries the exact permit as base64 plus fixed signature and JSON framing.
        byte[] frame = new byte[PersonalBuildTechnicalBounds.EnvelopeBytes(permitPayloadLimit) + 1];
        var length = await input.ReadAtLeastAsync(frame, frame.Length, throwOnEndOfStream: false, token);
        if (length == frame.Length) return Refused();
        var signed = JsonSerializer.Deserialize<QualifiedGateway.Envelope>(frame.AsSpan(0, length), QualifiedGateway.Json);
        var permit = NativeInstrumentExecution.VerifySenderPermit(signed, key, permitPayloadLimit);
        var now = clock.GetUtcNow();
        if (permit is not { Version: 1, Operation: "exclusive-provider-send-v1", Scope: { } scope } ||
            scope.Dispatch == Guid.Empty || scope.Workspace == Guid.Empty || scope.Member == Guid.Empty || scope.WorkId == Guid.Empty ||
            permit.DispatchBinding is not { LeaseEpoch: > 0, ReservationDigest.Length: 64 } binding ||
            binding.Dispatch != scope.Dispatch || binding.Workspace != scope.Workspace || binding.Principal != scope.Member ||
            binding.Job != scope.WorkId || binding.WorkRevision != scope.Revision || binding.Model != route.Model ||
            binding.Provider != route.Id || binding.Funding != route.FundingBasis || !binding.ReservationDigest.All(char.IsAsciiHexDigit) ||
            permit.ConfigurationSha256 != configurationDigest || permit.Endpoint != route.Endpoint.AbsoluteUri ||
            permit.Model != route.Model || permit.InputTokens != configuration.InputTokens ||
            permit.OutputTokens != route.OutputTokens || permit.PriceVersion != configuration.PriceVersion ||
            permit.Issued > now || now >= permit.Deadline || permit.Deadline - permit.Issued > TimeSpan.FromSeconds(route.TimeoutSeconds) ||
            string.IsNullOrWhiteSpace(permit.Prompt) ||
            route.Protocol != NativeInferenceRoute.ChatGpt && permit.Prompt.Length > route.InputBytes)
            return Refused();

        if (configuration.RequireCommittedHandoff && route.Protocol == NativeInferenceRoute.Converse &&
            (binding.FundingAuthority is not { Length: 64 } funding || !funding.All(char.IsAsciiHexDigit)))
            return Refused();

        using var authorizedDeadline = new CancellationTokenSource(permit.Deadline - now, clock);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, authorizedDeadline.Token);
        var claims = new ExclusiveProviderDispatch(ledgerPath, clock);
        var request = ExecutionRequest.ForPureInference(permit.Prompt, route.Model, permit.Deadline - now) with
            { ExecutionDeadlineUtc = permit.Deadline };
        if (route.Protocol == NativeInferenceRoute.ChatGpt)
        {
            long handoffStarted = Stopwatch.GetTimestamp();
            var limits = route.SubscriptionInputLimits ?? SubscriptionInputLimits.Default;
            if (permit.WorkspaceSubscriptionInputLimits is { } workspace) limits = limits.Tighten(workspace);
            var payload = ProviderPreventiveLimits.LocalSubscriptionPayload(route.Model, permit.Prompt, limits, personalBuild: route.PersonalBuildBudget is not null);
            // Evidence enrolled with the previous contract may still elect to enforce its stricter bound.
            var legacyProof = route.SubscriptionInputLimits is null ? configuration.EffectiveInput : null;
            int? inputBound = legacyProof is null ? null : ProviderPreventiveLimits.SubscriptionInput(legacyProof,
                configuration.ModelRevision, permit.Prompt, permit.InputTokens, permit.Deadline);
            if (permit.ReservedUsd != 0 || permit.LocalInputUpperBound is not null || payload is null || route.SubscriptionInputLimits is null && inputBound is null ||
                Digest(payload) != permit.RequestSha256)
                return Refused();
            string? credential = null;
            PersonalGuardedCall? opened = null;
            if (guarded is null)
            {
                var credentialBytes = Read(root, "subscription.json", 16384);
                if (Digest(credentialBytes) != configuration.SubscriptionCredentialSha256)
                    return Refused(ExecutionStatus.AuthenticationUnavailable);
                credential = System.Text.Encoding.UTF8.GetString(credentialBytes);
            }
            else
            {
                // The guard comes before the scheduler's fence and the one-use claim. Whatever stops the call here,
                // the permit is unused and nothing was sent.
                try
                {
                    opened = await guarded.OpenAsync(guardProof, new(scope.Dispatch, Digest(signed!.Payload),
                        permit.Deadline.ToUnixTimeMilliseconds()), Current, deadline.Token);
                }
                catch (PersonalGuardRefusal refusal)
                {
                    recordGuardRefusal?.Invoke(refusal.Reason);
                    return Refused();
                }
                catch (OperationCanceledException)
                {
                    recordGuardRefusal?.Invoke("guard-cancelled");
                    return Refused(token.IsCancellationRequested ? ExecutionStatus.Cancelled : ExecutionStatus.TimedOut);
                }
            }
            using var guardedCall = opened; // Closes the connection unless the send took it over.
            var subscription = new OpenAiResponsesProvider(route, uri => new SenderTransport(async (message, ct) =>
            {
                var bytes = await ExactBody(message, permit, uri, ct);
                using var outbound = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new ByteArrayContent(bytes) };
                outbound.Headers.Authorization = message.Headers.Authorization;
                outbound.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("text/event-stream"));
                if (configuration.PersonalInstallation is not null)
                    outbound.Headers.AcceptEncoding.ParseAdd("identity");
                outbound.Content.Headers.ContentType = message.Content!.Headers.ContentType;
                var claimIdentity = route.SubscriptionInputLimits is null ? scope.Dispatch : scope.WorkId;
                // A start that was too slow is refused here, before the claim, so it is still provably not sent.
                Task<HttpResponseMessage> Start(CancellationToken sendToken) => guardedCall?.LongEnoughToStart == false
                    ? Task.FromResult<HttpResponseMessage>(new LocalSendRefusal("proof-ends-soon"))
                    : claims.SendAsync(claimIdentity, permit.Deadline, bytes, () => Current() && guardedCall?.Current != false,
                        SendSubscriptionAsync, sendToken, recordSubscriptionNotSent);
                return await Launch(Start, ct);

                async Task<HttpResponseMessage> SendSubscriptionAsync(CancellationToken sendToken)
                {
                    // The durable claim and its scope check precede this boundary.
                    // Starting the transport does not prove transmission or provider acceptance.
                    ObserveHandoff("transport-start");
                    var response = await SendTransport(outbound, uri, sendToken, guardedCall);
                    ObserveHandoff("response-buffered");
                    return response;
                }
            }), _ => credential, clock, diagnosticDispatch: scope.Dispatch, personalIdentityEncoding: configuration.PersonalInstallation is not null,
                allowUntypedEventStream: pinnedPersonalTransport && configuration.PersonalInstallation is not null,
                guardToken: guardedCall?.Token);
            var result = await subscription.ExecuteAsync(request, deadline.Token);
            return result.Usage?.InputTokens > inputBound ? result with
                { Status = ExecutionStatus.InvalidOutput, FinalResponse = null } : result;

            void ObserveHandoff(string phase)
            {
                if (configuration.PersonalInstallation is not null)
                    Console.Error.WriteLine(FormattableString.Invariant(
                        $"Personal subscription handoff: dispatch={scope.Dispatch} phase={phase} elapsedMs={(long)Stopwatch.GetElapsedTime(handoffStarted).TotalMilliseconds}"));
            }
        }

        bool local = route.LocalInputAccounting is not null;
        var localInputBound = route.LocalInputBound(configuration.ModelRevision, permit.Prompt, configuration.InputTokens, permit.Deadline);
        if (!route.HasMeteredInputAccounting || localInputBound != permit.LocalInputUpperBound ||
            local && (localInputBound is null || configuration.Counter is not null || !configuration.RequireCommittedHandoff) ||
            ProviderPreventiveLimits.BedrockExposure(configuration.Tariff, route, permit.PriceVersion,
                localInputBound ?? permit.InputTokens, permit.OutputTokens, permit.ReservedUsd, permit.Deadline) is null)
            return Refused();
        var account = configuration.Tariff!.Account;
        string? senderRole = Role(configuration.Sender, account);
        string? counterRole = local ? null : Role(configuration.Counter, account);
        if (senderRole is null || !local && (counterRole is null || counterRole == senderRole))
            return Refused(ExecutionStatus.AuthenticationUnavailable);

        var counter = local ? null : ReadAws("bedrock-counter.json", configuration.Counter!);
        var sender = ReadAws("bedrock-sender.json", configuration.Sender!);
        if (!Usable(sender) || counter is not null && (!Usable(counter) ||
            counter.AccessKeyId == sender.AccessKeyId || counter.SessionToken == sender.SessionToken))
            return Refused(ExecutionStatus.AuthenticationUnavailable);

        int? counted = null;
        using var bedrock = new BedrockConverseProvider(route.Region!, route.Model, route.InputBytes, route.OutputTokens,
            permit.Deadline - now, new SenderTransport(async (message, ct) =>
            {
                var bytes = await ExactBody(message, permit, route.Endpoint, ct);
                if (counter is not null)
                {
                    var countedRequest = BedrockSignedTransport.CountedInput(bytes, permit.OutputTokens, permit.Prompt);
                    using var countReply = await Launch(
                        launchToken => claims.SendCountAsync(scope.Dispatch, permit.Deadline, countedRequest,
                            () => Current() && Usable(counter),
                            sendToken => SendAws(route.CountTokensEndpoint, countedRequest, counter, sendToken), launchToken), ct);
                    var tokens = await BedrockSignedTransport.ReadBoundedCount(countReply, permit.InputTokens, ct);
                    if (tokens is not { } count || ProviderPreventiveLimits.BedrockExposure(configuration.Tariff, route,
                        permit.PriceVersion, count, permit.OutputTokens, permit.ReservedUsd, permit.Deadline) is null)
                        return new HttpResponseMessage(HttpStatusCode.Forbidden);
                    counted = count;
                }
                return await Launch(
                    launchToken => claims.SendAsync(scope.Dispatch, permit.Deadline, bytes, () => Current() && Usable(sender),
                        sendToken => SendAws(route.Endpoint, bytes, sender, sendToken), launchToken), ct);
            }), route.Id);
        // This path reports observed use. Settlement awaits a separately authenticated provider receipt.
        var observed = await bedrock.ExecuteAsync(request, deadline.Token);
        return observed.Status == ExecutionStatus.Succeeded && (local
            ? observed.Usage?.InputTokens is not { } actual || actual <= 0 || actual > localInputBound
            : observed.Usage?.InputTokens != counted)
            ? observed with { Status = ExecutionStatus.InvalidOutput, FinalResponse = null }
            : observed;

        Task<HttpResponseMessage> Launch(Func<CancellationToken, Task<HttpResponseMessage>> start, CancellationToken ct) =>
            committedLaunch is null ? start(ct) : committedLaunch(start, ct);

        bool Current()
        {
            using var withdrawal = PosixPrivateStorage.OpenReceipt(root, "withdrawn");
            using var activation = route.Protocol == NativeInferenceRoute.ChatGpt
                ? PosixPrivateStorage.OpenReceipt(root, SenderSubscriptionActivation.PendingFile) : null;
            if (withdrawal is not null || activation is not null ||
                Digest(Read(root, "configuration.json", 16384)) != configurationDigest ||
                !PersonalSenderInstallation.Allows(configuration, personalInstallation, directory, guarded?.Service))
                return false;
            // The credential directory may be restored independently. The
            // signed permit still names the original, separately retained ledger.
            using var ledger = PosixPrivateStorage.OpenDirectory(ledgerPath);
            PosixPrivateStorage.RequireExclusiveAcl(ledger);
            return PosixPrivateStorage.Identity(ledger) == ledgerIdentity;
        }

        BedrockSignedTransport.Credential ReadAws(string name, AwsIdentityBinding binding)
        {
            var bytes = Read(root, name, 16384);
            if (Digest(bytes) != binding.CredentialSha256)
                throw new InvalidDataException("Bedrock credential differs from the qualified identity.");
            return JsonSerializer.Deserialize<BedrockSignedTransport.Credential>(bytes, QualifiedGateway.Json)
                ?? throw new InvalidDataException("Missing private Bedrock identity.");
        }

        bool Usable(BedrockSignedTransport.Credential identity) =>
            GatewayInferenceProvider.ValidToken(identity.AccessKeyId) && GatewayInferenceProvider.ValidToken(identity.SecretAccessKey) &&
            GatewayInferenceProvider.ValidToken(identity.SessionToken) && identity.Expiration >= permit.Deadline &&
            clock.GetUtcNow() < permit.Deadline;

        async Task<HttpResponseMessage> SendAws(Uri endpoint, byte[] body, BedrockSignedTransport.Credential cred, CancellationToken ct)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new ByteArrayContent(body) };
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            BedrockSignedTransport.Sign(message, body, route.Region!, cred, clock.GetUtcNow());
            var response = await SendTransport(message, endpoint, ct);
            if (observeProviderRequest is not null && endpoint == route.Endpoint &&
                response.Headers.TryGetValues("x-amzn-requestid", out var identifiers) &&
                identifiers.Take(2).ToArray() is [var identity] &&
                Guid.TryParseExact(identity, "D", out var parsed) && parsed != Guid.Empty)
                observeProviderRequest(parsed);
            return response;
        }
        async Task<HttpResponseMessage> SendTransport(HttpRequestMessage message, Uri endpoint, CancellationToken ct,
            PersonalGuardedCall? call = null)
        {
            ct.ThrowIfCancellationRequested();
            using var client = new HttpClient(call is null ? transport(endpoint, configuration.TransportPolicy) : call.Transport(endpoint))
                { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = route.MaximumResponseStreamBytes };
            return await client.SendAsync(message, ct);
        }
    }

    private static string? Role(AwsIdentityBinding? binding, string account)
    {
        var prefix = $"arn:aws:sts::{account}:assumed-role/";
        if (binding?.AssumedRoleArn is not { } arn || !arn.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        var parts = arn[prefix.Length..].Split('/');
        return parts.Length == 2 && parts.All(part => part is { Length: > 0 and <= 64 } &&
            part.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '@' or '+' or '=' or ','))
            ? parts[0] : null;
    }

    private static async Task<byte[]> ExactBody(HttpRequestMessage message, Permit permit, Uri endpoint, CancellationToken token)
    {
        if (message.RequestUri != endpoint || endpoint.AbsoluteUri != permit.Endpoint || message.Method != HttpMethod.Post ||
            message.Content?.Headers.ContentType?.MediaType != "application/json")
            throw new InvalidDataException("Dispatch endpoint or content differs from its permit.");
        var bytes = await message.Content.ReadAsByteArrayAsync(token);
        if (Digest(bytes) != permit.RequestSha256)
            throw new InvalidDataException("Dispatch bytes differ from the authorized request.");
        return bytes;
    }

    [UnsupportedOSPlatform("windows")]
    internal static byte[] Read(SafeFileHandle root, string name, int maximum)
    {
        var file = PosixPrivateStorage.OpenReceipt(root, name) ?? throw new InvalidDataException("Missing sender input.");
        using var stream = new FileStream(file, FileAccess.Read);
        PosixPrivateStorage.RequireExclusiveAcl(file);
        if (stream.Length is <= 0 || stream.Length > maximum)
            throw new InvalidDataException("Invalid sender input size.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Sender input grew.");
        return bytes;
    }

    internal static string Digest(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private sealed class SenderTransport(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
