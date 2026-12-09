using System.Globalization;
using System.Security.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Connections.Features;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationManagementApi
{
    internal const string TrustRead = "installation.trust.read";

    internal sealed record TrustPolicy(int Version, string TransportRequirement, string SignatureRequirement);
    internal sealed record TrustTransport(string Source, string? KeyEstablishmentEvidence, string PolicyAssessment, string? WorkerTlsVersion);
    internal sealed record TrustAccess(string State, DateTimeOffset? ObservedAtUtc, string? Http401, string? Http403);
    internal sealed record TrustPage(int Version, TrustPolicy Policy, TrustTransport Transport, string RequestTokenSignatureAssessment,
        TrustAccess Access);

    private static TrustPage ProjectTrust(ManagementIdentity identity, HttpContext context, CryptoEvidence evidence, RuntimeTelemetry? sampler)
    {
        var (transportRequirement, signatureRequirement) = identity.CryptoRequirements;
        var workerTlsVersion = context.Features.Get<ITlsHandshakeFeature>()?.Protocol switch
        {
            SslProtocols.Tls12 => "TLS 1.2",
            SslProtocols.Tls13 => "TLS 1.3",
            _ => null
        };
        var source = context.Features.Get<HybridIngress>() is not null ? "authenticated-ingress" :
            workerTlsVersion is not null ? "worker-listener" : "unavailable";
        var sample = sampler?.Read();
        var access = sample is null
            ? new TrustAccess(sampler is null ? "unavailable" : "awaiting-sample", null, null, null)
            : new TrustAccess(DateTimeOffset.UtcNow - sample.ObservedAt > sampler!.ObservationFreshness ? "stale" : "current",
                sample.ObservedAt.ToUniversalTime(), sample.AuthenticationDenials.ToString(CultureInfo.InvariantCulture),
                sample.AuthorizationDenials.ToString(CultureInfo.InvariantCulture));
        return new(1, new(identity.PolicyVersion, transportRequirement.ToString(), signatureRequirement.ToString()),
            new(source, source == "unavailable" ? null : evidence.ToString(),
                identity.DescribeCrypto(evidence).TransportKeyEstablishment.ToString(), workerTlsVersion),
            // Entry requires a current scope with a token signature meeting the installed policy.
            nameof(CryptoPolicyStatus.MeetsPolicy), access);
    }
}
