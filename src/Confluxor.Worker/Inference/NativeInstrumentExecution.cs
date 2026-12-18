using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core;

namespace Confluxor.Worker.Inference;

/// <summary>The assessed external issuer enforces single-use native credentials at source and attests final settlement.</summary>
internal static class NativeInstrumentExecution
{
    internal sealed record Intent(int Version, string Operation, string Qualification, ScheduledProviderScope Scope,
        string NativeEndpoint, string Model, string PromptSha256, string Funding, string PriceVersion, string Currency,
        decimal Maximum, DateTimeOffset Deadline, int MaximumRequests, int MaximumInputBytes,
        int MaximumInputTokens, int MaximumOutputTokens, int MaximumOutputBytes)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? CountTokensEndpoint { get; init; }
    }
    internal sealed record Mandate(int Version, string Operation, string IntentSha256, string Instrument,
        DateTimeOffset ValidFrom, DateTimeOffset ExpiresAt, string Credential)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? CountCredential { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? AwsAccount { get; init; }

        public override string ToString() => "Native inference mandate";
    }
    internal sealed record FinalCharge(int Version, string Operation, string IntentSha256, string Instrument,
        string Funding, string PriceVersion, string Currency, decimal Actual, bool Final);

    internal static async Task<ExecutionResult> SendAsync(QualifiedGateway gateway, ExecutionRequest request,
        MonetaryInvocationLimit limit, DateTimeOffset deadline, string issuerBearer,
        Func<HttpMessageHandler> issuerTransport, Func<Guid, HttpMessageHandler> reconciliationTransport,
        Func<Uri, HttpMessageHandler> nativeTransport, CancellationToken token, NativeOutcomeJournal? outcomes = null,
        ExclusiveProviderDispatch? exclusive = null)
    {
        long start = Stopwatch.GetTimestamp();
        ExecutionResult Failure(ExecutionStatus status) => new(status, null, null, null, Stopwatch.GetElapsedTime(start), null);
        var native = gateway.Evidence.Native!;
        var scope = request.ScheduledScope!;
        var intent = new Intent(1, "authorize-single-use-native-inference", gateway.EvidenceDigest, scope,
            native.Endpoint.AbsoluteUri, native.Model, Digest(Encoding.UTF8.GetBytes(request.Prompt)), gateway.Evidence.Funding,
            gateway.PriceVersion, "USD", limit.Authorisation.Maximum.Amount, deadline,
            1, gateway.InputBytes, gateway.InputTokens, gateway.OutputTokens, gateway.OutputBytes)
        {
            CountTokensEndpoint = native.RequireInputTokenCount ? native.CountTokensEndpoint.AbsoluteUri : null
        };
        byte[] wire = JsonSerializer.SerializeToUtf8Bytes(intent, QualifiedGateway.Json);
        string fingerprint = Digest(wire);
        using var acquire = new HttpRequestMessage(HttpMethod.Post, gateway.Endpoint) { Content = new ByteArrayContent(wire) };
        acquire.Content.Headers.ContentType = new("application/json");
        Task<Attested<Mandate>?> Acquire(CancellationToken ct) => Attestation<Mandate>(acquire, issuerBearer,
            issuerTransport, gateway.Evidence.InstrumentPublicKey!, ct, (request, gateway));
        var attestedGrant = exclusive is not null && gateway.RequiresBedrockExposureBound
            ? await exclusive.SendMandateAsync(scope.Dispatch, deadline, wire, () => gateway.ModelQualificationCurrent, Acquire, token)
            : await Acquire(token);
        var now = gateway.Clock.GetUtcNow();
        if (attestedGrant?.Data is not { Version: 1, Operation: "upstream-bounded-single-use", Instrument.Length: 64, Credential.Length: > 0 and <= 16384 } grant ||
            grant.IntentSha256 != fingerprint || !grant.Instrument.All(char.IsAsciiHexDigit) || grant.ValidFrom < gateway.VerifiedAt ||
            grant.ValidFrom > now || grant.ExpiresAt != deadline || now >= deadline ||
            gateway.RequiresBedrockExposureBound && grant.AwsAccount != gateway.Evidence.BedrockPricing?.Account)
            return Failure(ExecutionStatus.PolicyUnavailable);

        var remaining = deadline - now;
        string? Credential(string name) => name == native.CredentialVariable ? grant.Credential : null;
        ExecutionResult effect;
        int? countedInputTokens = null;
        try
        {
            if (native.Protocol == NativeInferenceRoute.Converse)
            {
                using var transport = new BedrockSignedTransport(native, gateway.Clock, Credential, nativeTransport,
                    request, gateway, deadline, grant.CountCredential, exclusive, intent.Maximum);
                using var provider = new BedrockConverseProvider(native.Region!, native.Model, native.InputBytes, native.OutputTokens,
                    remaining, transport, native.Id, native.OutputSchema);
                effect = await provider.ExecuteAsync(request with { Timeout = remaining }, token);
                countedInputTokens = transport.CountedInputTokens;
            }
            else
            {
                var provider = new OpenAiResponsesProvider(native, nativeTransport, Credential, gateway.Clock, gateway);
                effect = await provider.ExecuteAsync(request with { Timeout = remaining }, token);
            }
        }
        catch (ModelQualificationUnavailableException)
        {
            // An issuer mandate was already obtained. Its final charge remains independently reconcilable.
            effect = Failure(ExecutionStatus.PolicyUnavailable);
        }
        // Model withdrawal fences new inference. Reconciliation still requires the trusted issuer epoch.
        if (!gateway.ReconciliationCurrent) return WithoutCharge(effect);
        using var lookup = new HttpRequestMessage(HttpMethod.Get, FinalChargeUri(gateway.Endpoint, scope.Dispatch));
        var attestedFinal = await Attestation<FinalCharge>(lookup, issuerBearer, () => reconciliationTransport(scope.Dispatch),
            gateway.Evidence.InstrumentPublicKey!, token);
        if (attestedFinal is not { Data: var final } || !MatchesFinal(final, intent, grant.Instrument, fingerprint))
            return WithoutCharge(effect);
        bool accepted = false;
        if (effect.Status == ExecutionStatus.Succeeded && effect.FinalResponse is { } text &&
            Encoding.UTF8.GetByteCount(text) <= gateway.OutputBytes && effect.Usage is { InputTokens: > 0, OutputTokens: > 0 } usage &&
            usage.InputTokens <= gateway.InputTokens && usage.OutputTokens <= gateway.OutputTokens)
        {
            accepted = (!native.RequireInputTokenCount || usage.InputTokens == countedInputTokens) && final.Actual <= intent.Maximum;
            if (outcomes is not null && request.DurableProviderDispatch is { } dispatch)
                try
                {
                    // Preserve the exact native usage and signed debit before releasing the observed effect to the coordinator.
                    using var journalDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await outcomes.WriteAsync(dispatch, intent, grant.Instrument, attestedFinal.Envelope, usage, journalDeadline.Token, countedInputTokens);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
                {
                    // The still-running coordinator can settle the debit and usage. Recovery cannot rely on a missing artifact.
                    accepted = false;
                }
        }
        return effect with { Status = accepted ? effect.Status : effect.Status == ExecutionStatus.Succeeded ?
            ExecutionStatus.InvalidOutput : effect.Status, FinalResponse = accepted ? effect.FinalResponse : null,
            ChargeReceipt = new(scope.Dispatch, gateway.Funding, gateway.PriceVersion, new(final.Actual, "USD")),
            Duration = Stopwatch.GetElapsedTime(start) };
    }

    private static ExecutionResult WithoutCharge(ExecutionResult effect) =>
        effect with { Status = effect.Status == ExecutionStatus.Succeeded ? ExecutionStatus.InvalidOutput : effect.Status, FinalResponse = null };

    internal static Uri FinalChargeUri(Uri issuer, Guid dispatch) =>
        new(issuer.AbsoluteUri + "/" + dispatch.ToString("D"));

    internal static bool MatchesFinal(FinalCharge final, Intent intent, string instrument, string fingerprint) =>
        final is { Version: 1, Operation: "final-native-charge", Final: true, Currency: "USD", Actual: >= 0 } &&
        final.IntentSha256 == fingerprint && instrument is { Length: 64 } && instrument.All(char.IsAsciiHexDigit) &&
        final.Instrument == instrument && final.PriceVersion == intent.PriceVersion && final.Funding == intent.Funding &&
        decimal.Round(final.Actual, 6) == final.Actual;

    internal static string Fingerprint(Intent intent) => Digest(JsonSerializer.SerializeToUtf8Bytes(intent, QualifiedGateway.Json));

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private sealed record Attested<T>(T Data, QualifiedGateway.Envelope Envelope);

    private static async Task<Attested<T>?> Attestation<T>(HttpRequestMessage message, string token, Func<HttpMessageHandler> factory,
        byte[] publicKey, CancellationToken ct, (ExecutionRequest Request, QualifiedGateway Gateway)? dispatch = null) where T : class
    {
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        // On macOS, let disposal close the per-request connection after the response.
        // A prompt peer close can interrupt Network.framework before the reply is observed.
        if (!OperatingSystem.IsMacOS())
            message.Headers.ConnectionClose = true;
        using var client = new HttpClient(factory()) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 65536 };
        using var response = dispatch is { } qualified ?
            await qualified.Gateway.StartQualifiedOperationAsync(qualified.Request, token => client.SendAsync(message, token), ct) :
            await client.SendAsync(message, ct);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "application/json" ||
            response.Content.Headers.ContentEncoding.Count != 0) return null;
        var envelope = JsonSerializer.Deserialize<QualifiedGateway.Envelope>(
            await response.Content.ReadAsByteArrayAsync(ct), QualifiedGateway.Json);
        return envelope is not null && VerifyAttestation<T>(envelope, publicKey) is { } data ? new(data, envelope) : null;
    }

    internal const int MaximumAttestationPayloadBytes = 32 * 1024;

    internal static T? VerifyAttestation<T>(QualifiedGateway.Envelope? envelope, byte[] publicKey) where T : class =>
        VerifyBoundedAttestation<T>(envelope, publicKey, MaximumAttestationPayloadBytes);

    internal static DedicatedProviderSender.Permit? VerifySenderPermit(QualifiedGateway.Envelope? envelope,
        byte[] publicKey, int maximumPayloadBytes) =>
        VerifyBoundedAttestation<DedicatedProviderSender.Permit>(envelope, publicKey, maximumPayloadBytes);

    private static T? VerifyBoundedAttestation<T>(QualifiedGateway.Envelope? envelope, byte[] publicKey,
        int maximumPayloadBytes) where T : class
    {
        if (envelope is not { Version: 1, Algorithm: "ES256", Signature.Length: 64, Payload.Length: > 0 } ||
            envelope.Payload.Length > maximumPayloadBytes)
            return null;
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(publicKey, out _);
        if (!key.VerifyData(envelope.Payload, envelope.Signature, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return null;
        return JsonSerializer.Deserialize<T>(envelope.Payload, QualifiedGateway.Json);
    }
}
