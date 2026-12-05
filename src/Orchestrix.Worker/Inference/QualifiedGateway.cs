using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core;

namespace Orchestrix.Worker.Inference;

/// <summary>Independent deployment evidence for one gateway route. V1 uses ES256 over the exact UTF-8 payload.</summary>
public sealed class QualifiedGateway
{
    internal sealed record Envelope(int Version, string Algorithm, byte[] Payload, byte[] Signature);
    internal sealed record Observation(string Fixture, string ReviewVersion, DateTimeOffset ReviewedAt, int LatencyMs,
        int TotalTokens, bool Passed);
    internal sealed record Document(int Version, string Contract, string Provider, string Model, string Funding,
        string Endpoint, string CertificateSha256, string Recipient, string Location, string Enforcement, bool Healthy, bool ModelReady,
        string AssessmentSha256, int? LocalMemoryMiB, int MaximumConcurrent,
        string PriceVersion, string Currency, decimal MaximumUsd, decimal? PrepaidBalanceUsd, int InputBytes, int InputTokens, int OutputTokens,
        int OutputBytes, DateTimeOffset VerifiedAt, DateTimeOffset StatusExpiresAt, DateTimeOffset ExpiresAt, Observation[] Observations);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8, AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };
    internal readonly Document Evidence;
    internal readonly TimeProvider Clock;
    public RouteIdentity Route { get; }
    public string EvidenceDigest { get; }
    public ExecutionFunding Funding { get; }
    public InferenceLocation Location { get; }
    public string Recipient => Evidence.Recipient;
    public string CredentialVariable => "ORCHESTRIX_GATEWAY_TOKEN_" + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(Route.ProviderId + "\n" + Endpoint.AbsoluteUri + "\n" + Evidence.CertificateSha256)));
    public decimal MaximumUsd => Evidence.MaximumUsd;
    public MonetaryApiCreditBalance? PrepaidBalance => Evidence.PrepaidBalanceUsd is { } usd && Current
        && Clock.GetUtcNow() < StatusExpiresAt ? new(usd, "USD") : null;
    public int InputBytes => Evidence.InputBytes;
    public int InputTokens => Evidence.InputTokens;
    public int OutputTokens => Evidence.OutputTokens;
    public int OutputBytes => Evidence.OutputBytes;
    public string PriceVersion => Evidence.PriceVersion;
    public DateTimeOffset VerifiedAt => Evidence.VerifiedAt;
    public DateTimeOffset ExpiresAt => Evidence.ExpiresAt;
    public DateTimeOffset StatusExpiresAt => Evidence.StatusExpiresAt;
    public RouteComparison Comparison { get; }
    internal Uri Endpoint { get; }
    internal bool Current => VerifiedAt <= Clock.GetUtcNow() && Clock.GetUtcNow() < ExpiresAt;

    private QualifiedGateway(Document evidence, string digest, ExecutionFunding funding, InferenceLocation location,
        Uri endpoint, TimeProvider clock)
    {
        Evidence = evidence;
        EvidenceDigest = digest;
        Route = new(evidence.Provider, evidence.Model);
        Funding = funding;
        Location = location;
        Endpoint = endpoint;
        Clock = clock;
        Comparison = new(digest, "engineering", ExecutionMode.PureInference,
            [.. evidence.Observations.Select(o => o.Fixture)],
            [.. evidence.Observations.Select(o => new ReviewedRouteObservation(Route, o.Fixture, o.ReviewVersion,
                o.ReviewedAt, o.Passed, TimeSpan.FromMilliseconds(o.LatencyMs), o.TotalTokens))]);
    }

    public static QualifiedGateway Load(string evidencePath, string publicKeyPath, TimeProvider? clock = null)
    {
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(ReadTrustedFile(evidencePath, 32768), Json);
            var spki = ReadTrustedFile(publicKeyPath, 4096);
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(spki, out int used);
            if (envelope is not { Version: 1, Algorithm: "ES256", Signature.Length: 64, Payload.Length: > 0 and <= 16384 }
                || used != spki.Length || key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7"
                || !key.VerifyData(envelope.Payload, envelope.Signature, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                throw Invalid();
            var e = JsonSerializer.Deserialize<Document>(envelope.Payload, Json) ?? throw Invalid();
            var time = clock ?? TimeProvider.System;
            var funding = e.Funding switch
            {
                "local" => ExecutionFunding.Local, "metered" => ExecutionFunding.MeteredMonetary,
                "prepaid" => ExecutionFunding.PrepaidMonetaryCredit, _ => throw Invalid()
            };
            var location = e.Location switch
            {
                "inside" => InferenceLocation.InsideDeployment, "outside" => InferenceLocation.OutsideDeployment,
                _ => throw Invalid()
            };
            if (e.Version != 1 || e.Contract != "orchestrix-inference-v1" || !Identifier(e.Provider)
                || !e.Healthy || !e.ModelReady || !Identifier(e.Model) || !Identifier(e.PriceVersion) || !Identifier(e.Recipient)
                || e.AssessmentSha256 is not { Length: 64 } || !e.AssessmentSha256.All(char.IsAsciiHexDigit)
                || e.MaximumConcurrent is < 1 or > 1024 || e.CertificateSha256 is not { Length: 64 } || !e.CertificateSha256.All(char.IsAsciiHexDigit)
                || !Uri.TryCreate(e.Endpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme != "https"
                || endpoint.AbsoluteUri != e.Endpoint || endpoint.AbsolutePath != "/v1/dispatch"
                || endpoint.UserInfo.Length != 0 || endpoint.Fragment.Length != 0 || endpoint.Query.Length != 0
                || e.InputBytes is < 1 or > 98304 || e.InputTokens is < 1 or > 65536
                || e.OutputTokens is < 1 or > 8192 || e.OutputBytes is < 1 or > 32768 || e.Currency != "USD"
                || e.VerifiedAt > time.GetUtcNow() || e.StatusExpiresAt <= time.GetUtcNow() || e.StatusExpiresAt > e.ExpiresAt
                || e.ExpiresAt - e.VerifiedAt > TimeSpan.FromDays(30)
                || e.Observations is not { Length: >= 2 and <= 32 }
                || e.Observations.Any(o => o is null || !Identifier(o.Fixture) || !Identifier(o.ReviewVersion)
                    || !o.Passed || o.LatencyMs is <= 0 or > 30000 || o.TotalTokens is < 1 or > 73728
                    || o.ReviewedAt > e.VerifiedAt || e.VerifiedAt - o.ReviewedAt > TimeSpan.FromDays(30))
                || e.Observations.Select(o => o.Fixture).Distinct(StringComparer.Ordinal).Count() != e.Observations.Length)
                throw Invalid();
            if (funding == ExecutionFunding.PrepaidMonetaryCredit
                ? e.PrepaidBalanceUsd is null || e.PrepaidBalanceUsd < e.MaximumUsd
                : e.PrepaidBalanceUsd is not null)
                throw Invalid();
            if (funding == ExecutionFunding.Local
                ? e.Enforcement != "contained-offline-v1" || location != InferenceLocation.InsideDeployment || e.MaximumUsd != 0
                    || e.LocalMemoryMiB is not (>= 1 and <= 1048576)
                : e.Enforcement != "bounded-charge-v1" || e.MaximumUsd <= 0 || e.MaximumUsd > decimal.MaxValue / 4 || decimal.Round(e.MaximumUsd, 6) != e.MaximumUsd)
                throw Invalid();
            return new(e, Convert.ToHexString(SHA256.HashData(envelope.Payload)), funding, location, endpoint, time);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or CryptographicException or ArgumentException)
        {
            throw Invalid();
        }
    }

    public void Register(ProviderRegistry registry)
    {
        if (!Current) throw Invalid();
        var yes = CapabilitySupport.Supported;
        var no = CapabilitySupport.Unsupported;
        var monetary = MonetaryExecutionPolicy.IsMonetary(Funding);
        var capabilities = new ProviderCapabilities(Route.ProviderId,
            ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty.Add(ExecutionMode.PureInference, yes),
            no, no, yes, monetary ? yes : no, no, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
            ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty
                .Add(ToolIsolationGuarantee.BlocksAllToolExecution, yes)
                .Add(ToolIsolationGuarantee.BlocksExternalDataDisclosure, yes)
                .Add(ToolIsolationGuarantee.BlocksExternalSideEffects, yes))
        {
            Funding = Funding, InferenceLocation = Location, PolicyBoundExecution = yes,
            PerInvocationMonetaryLimit = monetary ? yes : no, PreventsAdditionalUsageCredits = yes
        };
        registry.Register(capabilities, true, ct =>
        {
            ct.ThrowIfCancellationRequested();
            if (!Current) throw Invalid();
            return Task.FromResult<IProviderCapabilitySource>(new GatewayInferenceProvider(this, capabilities));
        }, monetary ? new(Route, Funding, PriceVersion, "USD", EvidenceDigest, VerifiedAt, ExpiresAt) : null);
    }

    private static bool Identifier(string? value) => value is { Length: > 0 and <= 128 } && char.IsAsciiLetterOrDigit(value[0])
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or ':' or '/');

    private static byte[] ReadTrustedFile(string path, int maximum)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetFullPath(path) != path) throw Invalid();
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget != null || (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw Invalid();
        for (var d = file.Directory; d != null; d = d.Parent)
            if (d.LinkTarget != null || (d.Attributes & FileAttributes.ReparsePoint) != 0) throw Invalid();
        using var stream = File.OpenRead(path);
        if (stream.Length is < 1 || stream.Length > maximum) throw Invalid();
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw Invalid();
        return bytes;
    }

    private static InvalidDataException Invalid() => new("Gateway qualification is absent, expired, malformed or untrusted.");
}
