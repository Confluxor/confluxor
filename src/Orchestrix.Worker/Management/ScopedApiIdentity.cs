using System.Collections.Immutable;

namespace Orchestrix.Worker.Management;

public enum ApiIdentityKind { User, Service }
public enum CryptoRequirement { Classical, PostQuantumRequired }
public enum CryptoEvidence { Unverified, VerifiedClassical, VerifiedPostQuantum }

public enum CryptoPolicyStatus { Unverified, Degraded, MeetsPolicy }
public sealed record ApiCryptoStatus(CryptoPolicyStatus TransportKeyEstablishment, CryptoPolicyStatus TokenSignature);

public sealed record ApiTokenPolicy(TimeSpan MaximumLifetime, CryptoRequirement Transport,
    CryptoRequirement Signature);

/// <summary>Produced only after a configured adapter verifies an access token with trusted issuer metadata.</summary>
public sealed record VerifiedApiToken(string Issuer, string Subject, string Resource,
    ImmutableArray<string> Scopes, DateTimeOffset IssuedAt, DateTimeOffset NotBefore,
    DateTimeOffset ExpiresAt, CryptoEvidence Signature);

public interface IApiIssuerAdapter
{
    string Issuer { get; }
    VerifiedApiToken? VerifyAccessToken(string bearer);
}

public sealed record ApiIdentityLink(Guid PrincipalId, ApiIdentityKind Kind);
public sealed record ApiActor(Guid PrincipalId, ApiIdentityKind Kind);

public interface IApiIdentityLinks
{
    ApiIdentityLink? FindVerified(string issuer, string subject);
    bool IsVerifiedUser(Guid principalId) => false;
}

/// <summary>
/// Post-verification policy shared by issuer adapters. Transport evidence is obtained from
/// the trusted listener for the current connection. Neither claims nor request headers supply it.
/// </summary>
public sealed class ScopedApiIdentity(IApiIdentityLinks links, ApiTokenPolicy policy, TimeProvider clock)
{
    public ApiActor? Authorize(IApiIssuerAdapter adapter, string bearer, string resource, string scope,
        ApiIdentityKind kind, CryptoEvidence transport)
    {
        if (!Meets(policy.Transport, transport) || policy.MaximumLifetime <= TimeSpan.Zero ||
            string.IsNullOrWhiteSpace(resource) || string.IsNullOrWhiteSpace(scope) || !Enum.IsDefined(kind) ||
            string.IsNullOrWhiteSpace(adapter.Issuer) || string.IsNullOrWhiteSpace(bearer))
            return null;

        var now = clock.GetUtcNow();
        var token = adapter.VerifyAccessToken(bearer);
        if (token is null || !Meets(policy.Signature, token.Signature) || token.Issuer != adapter.Issuer ||
            string.IsNullOrWhiteSpace(token.Subject) || token.Resource != resource || token.Scopes.IsDefaultOrEmpty ||
            !token.Scopes.Contains(scope, StringComparer.Ordinal) || token.IssuedAt > now || token.NotBefore > now ||
            token.ExpiresAt <= now || token.ExpiresAt - token.IssuedAt > policy.MaximumLifetime)
            return null;

        return links.FindVerified(token.Issuer, token.Subject) is { } link &&
            link.PrincipalId != Guid.Empty && link.Kind == kind ? new(link.PrincipalId, link.Kind) : null;
    }

    public ApiCryptoStatus Describe(CryptoEvidence transport, CryptoEvidence signature) =>
        new(Status(policy.Transport, transport), Status(policy.Signature, signature));

    private static CryptoPolicyStatus Status(CryptoRequirement requirement, CryptoEvidence evidence) =>
        Meets(requirement, evidence) ? CryptoPolicyStatus.MeetsPolicy :
            evidence is CryptoEvidence.VerifiedClassical or CryptoEvidence.VerifiedPostQuantum
                ? CryptoPolicyStatus.Degraded : CryptoPolicyStatus.Unverified;

    public bool IsVerifiedUser(Guid principalId) => principalId != Guid.Empty && links.IsVerifiedUser(principalId);

    private static bool Meets(CryptoRequirement requirement, CryptoEvidence evidence) => requirement switch
    {
        CryptoRequirement.Classical => evidence is CryptoEvidence.VerifiedClassical or CryptoEvidence.VerifiedPostQuantum,
        CryptoRequirement.PostQuantumRequired => evidence == CryptoEvidence.VerifiedPostQuantum,
        _ => false
    };
}
