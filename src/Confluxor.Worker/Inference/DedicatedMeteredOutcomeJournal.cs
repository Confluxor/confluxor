using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Workflows;

namespace Confluxor.Worker.Inference;

/// <summary>Retains committed metered usage and verifies independent debit finalization.</summary>
internal sealed class DedicatedMeteredOutcomeJournal : IProviderRetainedEngineeringOutputAuthority, IPendingMeteredComputationAuthority
{
    internal const string FinalizationOperation = "finalize-dedicated-metered-debit";
    public bool RetainsPendingComputation => policy.RetainPendingComputation;
    private const int MaximumEvidenceBytes = 65536;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal sealed record Policy(string Qualification, string FundingAuthority, string Provider, string Model,
        string PriceVersion, string Currency, long MaximumInputTokens, long MaximumOutputTokens, decimal MaximumDebit,
        string ReconciliationKeySha256, string PermitAuthorityKeySha256)
    {
        // Retention is selected only by a reviewed dedicated metered route.
        internal int MaximumOutputBytes { get; init; }
        internal bool RequiresLocalInputUpperBound { get; init; }
        internal bool RetainPendingComputation { get; init; }
    }

    internal sealed record FinalizedDebit(int Version, string Operation, ProviderDispatchBinding Dispatch,
        string PermitSha256, Guid TerminalReceipt, ProviderTerminalOutcome Outcome, long InputTokens, long OutputTokens,
        decimal Amount, string PriceVersion, string Currency);

