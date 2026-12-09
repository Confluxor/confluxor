using System.Collections.Immutable;

namespace Orchestrix.Worker.Management;

public enum ApiIdentityKind { User, Service }
public enum CryptoRequirement { Classical, PostQuantumRequired, HybridRequired }
public enum CryptoEvidence { Unverified, VerifiedClassical, VerifiedPostQuantum, VerifiedHybrid }

public enum CryptoPolicyStatus { Unverified, Degraded, MeetsPolicy, UnsupportedPolicy }
public sealed record ApiCryptoStatus(CryptoPolicyStatus TransportKeyEstablishment, CryptoPolicyStatus TokenSignature);

public sealed record ApiTokenPolicy(TimeSpan MaximumLifetime, CryptoRequirement Transport,
    CryptoRequirement Signature, int PolicyVersion = 1, TimeSpan ClockSkew = default)
{
    public bool IsSupported => PolicyVersion == 1 && MaximumLifetime > TimeSpan.Zero &&
        MaximumLifetime <= TimeSpan.FromMinutes(15) && ClockSkew >= TimeSpan.Zero &&
        ClockSkew <= TimeSpan.FromSeconds(60) && Enum.IsDefined(Transport) && Enum.IsDefined(Signature);
}

/// <summary>Produced only after a configured adapter verifies an access token with trusted issuer metadata.</summary>
public sealed record VerifiedApiToken(string Issuer, string Subject, string Resource,
    ImmutableArray<string> Scopes, DateTimeOffset IssuedAt, DateTimeOffset NotBefore,
    DateTimeOffset ExpiresAt, CryptoEvidence Signature, string? SigningKeyId = null)
{
    public string? ClientId { get; init; }
    public string? AuthenticationContext { get; init; }
    public DateTimeOffset? AuthenticatedAt { get; init; }
}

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
public sealed class ScopedApiIdentity(IApiIdentityLinks links, ApiTokenPolicy policy, TimeProvider clock,
    Func<VerifiedApiToken, Guid, bool>? currentTrust = null)
{
    public ApiActor? Authorize(IApiIssuerAdapter adapter, string bearer, string resource, string scope,
        ApiIdentityKind kind, CryptoEvidence transport) =>
        Authorize(adapter, bearer, resource, scope, kind, transport, null);

    internal ApiActor? Authorize(IApiIssuerAdapter adapter, string bearer, string resource, string scope,
        ApiIdentityKind kind, CryptoEvidence transport, OwnerReauthentication? owner, Func<VerifiedApiToken, Guid, bool>? activatedTrust = null)
    {
        if (string.IsNullOrWhiteSpace(scope) || !Enum.IsDefined(kind)) return null;
        return Verify(adapter, bearer, resource, transport, scope, kind, owner, activatedTrust);
    }

    // This weaker check only supplies an authenticated identity to the refusal journal.
    // It never grants permission or changes an authorization result.
    internal ApiActor? AuthenticateForAudit(IApiIssuerAdapter adapter, string bearer, string resource, CryptoEvidence transport) =>
        Verify(adapter, bearer, resource, transport, null, null, null);

    private ApiActor? Verify(IApiIssuerAdapter adapter, string bearer, string resource, CryptoEvidence transport,
        string? scope, ApiIdentityKind? kind, OwnerReauthentication? owner, Func<VerifiedApiToken, Guid, bool>? activatedTrust = null)
    {
        if (!policy.IsSupported || !Meets(policy.Transport, transport) || string.IsNullOrWhiteSpace(resource) ||
            string.IsNullOrWhiteSpace(adapter.Issuer) || string.IsNullOrWhiteSpace(bearer))
            return null;

        var now = clock.GetUtcNow();
        var token = adapter.VerifyAccessToken(bearer);
        if (token is null || !Meets(policy.Signature, token.Signature) || token.Issuer != adapter.Issuer ||
            string.IsNullOrWhiteSpace(token.Subject) || token.Resource != resource || token.Scopes.IsDefaultOrEmpty ||
            scope is not null && !token.Scopes.Contains(scope, StringComparer.Ordinal) || token.IssuedAt - now > policy.ClockSkew ||
            token.NotBefore - now > policy.ClockSkew || token.ExpiresAt <= now ||
            token.ExpiresAt <= token.IssuedAt || token.ExpiresAt <= token.NotBefore ||
            token.ExpiresAt - token.IssuedAt > policy.MaximumLifetime)
            return null;

        return links.FindVerified(token.Issuer, token.Subject) is { } link &&
            link.PrincipalId != Guid.Empty && (activatedTrust?.Invoke(token, link.PrincipalId) ?? true) && (kind is null || link.Kind == kind) && (currentTrust?.Invoke(token, link.PrincipalId) ?? true)
                && (owner is null || owner.Accepts(link, token, now))
                ? new(link.PrincipalId, link.Kind) : null;
    }

    internal int PolicyVersion => policy.PolicyVersion;
    internal (CryptoRequirement Transport, CryptoRequirement Signature) CryptoRequirements => (policy.Transport, policy.Signature);

    public ApiCryptoStatus Describe(CryptoEvidence transport, CryptoEvidence signature) =>
        policy.IsSupported ? new(Status(policy.Transport, transport), Status(policy.Signature, signature)) :
            new(CryptoPolicyStatus.UnsupportedPolicy, CryptoPolicyStatus.UnsupportedPolicy);

    private static CryptoPolicyStatus Status(CryptoRequirement requirement, CryptoEvidence evidence) =>
        Meets(requirement, evidence) ? CryptoPolicyStatus.MeetsPolicy :
            evidence is CryptoEvidence.VerifiedClassical or CryptoEvidence.VerifiedPostQuantum or CryptoEvidence.VerifiedHybrid
                ? CryptoPolicyStatus.Degraded : CryptoPolicyStatus.Unverified;

    public bool IsVerifiedUser(Guid principalId) => principalId != Guid.Empty && links.IsVerifiedUser(principalId);

    private static bool Meets(CryptoRequirement requirement, CryptoEvidence evidence) => requirement switch
    {
        CryptoRequirement.Classical => evidence is CryptoEvidence.VerifiedClassical or CryptoEvidence.VerifiedPostQuantum or CryptoEvidence.VerifiedHybrid,
        CryptoRequirement.PostQuantumRequired => evidence is CryptoEvidence.VerifiedPostQuantum or CryptoEvidence.VerifiedHybrid,
        CryptoRequirement.HybridRequired => evidence == CryptoEvidence.VerifiedHybrid,
        _ => false
    };
}

/// <summary>Claims from the deployment-pinned issuer for its separately enrolled, interactive owner client.</summary>
internal sealed record OwnerReauthentication(Guid Principal, string Issuer, string Client, string Resource,
    string AuthenticationContext, int MaximumAgeSeconds)
{
    internal bool Valid(string ordinaryResource) =>
        Principal != Guid.Empty && Resource != ordinaryResource && MaximumAgeSeconds is >= 1 and <= 300 &&
        new[] { Issuer, Client, Resource, AuthenticationContext }.All(v =>
            !string.IsNullOrWhiteSpace(v) && v.Length <= 512 && !v.Any(char.IsControl));

    internal bool Accepts(ApiIdentityLink link, VerifiedApiToken token, DateTimeOffset now) =>
        link.Kind == ApiIdentityKind.User && link.PrincipalId == Principal && token.Issuer == Issuer &&
        token.Resource == Resource && token.ClientId == Client && token.AuthenticationContext == AuthenticationContext &&
        token.AuthenticatedAt is { } authenticated && authenticated <= token.IssuedAt && authenticated <= now &&
        now - authenticated <= TimeSpan.FromSeconds(MaximumAgeSeconds);
}
