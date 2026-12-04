using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Orchestrix.Worker.Management;

public sealed record ApiRsaKey(string Id, string PublicKeyPem);

/// <summary>Offline RS256 access-token verification with operator-pinned issuer keys.</summary>
public abstract class OfflineRsaApiIssuer : IApiIssuerAdapter
{
    private readonly IReadOnlyDictionary<string, RSAParameters> keys;
    public string Issuer { get; }

    protected OfflineRsaApiIssuer(string issuer, IEnumerable<ApiRsaKey> publicKeys)
    {
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Query.Length != 0)
            throw new ArgumentException("An HTTPS issuer identifier is required.");
        Issuer = issuer;
        keys = publicKeys.ToDictionary(key => key.Id, key =>
        {
            if (string.IsNullOrWhiteSpace(key.Id) || !key.PublicKeyPem.TrimStart().StartsWith("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal))
                throw new ArgumentException("An identified public signing key is required.");
            using var rsa = RSA.Create();
            rsa.ImportFromPem(key.PublicKeyPem);
            if (rsa.KeySize < 2048) throw new ArgumentException("Signing keys must be at least 2048 bits.");
            return rsa.ExportParameters(false);
        }, StringComparer.Ordinal);
        if (keys.Count == 0) throw new ArgumentException("At least one signing key is required.");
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
            if (!UniqueObject(h) || Read(h, "alg") != "RS256" || h.TryGetProperty("crit", out _) ||
                h.TryGetProperty("b64", out _) || Read(h, "kid") is not { } kid || !keys.TryGetValue(kid, out var key))
                return null;
            using var rsa = RSA.Create();
            rsa.ImportParameters(key);
            if (!rsa.VerifyData(Encoding.ASCII.GetBytes(segments[0] + "." + segments[1]), Decode(segments[2]),
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                return null;

            using var payload = JsonDocument.Parse(Decode(segments[1]));
            var claims = payload.RootElement;
            if (!UniqueObject(claims) || Read(claims, "iss") != Issuer || !IsAccessToken(h, claims) ||
                Read(claims, "sub") is not { } subject || Read(claims, "scope") is not { } scopes ||
                Resource(claims) is not { } resource)
                return null;
            var issued = Timestamp(claims.GetProperty("iat"));
            var starts = claims.TryGetProperty("nbf", out var nbf) ? Timestamp(nbf) : issued;
            return new(Issuer, subject, resource, scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToImmutableArray(),
                issued, starts, Timestamp(claims.GetProperty("exp")), CryptoEvidence.VerifiedClassical);
        }
        catch (Exception error) when (error is JsonException or FormatException or ArgumentException or
            CryptographicException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    protected abstract bool IsAccessToken(JsonElement header, JsonElement claims);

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

public sealed class CognitoApiIssuer(string issuer, IEnumerable<ApiRsaKey> keys) : OfflineRsaApiIssuer(issuer, keys)
{
    protected override bool IsAccessToken(JsonElement header, JsonElement claims) => Read(claims, "token_use") == "access";
}

public sealed class Auth0ApiIssuer(string issuer, IEnumerable<ApiRsaKey> keys) : OfflineRsaApiIssuer(issuer, keys)
{
    protected override bool IsAccessToken(JsonElement header, JsonElement claims) => Read(header, "typ") == "at+jwt";
}
