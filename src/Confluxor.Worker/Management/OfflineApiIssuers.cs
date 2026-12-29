using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Confluxor.Worker.Management;

public sealed record ApiRsaKey(string Id, string PublicKeyPem, string Algorithm = "RS256");

/// <summary>Offline RSA access-token verification with operator-pinned issuer keys.</summary>
public abstract class OfflineRsaApiIssuer : IApiIssuerAdapter
{
    private sealed record PinnedKey(RSAParameters Parameters, string Algorithm, RSASignaturePadding Padding);
    private readonly IReadOnlyDictionary<string, PinnedKey> keys;
    private readonly HashSet<string> allowedClients;
    private readonly IReadOnlyDictionary<string, string>? scopeMappings;
    public string Issuer { get; }
    internal bool HasKeyAliases { get; }
    internal bool ConstrainsClients => allowedClients.Count != 0;

    protected OfflineRsaApiIssuer(string issuer, IEnumerable<ApiRsaKey> publicKeys, IEnumerable<string>? clients = null,
        IReadOnlyDictionary<string, string>? scopes = null)
    {
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Query.Length != 0)
            throw new ArgumentException("An HTTPS issuer identifier is required.");
        Issuer = issuer;
        var clientIds = clients?.Take(33).ToArray() ?? [];
        allowedClients = new(clientIds, StringComparer.Ordinal);
        if (clientIds.Length > 32 || allowedClients.Count != clientIds.Length ||
            allowedClients.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 256))
            throw new ArgumentException("Invalid permitted issuer clients.");
        scopeMappings = ApiScopeMappings.Validate(scopes);
        var keyMaterial = new HashSet<string>(StringComparer.Ordinal);
        keys = publicKeys.Take(33).ToDictionary(key => key.Id, key =>
        {
            if (string.IsNullOrWhiteSpace(key.Id) || !key.PublicKeyPem.TrimStart().StartsWith("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal))
                throw new ArgumentException("An identified public signing key is required.");
            using var rsa = RSA.Create();
            rsa.ImportFromPem(key.PublicKeyPem);
            if (rsa.KeySize < 2048) throw new ArgumentException("Signing keys must be at least 2048 bits.");
            keyMaterial.Add(Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo()));
            var padding = key.Algorithm switch
            {
                "RS256" => RSASignaturePadding.Pkcs1,
                "PS256" => RSASignaturePadding.Pss,
                _ => throw new ArgumentException("Unsupported pinned signing algorithm.")
            };
            return new PinnedKey(rsa.ExportParameters(false), key.Algorithm, padding);
        }, StringComparer.Ordinal);
        HasKeyAliases = keyMaterial.Count != keys.Count;
        if (keys.Count is < 1 or > 32) throw new ArgumentException("Between one and 32 signing keys are required.");
    }

    internal bool RetainsSigningMaterial(OfflineRsaApiIssuer other, string keyId)
    {
        if (!other.keys.TryGetValue(keyId, out var withdrawn)) return false;
        return keys.Values.Any(candidate =>
            candidate.Parameters.Modulus.AsSpan().SequenceEqual(withdrawn.Parameters.Modulus) &&
            candidate.Parameters.Exponent.AsSpan().SequenceEqual(withdrawn.Parameters.Exponent));
    }

    public VerifiedApiToken? VerifyAccessToken(string bearer)
    {
        if (bearer.Length > 8192) return null;
        try
        {
            var segments = bearer.Split('.');
            if (segments.Length != 3) return null;
            using var header = JsonDocument.Parse(Decode(segments[0]));
            var h = header.RootElement;
            if (!UniqueObject(h) || h.TryGetProperty("crit", out _) ||
                h.TryGetProperty("b64", out _) || Read(h, "kid") is not { } kid || !keys.TryGetValue(kid, out var key) ||
                Read(h, "alg") != key.Algorithm)
                return null;
            using var rsa = RSA.Create();
            rsa.ImportParameters(key.Parameters);
            if (!rsa.VerifyData(Encoding.ASCII.GetBytes(segments[0] + "." + segments[1]), Decode(segments[2]),
                    HashAlgorithmName.SHA256, key.Padding))
                return null;

            using var payload = JsonDocument.Parse(Decode(segments[1]));
            var claims = payload.RootElement;
            if (!UniqueObject(claims) || Read(claims, "iss") != Issuer || !IsAccessToken(h, claims) ||
                (ConstrainsClients && (Client(claims) is not { } client || !allowedClients.Contains(client))) ||
                Read(claims, "sub") is not { } subject || Read(claims, "scope") is not { } scopes ||
                Resource(claims) is not { } resource)
                return null;
            var issued = Timestamp(claims.GetProperty("iat"));
            var starts = claims.TryGetProperty("nbf", out var nbf) ? Timestamp(nbf) : issued;
            var mappedScopes = scopeMappings is null
                ? scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToImmutableArray()
                : scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Where(scopeMappings.ContainsKey).Select(scope => scopeMappings[scope]).ToImmutableArray();
            return new(Issuer, subject, resource, mappedScopes,
                issued, starts, Timestamp(claims.GetProperty("exp")), CryptoEvidence.VerifiedClassical, kid)
            {
                ClientId = Client(claims),
                AuthenticationContext = Read(claims, "acr"),
                AuthenticatedAt = AuthenticationTime(claims)
            };
        }
        catch (Exception error) when (error is JsonException or FormatException or ArgumentException or
            CryptographicException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    internal IReadOnlyDictionary<string, string>? ScopeMappings => scopeMappings;

    protected abstract bool IsAccessToken(JsonElement header, JsonElement claims);

    protected virtual string? Client(JsonElement claims) => Read(claims, "client_id");

    private static string? Resource(JsonElement claims)
    {
        if (!claims.TryGetProperty("aud", out var aud)) return null;
        return aud.ValueKind switch
        {
            JsonValueKind.String => aud.GetString(),
            JsonValueKind.Array when aud.GetArrayLength() == 1 && aud[0].ValueKind == JsonValueKind.String => aud[0].GetString(),
            _ => null
        };
    }

    protected static string? Read(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    private static DateTimeOffset Timestamp(JsonElement value) => DateTimeOffset.FromUnixTimeSeconds(value.GetInt64());

    private static DateTimeOffset? AuthenticationTime(JsonElement claims)
    {
        if (!claims.TryGetProperty("auth_time", out var time) || time.ValueKind != JsonValueKind.Number ||
            !time.TryGetInt64(out var seconds) || seconds is < -62135596800 or > 253402300799) return null;
        return DateTimeOffset.FromUnixTimeSeconds(seconds);
    }

    private static bool UniqueObject(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        return element.EnumerateObject().All(property => names.Add(property.Name));
    }

    private static byte[] Decode(string value)
    {
        if (value.Length == 0 || value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            throw new FormatException();
        return Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/').PadRight((value.Length + 3) / 4 * 4, '='));
    }
}

public sealed class CognitoApiIssuer(string issuer, IEnumerable<ApiRsaKey> keys, IEnumerable<string>? clients = null,
    IReadOnlyDictionary<string, string>? scopes = null)
    : OfflineRsaApiIssuer(issuer, keys, clients, scopes)
{
    protected override bool IsAccessToken(JsonElement header, JsonElement claims) => Read(claims, "token_use") == "access";
}

public sealed class Auth0ApiIssuer(string issuer, IEnumerable<ApiRsaKey> keys, IEnumerable<string>? clients = null,
    IReadOnlyDictionary<string, string>? scopes = null)
    : OfflineRsaApiIssuer(issuer, keys, clients, scopes)
{
    protected override bool IsAccessToken(JsonElement header, JsonElement claims) => Read(header, "typ") == "at+jwt";

    protected override string? Client(JsonElement claims)
    {
        var client = Read(claims, "client_id");
        var party = Read(claims, "azp");
        if ((client is null && claims.TryGetProperty("client_id", out _)) ||
            (party is null && claims.TryGetProperty("azp", out _)))
            return null;
        return client is not null && party is not null && client != party ? null : client ?? party;
    }
}

internal static class ApiScopeMappings
{
    internal const int MaximumEntries = 32;
    internal const int MaximumScopeLength = 2048;

    private static readonly HashSet<string> KnownConfluxorScopes = new(StringComparer.Ordinal)
    {
        "governance:exception", "identity:read", "installation:bootstrap", "platform:configuration:activate",
        "platform:configuration:plan", "platform:configuration:read", "platform:configuration:rollback",
        "platform:configuration:stage", "platform:credentials:read", "platform:credentials:validate",
        "platform:credentials:verify-custody", "platform:engineering:activate", "platform:engineering:read",
        "platform:engineering:rollback", "platform:engineering:stage", "platform:execution:manage",
        "platform:execution:read", "platform:finance:allocations:manage", "platform:finance:allocations:read",
        "platform:finance:manage", "platform:finance:read", "platform:finance:reconcile",
        "platform:governance:exceptions:read", "platform:governance:read", "platform:incidents:read",
        "platform:infrastructure:read", "platform:observe", "platform:providers:configure",
        "platform:providers:discover", "platform:providers:read", "platform:providers:registration:manage",
        "platform:providers:registration:read", "platform:queue:read", "platform:recovery:read",
        "platform:routing:manage", "platform:routing:read", "platform:telemetry:deliveries:read",
        "platform:telemetry:drift:read", "platform:telemetry:profiles:manage",
        "platform:telemetry:profiles:read", "platform:telemetry:quality:read", "platform:trust:read",
        "platform:workspace-providers:manage", "platform:workspaces:create", "platform:workspace-governance:delegate",
        "question:answer", "question:assign", "question:read", "question:supersede", "report:read", "report:write",
        "service:identify", "workflow:approve-publication", "workflow:review", "workflow:run",
        "workspace:admin", "workspace:delegations:manage", "workspace:governance:read", "workspace:join",
        "workspace:providers:read", "workspace:routing:manage", "workspace:read"
    };

    internal static IReadOnlyDictionary<string, string>? Validate(IReadOnlyDictionary<string, string>? scopes)
    {
        if (scopes is null) return null;
        if (scopes.Count > MaximumEntries)
            throw new ArgumentException("Issuer scope mappings cannot contain more than 32 entries.");

        var targets = new HashSet<string>(StringComparer.Ordinal);
        var result = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var (providerScope, confluxorScope) in scopes)
        {
            if (!Valid(providerScope) || !Valid(confluxorScope))
                throw new ArgumentException("Issuer scope mappings must use non-empty, bounded scope names without whitespace or control characters.");
            if (!KnownConfluxorScopes.Contains(confluxorScope))
                throw new ArgumentException("Issuer scope mapping targets an unknown Confluxor scope.");
            if (!targets.Add(confluxorScope))
                throw new ArgumentException("Issuer scope mappings must have unique Confluxor scope targets.");
            result.Add(providerScope, confluxorScope);
        }
        return result.ToImmutable();
    }

    /// <summary>Registrations keep the provider's own scope names; each one must be a key of the issuer map.</summary>
    internal static void RequireMapped(string providerScopes, IReadOnlyDictionary<string, string> mapping)
    {
        if (providerScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(scope => !mapping.ContainsKey(scope)))
            throw new InvalidOperationException("Portal registration requests a provider scope absent from its issuer mapping.");
    }

    /// <summary>Finds the provider name for a Confluxor scope that the Worker requests itself.</summary>
    internal static string ToProviderScope(string confluxorScope, IReadOnlyDictionary<string, string> mapping) =>
        mapping.FirstOrDefault(pair => pair.Value == confluxorScope).Key ??
            throw new InvalidOperationException($"The issuer scope mapping must include a provider scope for {confluxorScope}.");

    private static bool Valid(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= MaximumScopeLength &&
        !value.Any(character => char.IsWhiteSpace(character) || char.IsControl(character));
}
