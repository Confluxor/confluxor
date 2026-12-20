using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Confluxor.Core;

namespace Confluxor.Worker.Inference;

/// <summary>Open-source Sign in with ChatGPT. Account enrollment is an explicit operator action.</summary>
internal sealed class ChatGptRegistration
{
    internal const string Issuer = "https://auth.openai.com";
    private const string Resource = "https://api.openai.com/v1";
    internal const int ModelCatalogMaximumBytes = 1024 * 1024;
    internal const int OAuthDocumentMaximumBytes = 128 * 1024;
    internal static readonly Uri ModelsEndpoint = new(Resource + "/models");
    internal static readonly Uri TokenEndpoint = new(Issuer + "/api/accounts/oauth/token");
    internal static readonly Uri KeysEndpoint = new(Issuer + "/.well-known/jwks.json");
    internal sealed record Session(string Provider, string Model, string HostId, string IssuedClientId, string Subject,
        string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt, string[] GrantedScopes)
    {
        public override string ToString() => "ChatGPT subscription registration";
    }

    private readonly Func<Uri, HttpMessageHandler> transport;
    private readonly TimeProvider clock;
    private readonly Uri callback;
    private readonly string provider, model, host, state, nonce, verifier;
    private readonly Session? prior;
    private readonly string? issuedClient;
    private readonly DateTimeOffset expires;
    private int consumed;
    internal Uri Authorization { get; }

    internal ChatGptRegistration(NativeInferenceRoute route, Uri callback, string host, Session? prior,
        Func<Uri, HttpMessageHandler>? transport = null, TimeProvider? clock = null, string? pendingClient = null)
    {
        route.Validate();
        if (route.Protocol != NativeInferenceRoute.ChatGpt || callback.Scheme != "http" || callback.Host != "127.0.0.1" ||
            callback.Port <= 0 || callback.AbsolutePath != "/auth/callback" || callback.Query.Length + callback.Fragment.Length + callback.UserInfo.Length != 0 ||
            !host.StartsWith("urn:uuid:", StringComparison.Ordinal) || !Guid.TryParseExact(host[9..], "D", out _) ||
            prior != null && (prior.HostId != host || prior.Model != route.Model || prior.Provider != route.Id) ||
            pendingClient != null && (!IsIssuedClient(pendingClient) || prior != null && prior.IssuedClientId != pendingClient))
            throw Invalid();
        this.prior = prior;
        issuedClient = prior?.IssuedClientId ?? pendingClient;
        this.callback = callback;
        this.host = host;
        this.clock = clock ?? TimeProvider.System;
        this.transport = transport ?? NativeInferenceRoute.Transport;
        provider = route.Id;
        model = route.Model;
        expires = this.clock.GetUtcNow().AddMinutes(5);
        state = Random();
        nonce = Random();
        verifier = Random();
        var parameters = new Dictionary<string, string?>
        {
            ["client_id"] = issuedClient ?? "dynamic_agent_client", ["response_type"] = "code",
            ["code_challenge_method"] = "S256", ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["redirect_uri"] = callback.AbsoluteUri, ["ext_agent_host_id"] = host, ["resource"] = Resource,
            ["scope"] = "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct", ["state"] = state, ["nonce"] = nonce
        };
        if (issuedClient == null) parameters["agent_name_hint"] = "Confluxor";
        Authorization = new(QueryHelpers.AddQueryString(Issuer + "/api/accounts/authorize", parameters));
    }

