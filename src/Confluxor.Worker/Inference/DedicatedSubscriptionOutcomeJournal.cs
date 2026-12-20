using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;

namespace Confluxor.Worker.Inference;

/// <summary>Read-only access to exact subscription outcomes retained by the dedicated native sender.</summary>
internal sealed class DedicatedSubscriptionOutcomeJournal(QualifiedGateway gateway, IEngineeringOutputStore artifacts,
    Func<string?> credential, Func<HttpMessageHandler> transport) : IProviderRetainedEngineeringOutputAuthority
{
    public string Qualification => gateway.EvidenceDigest;

    public bool CanRead(ProviderDispatchBinding dispatch) => Matches(dispatch);

    public async Task<AuthoritativeProviderOutcome?> LookupAsync(ProviderDispatchBinding dispatch, CancellationToken token)
    {
        if (await ReadAsync(dispatch, token) is not { } observed) return null;
        if (observed.NotSent) return new(dispatch, dispatch.Dispatch, ProviderTerminalOutcome.Failed, []) { SenderAttestedNotSent = true };
        if (observed.Usage is not { } usage) return null;
        var output = AcceptedOutput(observed);
        if (output is not null) await artifacts.StageAsync(dispatch.Dispatch, output, token);
        return new(dispatch, dispatch.Dispatch, output is null ? ProviderTerminalOutcome.Failed : ProviderTerminalOutcome.Succeeded,
            [new(new(ResourceKind.Attempts), 1), new(new(ResourceKind.InputTokens), usage.InputTokens),
                new(new(ResourceKind.OutputTokens), usage.OutputTokens),
                new(new(ResourceKind.TotalTokens), (decimal)usage.InputTokens + usage.OutputTokens)])
        { RetainedEngineeringOutputVerified = output is not null, OutputLimitExceeded = observed.OutputLimitExceeded };
    }

    public async Task<string?> ReadRetainedEngineeringOutputAsync(ProviderDispatchBinding dispatch, CancellationToken token)
    {
        if (!Matches(dispatch)) return null;
        if (await artifacts.ReadAsync(dispatch.Dispatch, token) is { } local) return local;
        return await ReadAsync(dispatch, token) is { } receipt ? AcceptedOutput(receipt) : null;
    }

    private bool Matches(ProviderDispatchBinding binding) =>
        gateway.InstallationCatalogueQualification && gateway.UsesPersonalSubscription &&
        binding is { Funding: ExecutionFunding.Subscription, FundingAuthority: null, PersonalProviderManagedSubscription: true } &&
        binding.Dispatch != Guid.Empty && binding.Job != Guid.Empty && binding.Workspace != Guid.Empty &&
        binding.Principal != Guid.Empty && binding.LeaseEpoch > 0 && DedicatedSubscriptionHandoff.MatchesOutcomeEpoch(binding, gateway) &&
        binding.Provider == gateway.Route.ProviderId && binding.Model == gateway.Route.Model &&
        QualifiedGateway.ValidDigest(binding.ReservationDigest);

    private string? AcceptedOutput(DedicatedSubscriptionHandoff.Receipt receipt) => receipt.Status == ExecutionStatus.Succeeded &&
        receipt.Usage?.OutputTokens <= gateway.OutputTokens && !string.IsNullOrWhiteSpace(receipt.Text) &&
        Encoding.UTF8.GetByteCount(receipt.Text) <= gateway.OutputBytes ? receipt.Text : null;

    private async Task<DedicatedSubscriptionHandoff.Receipt?> ReadAsync(ProviderDispatchBinding binding, CancellationToken token)
    {
        if (!Matches(binding)) return null;
        try
        {
            if (GatewayInferenceProvider.ReadReceiverCredential(gateway, credential()) is not { } authorized) return null;
            var body = JsonSerializer.SerializeToUtf8Bytes(binding, QualifiedGateway.Json);
            if (body.Length > DedicatedSubscriptionHandoff.OutcomeBindingBytes) return null;
            using var cutoff = new CancellationTokenSource(PersonalBuildTechnicalBounds.SenderProcessOverhead, gateway.Clock);
            using var requestBudget = CancellationTokenSource.CreateLinkedTokenSource(token, cutoff.Token);
            using var client = new HttpClient(transport()) { Timeout = Timeout.InfiniteTimeSpan };
            using var request = new HttpRequestMessage(HttpMethod.Post, gateway.Endpoint) { Content = new ByteArrayContent(body) };
            request.Version = HttpVersion.Version11;
            request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authorized.Token);
            request.Content.Headers.ContentType = new(DedicatedSubscriptionHandoff.OutcomeMediaType);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestBudget.Token);
            var maximum = PersonalBuildTechnicalBounds.ReceiptBytes(gateway.OutputBytes) + DedicatedSubscriptionHandoff.OutcomeBindingBytes;
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "application/json" ||
                response.Content.Headers.ContentEncoding.Count != 0 || response.Content.Headers.ContentLength > maximum) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(requestBudget.Token);
            byte[] bytes = new byte[maximum + 1];
            int count = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, requestBudget.Token);
            return count <= maximum && JsonSerializer.Deserialize<DedicatedSubscriptionHandoff.Outcome>(bytes.AsSpan(0, count),
                QualifiedGateway.Json) is { Binding: var original, Receipt: { } receipt } && original == binding &&
                receipt.Dispatch == binding.Dispatch && QualifiedGateway.ValidDigest(receipt.PermitSha256) &&
                (receipt.NotSent || receipt.Status is (ExecutionStatus.Succeeded or ExecutionStatus.InvalidOutput) ||
                    receipt is { Status: ExecutionStatus.PartialOutput, OutputLimitExceeded: true }) &&
                !(receipt.Status == ExecutionStatus.Succeeded && receipt.OutputLimitExceeded) &&
                DedicatedSubscriptionHandoff.ValidJournalObservation(receipt) ? receipt : null;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or InvalidDataException or UnauthorizedAccessException or
            JsonException or InvalidOperationException || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return null;
        }
    }
}
