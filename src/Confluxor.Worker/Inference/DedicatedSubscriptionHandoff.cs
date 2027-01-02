using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;

namespace Confluxor.Worker.Inference;

internal static class DedicatedSubscriptionHandoff
{
    internal const string ProofHeader = "Confluxor-Sender-Proof";
    internal const string Path = "/v1/dedicated-subscription";
    internal static int PermitLimit(QualifiedGateway gateway) =>
        gateway.PersonalBuildBudget is not null && gateway.LocalSubscriptionLimits is { } limits
            ? PersonalBuildTechnicalBounds.PermitBytes(limits.MaximumSerializedBytes) : MaximumPermitBytes;
    internal const int MaximumPermitBytes = 2 * SubscriptionInputLimits.MaximumSupportedSerializedBytes + 8192;
    // Bound for the journal's exact dispatch metadata, in addition to its ordinary wire receipt.
    internal const int OutcomeBindingBytes = 4096;
    internal const string OutcomeMediaType = "application/vnd.confluxor.subscription-outcome+json";

    // A personal permit is bounded by its route's serialized request limit plus PermitMetadataBytes, at the Worker, the
    // sender authority and the sender. That bound holds only if the permit escapes its prompt as the transmitted
    // request does. The default encoder writes every HTML-sensitive and non-ASCII character as \uXXXX, so a request
    // that fits its route could produce a permit beyond the bound and be refused after its dispatch was committed.
    // The sender signs, digests and parses the exact bytes it receives, so the value it acts on is unchanged.
    internal static readonly JsonSerializerOptions PermitJson = new(QualifiedGateway.Json)
        { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static byte[] SerializePermit(DedicatedProviderSender.Permit permit) =>
        JsonSerializer.SerializeToUtf8Bytes(permit, PermitJson);

    internal static bool IsOutcomeRead(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var content) && content.MediaType == OutcomeMediaType;

    internal sealed record Receipt(Guid Dispatch, string PermitSha256, ExecutionStatus Status, string? Text, TokenUsage? Usage)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool OutputLimitExceeded { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool NotSent { get; init; }
    }
    internal sealed record Outcome(ProviderDispatchBinding Binding, Receipt Receipt);

    internal static bool MatchesBinding(ProviderDispatchBinding binding, ScheduledProviderScope scope, QualifiedGateway gateway) =>
        binding.LeaseEpoch > 0 && binding.Workspace == scope.Workspace && binding.Principal == scope.Member &&
        binding.Job == scope.WorkId && binding.Dispatch == scope.Dispatch && binding.WorkRevision == scope.Revision &&
        binding.Provider == gateway.Route.ProviderId && binding.Model == gateway.Route.Model &&
        binding.Funding == ExecutionFunding.Subscription && binding.Qualification == gateway.EvidenceDigest &&
        binding.FundingAuthority is null && binding.PersonalProviderManagedSubscription == gateway.UsesPersonalSubscription &&
        (binding.StableBuildRoute is null || binding.StableBuildRoute == gateway.StableBuildRoute) &&
        QualifiedGateway.ValidDigest(binding.ReservationDigest);

    internal static bool MatchesOutcomeEpoch(ProviderDispatchBinding binding, QualifiedGateway gateway) =>
        binding.StableBuildRoute is { } stable
            ? gateway.StableBuildRoute == stable && QualifiedGateway.ValidDigest(binding.Qualification)
            : binding.Qualification == gateway.EvidenceDigest;

    internal static bool ValidUsage(TokenUsage? usage) =>
        usage is { InputTokens: > 0, OutputTokens: > 0, CachedInputTokens: >= 0, CacheWriteInputTokens: null or >= 0,
            ReasoningOutputTokens: null or >= 0 } && usage.CachedInputTokens <= usage.InputTokens &&
        !(usage.CacheWriteInputTokens > usage.InputTokens) && !(usage.ReasoningOutputTokens > usage.OutputTokens);

    internal static bool ValidJournalObservation(Receipt receipt) => receipt.NotSent
        ? receipt is { Status: ExecutionStatus.PolicyUnavailable, Text: null, Usage: null, OutputLimitExceeded: false }
        : ValidUsage(receipt.Usage);

    // A cancellation that races the send's own disposal must not become an error of its own.
    private static Task CancelAsync(CancellationTokenSource source)
    {
        try { return source.CancelAsync(); }
        catch (ObjectDisposedException) { return Task.CompletedTask; }
    }

    internal static async Task<ExecutionResult> SendAsync(QualifiedGateway gateway, ExecutionRequest request,
        DedicatedProviderSender.Permit permit, string authorityToken, Func<HttpMessageHandler> transport,
        SubscriptionInputDispatchCheck finalCheck, CancellationToken token)
    {
        var body = SerializePermit(permit);
        ExecutionResult Failure(ExecutionStatus status) => new(status, null, null, null, TimeSpan.Zero, null);
        if (body.Length > PermitLimit(gateway))
            return Failure(ExecutionStatus.PolicyUnavailable);

        // Without a current proof nothing leaves the Worker. The sender checks the proof again.
        string? proof = null;
        if (gateway.SenderProof is { } current && (proof = current() is { } envelope ? Encoding.ASCII.GetString(envelope) : null) is null)
            return Failure(ExecutionStatus.PolicyUnavailable);

        // The guard signs a proof only for a call it was told about, and that proof binds the call to this dispatch, this
        // permit and this deadline. The announcement comes after the exact permit bytes exist and before the dispatch is
        // committed, so a refusal here leaves the permit unused and nothing sent.
        PersonalCallAuthority? call = null;
        if (gateway.CallAuthority is { } announce)
        {
            try
            {
                call = await announce(new(permit.Scope.Dispatch, DedicatedProviderSender.Digest(body),
                    permit.Deadline.ToUnixTimeMilliseconds()), () => gateway.CredentialEpochCurrent, token);
            }
            catch (Exception refused) when (refused is PersonalGuardProofRefusal or IOException or SocketException or
                UnauthorizedAccessException)
            {
                return Failure(ExecutionStatus.PolicyUnavailable);
            }
        }
        using var callAuthority = call;
        // While the call runs, the Worker keeps its authority alive and ends the call itself when that authority goes,
        // instead of waiting for the guard to close the connection.
        using var stopped = call is null ? null : CancellationTokenSource.CreateLinkedTokenSource(token);
        call?.Start(() => { if (stopped is { } source) _ = CancelAsync(source); });
        var sending = stopped?.Token ?? token;

        using var client = new HttpClient(transport()) { Timeout = Timeout.InfiniteTimeSpan };
        using var outbound = new HttpRequestMessage(HttpMethod.Post, gateway.Endpoint) { Content = new ByteArrayContent(body) };
        outbound.Version = HttpVersion.Version11;
        outbound.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
        outbound.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authorityToken);
        if (proof is not null) outbound.Headers.Add(ProofHeader, proof);
        outbound.Content.Headers.ContentType = new("application/json");
        HttpResponseMessage response;
        try
        {
            response = await gateway.StartQualifiedOperationAsync(request,
                ct => client.SendAsync(outbound, HttpCompletionOption.ResponseHeadersRead, ct), sending, finalCheck);
        }
        catch (OperationCanceledException) when (call is { Keeping: false } && !token.IsCancellationRequested)
        {
            // The call had already left when its authority ended, so what reached the provider is unknown. The permit
            // stays used, the cost hold stays, and nothing is resent.
            return Failure(ExecutionStatus.UnknownProviderOutcome);
        }
        using var answered = response;
        if (response.StatusCode == HttpStatusCode.Forbidden)
            return Failure(ExecutionStatus.PolicyUnavailable);
        if (response.StatusCode != HttpStatusCode.OK ||
            response.Content.Headers.ContentType?.MediaType != "application/json" ||
            response.Content.Headers.ContentEncoding.Count != 0)
            return Failure(ExecutionStatus.UnknownProviderOutcome);

        int maximum = PersonalBuildTechnicalBounds.ReceiptBytes(gateway.OutputBytes);
        if (response.Content.Headers.ContentLength > maximum)
            return Failure(ExecutionStatus.UnknownProviderOutcome);
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        byte[] reply = new byte[maximum + 1];
        int count = await stream.ReadAtLeastAsync(reply, reply.Length, throwOnEndOfStream: false, token);
        if (count > maximum ||
            JsonSerializer.Deserialize<Receipt>(reply.AsSpan(0, count), QualifiedGateway.Json) is not { } receipt ||
            receipt.Dispatch != permit.Scope.Dispatch || receipt.PermitSha256 != DedicatedProviderSender.Digest(body) ||
            !Enum.IsDefined(receipt.Status) || receipt.NotSent && !ValidJournalObservation(receipt))
            return Failure(ExecutionStatus.UnknownProviderOutcome);
        var usage = ValidUsage(receipt.Usage) ? receipt.Usage : null;
        bool validOutput = receipt.Status == ExecutionStatus.Succeeded && usage?.OutputTokens <= gateway.OutputTokens &&
            !string.IsNullOrWhiteSpace(receipt.Text) && Encoding.UTF8.GetByteCount(receipt.Text) <= gateway.OutputBytes;
        var status = receipt.Status == ExecutionStatus.Succeeded && !validOutput ? ExecutionStatus.InvalidOutput : receipt.Status;
        // Preserve measured usage even when the bounded output cannot be accepted.
        return new ExecutionResult(status, null, validOutput ? receipt.Text : null, usage, TimeSpan.Zero, null)
        {
            AdditionalUsageCreditsConsumed = usage is null || gateway.UsesPersonalSubscription ? null : 0,
            OutputLimitExceeded = receipt.OutputLimitExceeded
        };
    }
}