    private Dictionary<string, Microsoft.Extensions.Primitives.StringValues>? CallbackQuery(Uri returned)
    {
        if (clock.GetUtcNow() >= expires || returned.GetLeftPart(UriPartial.Path) != callback.AbsoluteUri ||
            returned.Fragment.Length != 0 || returned.Query.Length > 8192)
            return null;
        var query = QueryHelpers.ParseQuery(returned.Query);
        if (query.Values.Any(values => values.Count != 1) ||
            !Same(query.GetValueOrDefault("state").ToString(), state))
            return null;
        if (query.TryGetValue("error", out var error))
            return !string.IsNullOrWhiteSpace(error.ToString()) && !query.ContainsKey("code") ? query : null;

        var code = query.GetValueOrDefault("code").ToString();
        var client = query.TryGetValue("client_id", out var id) ? id.ToString() : issuedClient;
        return !string.IsNullOrWhiteSpace(code) && code.Length <= 4096 && IsIssuedClient(client) &&
            (issuedClient == null || issuedClient == client) ? query : null;
    }

    internal bool AcceptsCallback(Uri returned) => CallbackQuery(returned) is not null;

    internal async Task<Session> CompleteAsync(Uri returned, CancellationToken token,
        Action<ChatGptOAuthStage>? progress = null, Action<string>? retainIssuedClient = null)
    {
        progress?.Invoke(ChatGptOAuthStage.CallbackValidation);
        if (CallbackQuery(returned) is not { } query || Interlocked.Exchange(ref consumed, 1) != 0)
            throw Invalid();
        if (query.ContainsKey("error"))
        {
            progress?.Invoke(ChatGptOAuthStage.AuthorizationResponse);
            throw Invalid();
        }
        string code = query.GetValueOrDefault("code").ToString();
        string? client = query.TryGetValue("client_id", out var id) ? id.ToString() : issuedClient;
        if (issuedClient == null && retainIssuedClient != null)
        {
            progress?.Invoke(ChatGptOAuthStage.RegistrationCustody);
            retainIssuedClient(client!);
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string,string> { ["grant_type"] = "authorization_code",
                ["client_id"] = client!, ["code"] = code, ["redirect_uri"] = callback.AbsoluteUri, ["resource"] = Resource, ["code_verifier"] = verifier })
        };
        progress?.Invoke(ChatGptOAuthStage.TokenExchange);
        using var tokens = await Fetch(request, token);
        progress?.Invoke(ChatGptOAuthStage.IdentityToken);
        var result = tokens.RootElement;
        var identity = result.GetProperty("id_token").GetString();
        if (identity is not { Length: > 0 and <= 16384 }) throw Invalid();
        using var get = new HttpRequestMessage(HttpMethod.Get, KeysEndpoint);
        progress?.Invoke(ChatGptOAuthStage.SigningKeys);
        using var keys = await Fetch(get, token);
        progress?.Invoke(ChatGptOAuthStage.IdentityToken);
        var subject = VerifyIdentity(identity, client!, keys.RootElement, progress);
        if (prior != null && subject != prior.Subject) throw Invalid();
        progress?.Invoke(ChatGptOAuthStage.GrantedPermissions);
        return ReadSession(result, client!, subject);
    }

    internal static bool RefreshDue(Session prior, DateTimeOffset now, int maximumBuildExecutionSeconds)
    {
        if (maximumBuildExecutionSeconds is < 0 or > PersonalBuildTechnicalBounds.TransportSeconds) throw Invalid();
        const int compatibilityWindowSeconds = 120;
        var lead = Math.Max(compatibilityWindowSeconds,
            maximumBuildExecutionSeconds + PersonalBuildTechnicalBounds.SettlementMarginSeconds);
        return prior.ExpiresAt - now <= TimeSpan.FromSeconds(lead);
    }

    internal async Task<Session> RefreshAsync(CancellationToken token, Action<ChatGptOAuthStage>? progress = null,
        int maximumBuildExecutionSeconds = 0)
    {
        if (prior == null || !RefreshDue(prior, clock.GetUtcNow(), maximumBuildExecutionSeconds) ||
            Interlocked.Exchange(ref consumed, 1) != 0) throw Invalid();
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string,string> { ["grant_type"] = "refresh_token",
                ["client_id"] = prior.IssuedClientId, ["refresh_token"] = prior.RefreshToken, ["resource"] = Resource })
        };
        progress?.Invoke(ChatGptOAuthStage.TokenRefresh);
        using var tokens = await Fetch(request, token);
        progress?.Invoke(ChatGptOAuthStage.GrantedPermissions);
        var next = ReadSession(tokens.RootElement, prior.IssuedClientId, prior.Subject);
        if (next.RefreshToken == prior.RefreshToken) throw Invalid();
        return next;
    }

    private Session ReadSession(JsonElement json, string client, string subject)
    {
        var access = json.GetProperty("access_token").GetString();
        var refresh = json.GetProperty("refresh_token").GetString();
        var scopes = json.GetProperty("scope").GetString()?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!string.Equals(json.GetProperty("token_type").GetString(), "Bearer", StringComparison.OrdinalIgnoreCase) ||
            !Opaque(access) || !Opaque(refresh) || scopes == null || !scopes.Contains("offline_access") ||
            !scopes.Contains("resource.invoke") || !scopes.Contains("chatgpt.tokens.use.direct") ||
            !json.GetProperty("expires_in").TryGetInt32(out int seconds) || seconds is < 1 or > 86400) throw Invalid();
        return new(provider, model, host, client, subject, access!, refresh!, clock.GetUtcNow().AddSeconds(seconds), scopes);
    }

    private string VerifyIdentity(string compact, string client, JsonElement jwks, Action<ChatGptOAuthStage>? progress)
    {
        var parts = compact.Split('.');
        if (parts.Length != 3) throw Invalid();
        progress?.Invoke(ChatGptOAuthStage.IdentityTokenHeader);
        using var header = JsonDocument.Parse(WebEncoders.Base64UrlDecode(parts[0]), Strict);
        var h = header.RootElement;
        if (h.GetProperty("alg").GetString() != "RS256" || h.TryGetProperty("crit", out _) || h.TryGetProperty("b64", out _) ||
            !Label(h.GetProperty("kid").GetString())) throw Invalid();
        progress?.Invoke(ChatGptOAuthStage.IdentityTokenKey);
        var list = jwks.GetProperty("keys");
        if (list.GetArrayLength() is < 1 or > 64) throw Invalid();
        var matches = list.EnumerateArray().Where(k => k.TryGetProperty("kid", out var v) && v.GetString() == h.GetProperty("kid").GetString()).ToArray();
        if (matches.Length != 1) throw Invalid();
        var key = matches[0];
        if (key.GetProperty("kty").GetString() != "RSA" || key.TryGetProperty("use", out var use) && use.GetString() != "sig" ||
            key.TryGetProperty("alg", out var alg) && alg.GetString() != "RS256") throw Invalid();
        using var rsa = RSA.Create();
        rsa.ImportParameters(new() { Modulus = WebEncoders.Base64UrlDecode(key.GetProperty("n").GetString()!),
            Exponent = WebEncoders.Base64UrlDecode(key.GetProperty("e").GetString()!) });
        progress?.Invoke(ChatGptOAuthStage.IdentityTokenSignature);
        if (rsa.KeySize is < 2048 or > 8192 || !rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]),
            WebEncoders.Base64UrlDecode(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) throw Invalid();
        using var claims = JsonDocument.Parse(WebEncoders.Base64UrlDecode(parts[1]), Strict);
        var body = claims.RootElement;
        progress?.Invoke(ChatGptOAuthStage.IdentityTokenIssuer);
        if (body.GetProperty("iss").GetString() != Issuer) throw Invalid();
        progress?.Invoke(ChatGptOAuthStage.IdentityTokenAudience);
        if (!HasExactAudience(body, client)) throw Invalid();
        progress?.Invoke(ChatGptOAuthStage.IdentityTokenNonce);
        if (!Same(body.GetProperty("nonce").GetString(), nonce)) throw Invalid();
        progress?.Invoke(ChatGptOAuthStage.IdentityTokenLifetime);
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (body.GetProperty("exp").GetInt64() <= now || body.GetProperty("iat").GetInt64() > now ||
            body.TryGetProperty("nbf", out var nbf) && nbf.GetInt64() > now) throw Invalid();
        progress?.Invoke(ChatGptOAuthStage.IdentityTokenSubject);
        var subject = body.GetProperty("sub").GetString();
        if (!Label(subject)) throw Invalid();
        return subject!;
    }

    internal static bool HasExactAudience(JsonElement claims, string client)
    {
        if (!claims.TryGetProperty("aud", out var audience)) return false;
        if (audience.ValueKind == JsonValueKind.Array && audience.GetArrayLength() == 1)
            audience = audience[0];
        return audience.ValueKind == JsonValueKind.String && audience.GetString() == client &&
            (!claims.TryGetProperty("azp", out var party) ||
                party.ValueKind == JsonValueKind.String && party.GetString() == client);
    }

    internal enum RegisteredModelResult { Visible, InvalidGrant, UnrecognizedCatalog, NotUniquelyListed }

    internal static async Task<RegisteredModelResult> CheckRegisteredModelAsync(Session session, TimeProvider clock,
        Func<Uri, HttpMessageHandler> transport, CancellationToken token)
    {
        if (session.ExpiresAt <= clock.GetUtcNow() || !IsIssuedClient(session.IssuedClientId) ||
            !Opaque(session.AccessToken) || session.GrantedScopes is not { } scopes ||
            !scopes.Contains("resource.invoke") || !scopes.Contains("chatgpt.tokens.use.direct"))
            return RegisteredModelResult.InvalidGrant;

        using var request = new HttpRequestMessage(HttpMethod.Get, ModelsEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        using var inventory = await Fetch(request, transport, ModelCatalogMaximumBytes, token);
        if (!inventory.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
            return RegisteredModelResult.UnrecognizedCatalog;

        var matches = models.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.Object &&
            entry.TryGetProperty("slug", out var slug) && slug.ValueKind == JsonValueKind.String &&
            slug.GetString() == session.Model).ToArray();
        if (session.ExpiresAt <= clock.GetUtcNow()) return RegisteredModelResult.InvalidGrant;
        return matches.Length == 1 &&
            matches[0].TryGetProperty("visibility", out var visibility) && visibility.ValueKind == JsonValueKind.String &&
            visibility.GetString() == "list" ? RegisteredModelResult.Visible : RegisteredModelResult.NotUniquelyListed;
    }

    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false, MaxDepth = 12 };
    private Task<JsonDocument> Fetch(HttpRequestMessage message, CancellationToken token) =>
        Fetch(message, transport, OAuthDocumentMaximumBytes, token);

    private static async Task<JsonDocument> Fetch(HttpRequestMessage message, Func<Uri, HttpMessageHandler> transport,
        int maximumBytes, CancellationToken token)
    {
        using var client = new HttpClient(transport(message.RequestUri!))
        {
            MaxResponseContentBufferSize = maximumBytes, Timeout = TimeSpan.FromSeconds(10)
        };
        using var response = await client.SendAsync(message, token);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException("The OAuth endpoint returned a non-success response.", null, response.StatusCode);
        if (response.Content.Headers.ContentType?.MediaType != "application/json") throw Invalid();
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token), Strict);
    }

    private static string Random() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    internal static bool IsIssuedClient(string? value) => Label(value) && value != "dynamic_agent_client";
    private static bool Label(string? s) => s is { Length: > 0 and <= 256 } && !s.Any(c => char.IsControl(c) || char.IsWhiteSpace(c));
    private static bool Opaque(string? s) => s is { Length: > 0 and <= 16384 } && s.All(c => c is >= '!' and <= '~');
    private static bool Same(string? a, string b) => a != null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
    internal static InvalidDataException Invalid() => new("ChatGPT registration is invalid, expired or lacks inference consent.");
}
