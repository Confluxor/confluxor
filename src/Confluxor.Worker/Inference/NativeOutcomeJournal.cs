using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Workflows;

namespace Confluxor.Worker.Inference;

/// <summary>Retains already observed native effects under Worker-private artifact custody.</summary>
internal sealed class NativeOutcomeJournal(QualifiedGateway gateway, FileEngineeringCandidateStore artifacts) : IProviderOutcomeAuthority
{
    private sealed record Entry(int Version, ProviderDispatchBinding Dispatch, NativeInstrumentExecution.Intent Intent,
        string Instrument, QualifiedGateway.Envelope Debit, long InputTokens, long OutputTokens)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? CountedInputTokens { get; init; }
    }

    public string Qualification => gateway.EvidenceDigest;

    internal Task WriteAsync(ProviderDispatchBinding dispatch, NativeInstrumentExecution.Intent intent, string instrument,
        QualifiedGateway.Envelope debit, TokenUsage usage, CancellationToken token, int? countedInputTokens = null)
    {
        var entry = new Entry(1, dispatch, intent, instrument, debit, usage.InputTokens, usage.OutputTokens)
        {
            CountedInputTokens = countedInputTokens
        };
        if (Observe(dispatch, entry) is null)
            throw new InvalidDataException("Native observation differs from the durable dispatch.");
        return artifacts.StageNativeOutcomeAsync(dispatch.Dispatch, JsonSerializer.SerializeToUtf8Bytes(entry, QualifiedGateway.Json), token);
    }

    public async Task<AuthoritativeProviderOutcome?> LookupAsync(ProviderDispatchBinding dispatch, CancellationToken token)
    {
        if (!Matches(dispatch)) return null;
        try
        {
            var bytes = await artifacts.ReadNativeOutcomeAsync(dispatch.Dispatch, token);
            return bytes is not null && JsonSerializer.Deserialize<Entry>(bytes, QualifiedGateway.Json) is { } entry
                ? Observe(dispatch, entry) : null;
        }
        catch (Exception error) when (error is JsonException or CryptographicException)
        {
            return null;
        }
    }

    private bool Matches(ProviderDispatchBinding dispatch) =>
        dispatch.Dispatch != Guid.Empty && dispatch.Job != Guid.Empty && dispatch.Workspace != Guid.Empty &&
        dispatch.Principal != Guid.Empty && dispatch.LeaseEpoch > 0 &&
        dispatch.Qualification == Qualification && dispatch.FundingAuthority == Qualification &&
        dispatch.Provider == gateway.Route.ProviderId && dispatch.Model == gateway.Route.Model &&
        dispatch.Funding == gateway.Funding && dispatch.ReservationDigest is { Length: 64 } digest && digest.All(char.IsAsciiHexDigit);

    private AuthoritativeProviderOutcome? Observe(ProviderDispatchBinding dispatch, Entry entry)
    {
        if (!Matches(dispatch) || entry.Version != 1 || entry.Dispatch != dispatch ||
            entry.InputTokens <= 0 || entry.InputTokens > gateway.InputTokens ||
            entry.OutputTokens <= 0 || entry.OutputTokens > gateway.OutputTokens ||
            entry.Intent is not { Version: 1, Operation: "authorize-single-use-native-inference", Scope: { } scope } intent ||
            scope.Dispatch != dispatch.Dispatch || scope.Workspace != dispatch.Workspace || scope.Member != dispatch.Principal ||
            scope.WorkId != dispatch.Job || scope.Revision != dispatch.WorkRevision ||
            intent.Qualification != Qualification || intent.NativeEndpoint != gateway.Evidence.Native!.Endpoint.AbsoluteUri ||
            intent.Model != dispatch.Model || intent.PriceVersion != gateway.PriceVersion || intent.Currency != "USD" ||
            intent.Funding != gateway.Evidence.Funding || intent.Maximum <= 0 || intent.Maximum > gateway.MaximumUsd ||
            intent.MaximumRequests != 1 || intent.MaximumInputBytes != gateway.InputBytes ||
            intent.MaximumInputTokens != gateway.InputTokens || intent.MaximumOutputTokens != gateway.OutputTokens ||
            intent.MaximumOutputBytes != gateway.OutputBytes ||
            NativeInstrumentExecution.VerifyAttestation<NativeInstrumentExecution.FinalCharge>(entry.Debit,
                gateway.Evidence.InstrumentPublicKey!) is not { } debit ||
            !NativeInstrumentExecution.MatchesFinal(debit, intent, entry.Instrument, NativeInstrumentExecution.Fingerprint(intent)))
            return null;

        var route = gateway.Evidence.Native!;
        var countExpected = route.RequireInputTokenCount;
        if (countExpected
            ? intent.CountTokensEndpoint != route.CountTokensEndpoint.AbsoluteUri ||
                entry.CountedInputTokens is not { } count || count <= 0 || count > gateway.InputTokens
            : intent.CountTokensEndpoint is not null || entry.CountedInputTokens is not null)
            return null;
        var terminal = countExpected && entry.CountedInputTokens != entry.InputTokens
            ? ProviderTerminalOutcome.Failed : ProviderTerminalOutcome.Succeeded;
        var funding = dispatch.Funding == ExecutionFunding.MeteredMonetary ? ResourceKind.MonetarySpend : ResourceKind.PrepaidDebit;
        return new(dispatch, dispatch.Dispatch, terminal,
            [new(new(funding, "USD"), debit.Actual), new(new(ResourceKind.OutputTokens), entry.OutputTokens)]);
    }
}