    private sealed record ObservedUsage(int Version, ProviderDispatchBinding Dispatch, string PermitSha256,
        Guid TerminalReceipt, ProviderTerminalOutcome Outcome, long InputTokens, long OutputTokens,
        decimal ReservedUsd, string PriceVersion, string Currency)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? OutputSha256 { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? LocalInputUpperBound { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public decimal? LocalMaximumUsd { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? RequestSha256 { get; init; }
    }

    private readonly string directory;
    private readonly FileEngineeringCandidateStore artifacts;
    private readonly Policy policy;
    private readonly byte[] reconciliationPublicKey;

    internal DedicatedMeteredOutcomeJournal(string artifactDirectory, FileEngineeringCandidateStore artifacts,
        Policy policy, byte[] reconciliationPublicKey, byte[] permitAuthorityPublicKey)
    {
        if (!Path.IsPathFullyQualified(artifactDirectory) || !artifacts.PrivateDirectory() ||
            !IsDigest(policy.ReconciliationKeySha256) || !IsDigest(policy.PermitAuthorityKeySha256) ||
            string.Equals(policy.ReconciliationKeySha256, policy.PermitAuthorityKeySha256, StringComparison.OrdinalIgnoreCase) ||
            policy.Qualification is not { Length: > 0 and <= 256 } || policy.FundingAuthority is not { Length: > 0 and <= 256 } ||
            policy.Provider is not { Length: > 0 and <= 256 } || policy.Model is not { Length: > 0 and <= 256 } ||
            policy.PriceVersion is not { Length: > 0 and <= 256 } || policy.Currency != "USD" ||
            policy.MaximumInputTokens <= 0 || policy.MaximumOutputTokens <= 0 ||
            policy.MaximumDebit <= 0 || policy.MaximumOutputBytes is < 0 or > 32768 ||
            policy.RetainPendingComputation && (!policy.RequiresLocalInputUpperBound ||
                policy.Model != LocalTokenAccounting.QwenModel || policy.MaximumOutputBytes == 0) ||
            reconciliationPublicKey is not { Length: > 0 and <= 4096 } ||
            permitAuthorityPublicKey is not { Length: > 0 and <= 4096 })
            throw new ArgumentException("The dedicated metered journal requires a separately pinned reconciliation policy.");

        this.reconciliationPublicKey = (byte[])reconciliationPublicKey.Clone();
        if (CanonicalPinnedKey(this.reconciliationPublicKey, policy.ReconciliationKeySha256).AsSpan()
            .SequenceEqual(CanonicalPinnedKey((byte[])permitAuthorityPublicKey.Clone(), policy.PermitAuthorityKeySha256)))
            throw new ArgumentException("The reconciliation key and the permit authority key must be different.");

        directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(artifactDirectory));
        this.artifacts = artifacts;
        this.policy = policy;
    }

    private static byte[] CanonicalPinnedKey(byte[] encoded, string expectedSha256)
    {
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(encoded, out var consumed);
        if (consumed != encoded.Length ||
            verifier.ExportParameters(includePrivateParameters: false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(encoded)), expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The public key does not match its independently pinned ES256 identity.");
        return verifier.ExportSubjectPublicKeyInfo();
    }

    public string Qualification => policy.Qualification;

    internal async Task WriteObservedAsync(ProviderDispatchBinding dispatch, string permitSha256, Guid terminalReceipt,
        ProviderTerminalOutcome outcome, TokenUsage usage, decimal reservedUsd, CancellationToken token,
        string? response = null, int? localInputUpperBound = null, decimal? localMaximumUsd = null,
        string? requestSha256 = null)
    {
        var observed = new ObservedUsage(1, dispatch, permitSha256, terminalReceipt, outcome,
            usage.InputTokens, usage.OutputTokens, reservedUsd, policy.PriceVersion, policy.Currency)
            {
                LocalInputUpperBound = localInputUpperBound, LocalMaximumUsd = localMaximumUsd,
                RequestSha256 = policy.RetainPendingComputation ? requestSha256 : null
            };
        if (!MatchesObserved(dispatch, observed))
            throw new InvalidDataException("Observed metered usage differs from the committed dispatch policy.");

        if (outcome == ProviderTerminalOutcome.Succeeded && OutputDigest(response) is { } digest)
            observed = observed with { OutputSha256 = digest };
        await artifacts.WriteImmutableAsync(ObservationPath(dispatch.Dispatch),
            JsonSerializer.SerializeToUtf8Bytes(observed, QualifiedGateway.Json), dispatch.Dispatch,
            "stage-dedicated-metered-usage", token);

        if (observed.OutputSha256 is not null)
        {
            try
            {
                await ((IEngineeringOutputStore)artifacts).StageAsync(dispatch.Dispatch, response!, token);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // Definitive usage and the expected hash already survive a failure to stage output.
            }
        }
    }

    internal async Task WriteFinalizedAsync(ProviderDispatchBinding dispatch, QualifiedGateway.Envelope envelope,
        CancellationToken token)
    {
        // Snapshot a caller-owned mutable envelope before authenticating and publishing it.
        if (envelope is not { Payload.Length: > 0 and <= 32768, Signature.Length: 64 })
            throw new InvalidDataException("The signed debit envelope is invalid.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(envelope, QualifiedGateway.Json);
        if (await ReadObservedAsync(dispatch, token) is not { } observed || VerifyDebit(bytes, observed) is null)
            throw new InvalidDataException("Finalized debit differs from the observed metered dispatch.");

        await artifacts.WriteImmutableAsync(FinalizationPath(dispatch.Dispatch), bytes, dispatch.Dispatch,
            "stage-dedicated-metered-debit", token);
    }

    public async Task<AuthoritativeProviderOutcome?> LookupAsync(ProviderDispatchBinding dispatch, CancellationToken token)
    {
        if (await ReadObservedAsync(dispatch, token) is not { } observed ||
            await ReadVerifiedDebitAsync(observed, token) is not { } debit)
            return null;

        return new(dispatch, debit.TerminalReceipt, debit.Outcome,
            [new(new(ResourceKind.MonetarySpend, debit.Currency), debit.Amount),
             new(new(ResourceKind.OutputTokens), debit.OutputTokens)])
        {
            RetainedEngineeringOutputVerified = await ReadVerifiedOutputAsync(observed, token) is not null,
            PrivateDebit = policy.RetainPendingComputation && debit.Outcome == ProviderTerminalOutcome.Succeeded
                ? new(debit.InputTokens, debit.OutputTokens, observed.ReservedUsd, debit.Amount, debit.PriceVersion)
                : null
        };
    }

    public async Task<string?> ReadRetainedEngineeringOutputAsync(ProviderDispatchBinding dispatch, CancellationToken token)
    {
        if (await ReadObservedAsync(dispatch, token) is not { } observed ||
            await ReadVerifiedDebitAsync(observed, token) is null)
            return null;

        return await ReadVerifiedOutputAsync(observed, token);
    }

    public async Task<PendingMeteredComputation?> ReadPendingComputationAsync(ProviderDispatchBinding dispatch,
        CancellationToken token)
    {
        if (!policy.RetainPendingComputation ||
            await ReadObservedAsync(dispatch, token) is not { Outcome: ProviderTerminalOutcome.Succeeded, OutputTokens: > 0,
                RequestSha256: { } requestSha, OutputSha256: { } outputSha } observed ||
            await ReadVerifiedOutputAsync(observed, token) is null ||
            !FinalizationAbsent(InboxPath(dispatch.Dispatch)) || !FinalizationAbsent(FinalizationPath(dispatch.Dispatch)))
            return null;

        return new(dispatch, observed.TerminalReceipt, observed.PermitSha256, requestSha, outputSha,
            observed.InputTokens, observed.OutputTokens, observed.ReservedUsd, observed.PriceVersion);
    }

    public async Task<string?> ReadHeldOutputAsync(PendingMeteredComputation proof, CancellationToken token)
    {
        var response = await ((IEngineeringOutputStore)artifacts).ReadAsync(proof.Dispatch.Dispatch, token);
        return OutputDigest(response) == proof.OutputSha256 &&
            await ReadPendingComputationAsync(proof.Dispatch, token) == proof ? response : null;
    }

    private async Task<FinalizedDebit?> ReadVerifiedDebitAsync(ObservedUsage observed, CancellationToken token)
    {
        var dispatch = observed.Dispatch.Dispatch;
        var path = FinalizationPath(dispatch);
        var bytes = await artifacts.ReadArtifactAsync(path, 1, MaximumEvidenceBytes, token);
        if (policy.RetainPendingComputation && bytes is not null)
        {
            var finalized = VerifyDebit(bytes, observed);
            var inbox = InboxPath(dispatch);
            if (finalized is null || FinalizationAbsent(inbox))
                return finalized;
            var staged = await artifacts.ReadArtifactAsync(inbox, 1, MaximumEvidenceBytes, token);
            return staged is not null && VerifyDebit(staged, observed) == finalized ? finalized : null;
        }
        if (bytes is null && FinalizationAbsent(path))
        {
            var staged = await artifacts.ReadArtifactAsync(InboxPath(dispatch), 1, MaximumEvidenceBytes, token);
            bytes = await artifacts.ReadArtifactAsync(path, 1, MaximumEvidenceBytes, token);
            if (policy.RetainPendingComputation && bytes is not null)
            {
                var finalized = VerifyDebit(bytes, observed);
                return finalized is not null && staged is not null && VerifyDebit(staged, observed) == finalized ? finalized : null;
            }
            if (bytes is null && FinalizationAbsent(path))
                bytes = staged;
        }

        return bytes is null ? null : VerifyDebit(bytes, observed);
    }

    private async Task<string?> ReadVerifiedOutputAsync(ObservedUsage observed, CancellationToken token)
    {
        if (observed.Outcome != ProviderTerminalOutcome.Succeeded || !IsDigest(observed.OutputSha256))
            return null;

        var response = await ((IEngineeringOutputStore)artifacts).ReadAsync(observed.Dispatch.Dispatch, token);
        return OutputDigest(response) == observed.OutputSha256 ? response : null;
    }

    private string? OutputDigest(string? response)
    {
        if (response is null || response.Length > policy.MaximumOutputBytes || string.IsNullOrWhiteSpace(response))
            return null;
        try
        {
            var bytes = StrictUtf8.GetBytes(response);
            return bytes.Length <= policy.MaximumOutputBytes ? Convert.ToHexString(SHA256.HashData(bytes)) : null;
        }
        catch (EncoderFallbackException)
        {
            return null;
        }
    }

    // Unreadable or corrupt finalized evidence must keep the hold. Only a missing leaf
    // in the verified artifact directory allows the read-only lookup to use the inbox.
    private bool FinalizationAbsent(string path)
    {
        if (!artifacts.PrivateDirectory())
            return false;
        try
        {
            _ = File.GetAttributes(path);
            return false;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task<ObservedUsage?> ReadObservedAsync(ProviderDispatchBinding dispatch, CancellationToken token)
    {
        if (!MatchesDispatch(dispatch) ||
            await artifacts.ReadArtifactAsync(ObservationPath(dispatch.Dispatch), 1, MaximumEvidenceBytes, token) is not { } bytes)
            return null;
        try
        {
            return JsonSerializer.Deserialize<ObservedUsage>(bytes, QualifiedGateway.Json) is { } observed &&
                MatchesObserved(dispatch, observed) ? observed : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private FinalizedDebit? VerifyDebit(byte[] bytes, ObservedUsage observed)
    {
        try
        {
            var envelope = JsonSerializer.Deserialize<QualifiedGateway.Envelope>(bytes, QualifiedGateway.Json);
            return NativeInstrumentExecution.VerifyAttestation<FinalizedDebit>(envelope, reconciliationPublicKey) is
                { Version: 1, Operation: FinalizationOperation } debit &&
                debit.Dispatch == observed.Dispatch && debit.PermitSha256 == observed.PermitSha256 &&
                debit.TerminalReceipt == observed.TerminalReceipt && debit.Outcome == observed.Outcome &&
                debit.InputTokens == observed.InputTokens && debit.OutputTokens == observed.OutputTokens &&
                debit.PriceVersion == observed.PriceVersion && debit.Currency == observed.Currency &&
                debit.Amount >= 0 && debit.Amount <= (observed.LocalMaximumUsd ?? observed.ReservedUsd) &&
                (observed.LocalMaximumUsd is null || decimal.Round(debit.Amount, 6) == debit.Amount) ? debit : null;
        }
        catch (Exception error) when (error is JsonException or CryptographicException)
        {
            return null;
        }
    }

    private bool MatchesDispatch(ProviderDispatchBinding dispatch) => dispatch is not null &&
        dispatch.Workspace != Guid.Empty && dispatch.Principal != Guid.Empty && dispatch.Job != Guid.Empty &&
        dispatch.Dispatch != Guid.Empty && dispatch.LeaseEpoch > 0 &&
        dispatch.Provider == policy.Provider && dispatch.Model == policy.Model &&
        dispatch.Funding == ExecutionFunding.MeteredMonetary && dispatch.Qualification == policy.Qualification &&
        dispatch.FundingAuthority == policy.FundingAuthority && dispatch.WorkRevision is { Length: > 0 and <= 1024 } &&
        IsDigest(dispatch.ReservationDigest);

    private bool MatchesObserved(ProviderDispatchBinding dispatch, ObservedUsage observed) =>
        MatchesDispatch(dispatch) && observed.Version == 1 && observed.Dispatch == dispatch &&
        IsDigest(observed.PermitSha256) && observed.TerminalReceipt != Guid.Empty && Enum.IsDefined(observed.Outcome) &&
        (policy.RetainPendingComputation ? IsDigest(observed.RequestSha256) : observed.RequestSha256 is null) &&
        observed.InputTokens > 0 && observed.InputTokens <= policy.MaximumInputTokens &&
        (policy.RequiresLocalInputUpperBound ? observed.LocalInputUpperBound is { } bound &&
            bound >= observed.InputTokens && bound <= policy.MaximumInputTokens &&
            observed.LocalMaximumUsd is > 0 && observed.LocalMaximumUsd <= observed.ReservedUsd
            : observed.LocalInputUpperBound is null && observed.LocalMaximumUsd is null) &&
        observed.OutputTokens >= 0 && observed.OutputTokens <= policy.MaximumOutputTokens &&
        observed.ReservedUsd > 0 && observed.ReservedUsd <= policy.MaximumDebit &&
        observed.PriceVersion == policy.PriceVersion && observed.Currency == policy.Currency;

    private string ObservationPath(Guid dispatch) => Path.Combine(directory, $"{dispatch:N}.dedicated-metered-usage");
    private string FinalizationPath(Guid dispatch) => Path.Combine(directory, $"{dispatch:N}.dedicated-metered-debit");
    private string InboxPath(Guid dispatch) => Path.Combine(directory, $"{dispatch:N}.dedicated-metered-debit-inbox");
    private static bool IsDigest(string? digest) => digest is { Length: 64 } && digest.All(char.IsAsciiHexDigit);
}
