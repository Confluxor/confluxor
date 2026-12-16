using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;

namespace Confluxor.Worker.Inference;

/// <summary>Wire boundary for a committed metered operation. The Worker holds only the receiver bearer.</summary>
internal static class DedicatedMeteredHandoff
{
    internal const string Path = "/v1/dedicated-metered";

    internal sealed record Receipt(Guid Dispatch, string PermitSha256, ExecutionStatus Status, string? Text,
        TokenUsage? Usage, Guid? ProviderRequest);

    internal static bool MatchesBinding(ProviderDispatchBinding binding, ScheduledProviderScope scope, QualifiedGateway gateway) =>
        binding.LeaseEpoch > 0 && binding.Workspace == scope.Workspace && binding.Principal == scope.Member &&
        binding.Job == scope.WorkId && binding.Dispatch == scope.Dispatch && binding.WorkRevision == scope.Revision &&
        binding.Provider == gateway.Route.ProviderId && binding.Model == gateway.Route.Model &&
        binding.Funding == ExecutionFunding.MeteredMonetary && binding.Qualification == gateway.EvidenceDigest &&
        binding.FundingAuthority == gateway.EvidenceDigest && QualifiedGateway.ValidDigest(binding.ReservationDigest);

    internal static async Task<DedicatedProviderSender.Permit?> CreatePermitAsync(QualifiedGateway gateway,
        ExecutionRequest request, MonetaryInvocationLimit limit, DateTimeOffset issued, DateTimeOffset deadline, CancellationToken token)
    {
        if (gateway.Evidence.DedicatedMetered is not { } sender || gateway.Evidence.Native is not { } route ||
            request.ScheduledScope is not { } scope || request.DurableProviderDispatch is not { } binding ||
            !MatchesBinding(binding, scope, gateway) || limit.Dispatch != scope.Dispatch ||
            limit.EvidenceDigest != binding.FundingAuthority)
            return null;
        var inputBound = route.LocalInputBound(gateway.Evidence.ModelRevision, request.Prompt, gateway.InputTokens, deadline);
        if (route.LocalInputAccounting is not null && (inputBound is not { } maximum ||
            ProviderPreventiveLimits.BedrockExposure(gateway.Evidence.BedrockPricing, route, gateway.PriceVersion,
                maximum, gateway.OutputTokens, limit.Authorisation.Maximum.Amount, deadline) is null))
            return null;
        using var content = BedrockConverseProvider.CreateContent(request.Prompt, route.OutputTokens);
        var upstream = await content.ReadAsByteArrayAsync(token);
        return new(1, "exclusive-provider-send-v1", scope, sender.ConfigurationSha256, route.Endpoint.AbsoluteUri,
            route.Model, request.Prompt, DedicatedProviderSender.Digest(upstream), gateway.InputTokens, gateway.OutputTokens,
            gateway.PriceVersion, limit.Authorisation.Maximum.Amount, issued, deadline, binding)
            { LocalInputUpperBound = inputBound };
    }

    internal static async Task<Receipt?> SendAsync(QualifiedGateway gateway, ExecutionRequest request,
        DedicatedProviderSender.Permit permit, string authorityToken, Func<HttpMessageHandler> transport, CancellationToken token)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(permit, QualifiedGateway.Json);
        if (body.Length > DedicatedSubscriptionHandoff.MaximumPermitBytes)
            return null;
        using var client = new HttpClient(transport()) { Timeout = Timeout.InfiniteTimeSpan };
        using var outbound = new HttpRequestMessage(HttpMethod.Post, gateway.Endpoint)
        {
            Content = new ByteArrayContent(body), Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        outbound.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authorityToken);
        outbound.Content.Headers.ContentType = new("application/json");
        using var response = await gateway.StartQualifiedOperationAsync(request,
            ct => client.SendAsync(outbound, HttpCompletionOption.ResponseHeadersRead, ct), token);
        if (response.StatusCode != HttpStatusCode.OK ||
            response.Content.Headers.ContentType?.MediaType != "application/json" ||
            response.Content.Headers.ContentEncoding.Count != 0)
            return null;

        int maximum = 6 * gateway.OutputBytes + 4096;
        if (response.Content.Headers.ContentLength > maximum)
            return null;
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        byte[] reply = new byte[maximum + 1];
        int count = await stream.ReadAtLeastAsync(reply, reply.Length, throwOnEndOfStream: false, token);
        if (count > maximum ||
            JsonSerializer.Deserialize<Receipt>(reply.AsSpan(0, count), QualifiedGateway.Json) is not { } receipt ||
            receipt.Dispatch != permit.Scope.Dispatch || receipt.PermitSha256 != DedicatedProviderSender.Digest(body) ||
            !Enum.IsDefined(receipt.Status) ||
            receipt.Text is not null && Encoding.UTF8.GetByteCount(receipt.Text) > gateway.OutputBytes)
            return null;
        return receipt;
    }
}
