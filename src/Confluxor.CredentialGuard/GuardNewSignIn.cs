using System.Buffers.Text;
using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Confluxor.CredentialGuard;

internal enum NewSignInResult { Done, Failed, AnotherAccount, Declined, Ignored } // Ignored: no answer to an open sign-in.

/// <summary>
/// Signs in with ChatGPT: the address for the browser, the exchange of the returned code, and the check of the returned
/// identity. The steps are the same as the Worker's today, but the secrets never leave the guard.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class GuardNewSignIn(GuardSignIn kept, TimeProvider clock, Func<HttpMessageHandler>? transport = null)
{
    internal static readonly Uri Keys = new(Issuer + "/.well-known/jwks.json");
    private const string Issuer = "https://auth.openai.com";
    private const string FirstClient = "dynamic_agent_client"; // OpenAI replaces it with this installation's own client.
    private const string Scopes = "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct";
    private const int MaximumAnswer = 128 * 1024;
    private static readonly TimeSpan Life = TimeSpan.FromMinutes(5), Limit = TimeSpan.FromSeconds(10);
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };

    private sealed record Pending(string Host, string? Client, int Change, string Callback, string State, string Nonce, string Verifier, DateTimeOffset Began, long Counter);

    private readonly Lock gate = new();
    private Pending? pending;

    /// <summary>Starts a sign-in and replaces an unfinished one. Returns the address for the owner's browser.</summary>
    internal Uri Begin(int port)
    {
        var (account, change) = kept.Prepare();
        var mine = new Pending(account.Host, account.Client, change, $"http://127.0.0.1:{port}/auth/callback",
            Random(), Random(), Random(), clock.GetUtcNow(), clock.GetTimestamp());
        lock (gate) pending = mine;
        var asked = new Dictionary<string, string>
        {
            ["client_id"] = mine.Client ?? FirstClient, ["response_type"] = "code", ["code_challenge_method"] = "S256",
            ["code_challenge"] = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(mine.Verifier))),
            ["redirect_uri"] = mine.Callback, ["ext_agent_host_id"] = mine.Host, ["resource"] = GuardRenewal.Resource,
            ["scope"] = Scopes, ["state"] = mine.State, ["nonce"] = mine.Nonce
        };
        if (mine.Client is null) asked["agent_name_hint"] = "Confluxor";
        return new(Issuer + "/api/accounts/authorize?" + string.Join('&', asked.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}")));
    }

    /// <summary>Finishes the sign-in with the address that the browser returned to.</summary>
    /// <param name="accept">Keeps the checked sign-in. Without it, the guard's own store does so directly.</param>
    internal async Task<NewSignInResult> CompleteAsync(Uri returned, Func<GuardSession, int, NewSignInResult>? accept = null)
    {
        Pending mine;
        Dictionary<string, string> answer;
        lock (gate)
        {
            // Any local program can call the return address. A wrong call must not end the owner's sign-in.
            if (pending is null || Accepted(returned, pending) is not { } fields) return NewSignInResult.Ignored;
            (mine, answer, pending) = (pending, fields, null);
        }
        if (answer.TryGetValue("error", out var error)) return error == "access_denied" ? NewSignInResult.Declined : NewSignInResult.Failed;
        // Until the identity proves it, this is only a claim: any local program that saw the link can send one. Only Accept saves it.
        var client = answer.GetValueOrDefault("client_id") ?? mine.Client!;
        try
        {
            using var exchange = new HttpRequestMessage(HttpMethod.Post, GuardRenewal.Address)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code", ["client_id"] = client, ["code"] = answer["code"],
                    ["redirect_uri"] = mine.Callback, ["resource"] = GuardRenewal.Resource, ["code_verifier"] = mine.Verifier
                })
            };
            using var tokens = await Fetch(exchange);
            using var ask = new HttpRequestMessage(HttpMethod.Get, Keys);
            using var keys = await Fetch(ask);
            var now = clock.GetUtcNow();
            if (Identity(tokens.RootElement.GetProperty("id_token").GetString()!, client, mine.Nonce, keys.RootElement, now) is not var (subject, email))
                return NewSignInResult.Failed;
            var blank = new GuardSession(1, mine.Host, client, subject, "", "", now, now, [], Email: email);
            return GuardRenewal.Read(tokens.RootElement, blank, now) is { } session ? (accept ?? ((next, since) => kept.Accept(next, since)))(session, mine.Change) : NewSignInResult.Failed;
        }
        catch (Exception) { return NewSignInResult.Failed; } // An answer that breaks any rule is not a sign-in.
    }

    private Dictionary<string, string>? Accepted(Uri returned, Pending mine)
    {
        if (clock.GetUtcNow() - mine.Began >= Life || clock.GetElapsedTime(mine.Counter) >= Life || returned.GetLeftPart(UriPartial.Path) != mine.Callback || returned.Fragment.Length != 0 ||
            returned.Query.Length is < 2 or > 8192)
            return null;
        var fields = new Dictionary<string, string>();
        foreach (var pair in returned.Query[1..].Split('&'))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length != 2 || !fields.TryAdd(Decode(parts[0]), Decode(parts[1]))) return null;
        }
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(fields.GetValueOrDefault("state") ?? ""), Encoding.UTF8.GetBytes(mine.State)))
            return null;
        if (fields.ContainsKey("error")) return fields.ContainsKey("code") ? null : fields;
        var client = fields.GetValueOrDefault("client_id") ?? mine.Client;
        return fields.GetValueOrDefault("code") is { Length: > 0 } && client is not null && client != FirstClient &&
            GuardSession.Label(client) && (mine.Client ?? client) == client ? fields : null;
    }

    private static (string Subject, string Email)? Identity(string compact, string client, string nonce, JsonElement keys, DateTimeOffset now)
    {
        if (compact.Split('.') is not [var first, var second, var third]) return null;
        using var parsedHeader = JsonDocument.Parse(Base64Url.DecodeFromChars(first), Strict);
        var header = parsedHeader.RootElement;
        if (Text(header, "alg") != "RS256" || header.TryGetProperty("crit", out _) || header.TryGetProperty("b64", out _) ||
            Text(header, "kid") is not { Length: > 0 } name)
            return null;
        if (keys.GetProperty("keys").EnumerateArray().Where(entry => Text(entry, "kid") == name).ToArray() is not [var key] ||
            Text(key, "kty") != "RSA" || (Text(key, "use") ?? "sig") != "sig" || (Text(key, "alg") ?? "RS256") != "RS256")
            return null;
        using var rsa = RSA.Create();
        rsa.ImportParameters(new() { Modulus = Base64Url.DecodeFromChars(Text(key, "n")), Exponent = Base64Url.DecodeFromChars(Text(key, "e")) });
        if (rsa.KeySize < 2048 || !rsa.VerifyData(Encoding.ASCII.GetBytes(first + "." + second),
            Base64Url.DecodeFromChars(third), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            return null;
        using var parsedClaims = JsonDocument.Parse(Base64Url.DecodeFromChars(second), Strict);
        var claims = parsedClaims.RootElement;
        var audience = claims.GetProperty("aud");
        if (audience.ValueKind == JsonValueKind.Array && audience.GetArrayLength() == 1) audience = audience[0];
        var seconds = now.ToUnixTimeSeconds();
        // The owner confirms by this address, so OpenAI must have checked it. The subject stays what identifies the account.
        return Text(claims, "email") is { } email && claims.TryGetProperty("email_verified", out var verified) &&
            verified.ValueKind == JsonValueKind.True && Text(claims, "sub") is { } subject && Text(claims, "iss") == Issuer && audience.ValueKind == JsonValueKind.String && audience.GetString() == client &&
            (!claims.TryGetProperty("azp", out var party) || party.GetString() == client) && Text(claims, "nonce") == nonce &&
            claims.GetProperty("exp").GetInt64() > seconds && claims.GetProperty("iat").GetInt64() <= seconds &&
            (!claims.TryGetProperty("nbf", out var start) || start.GetInt64() <= seconds) ? (subject, email) : null;
    }

    private async Task<JsonDocument> Fetch(HttpRequestMessage request)
    {
        using var client = new HttpClient(transport?.Invoke() ?? GuardRenewal.Transport()) { MaxResponseContentBufferSize = MaximumAnswer, Timeout = Limit };
        using var response = await client.SendAsync(request);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "application/json")
            throw new HttpRequestException();
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(), Strict);
    }

    private static string? Text(JsonElement value, string name) => value.TryGetProperty(name, out var text) ? text.GetString() : null;
    private static string Decode(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));
    private static string Random() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
}
