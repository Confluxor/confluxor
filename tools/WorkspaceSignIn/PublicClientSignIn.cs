using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace Confluxor.Clients;

/// <summary>Operator-pinned public client registration. Contains no client secret.</summary>
public sealed record PublicClientRegistration(Uri Issuer, Uri Discovery, Uri AuthorizationEndpoint,
    Uri TokenEndpoint, string ClientId, Uri RedirectUri, string ResourceParameter, string Resource, string Scope);

public sealed class PublicClientSignIn(PublicClientRegistration registration)
{
    public const int MaximumResponseBytes = 64 * 1024;
    private readonly string state = RandomValue();
    private readonly string verifier = RandomValue();
    private int redeemed;

    public void ValidateDiscovery(JsonElement metadata)
    {
        VerifyPinnedEndpoints();
        if (metadata.ValueKind != JsonValueKind.Object ||
            metadata.EnumerateObject().Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() !=
                metadata.EnumerateObject().Count() ||
            !Matches(metadata, "issuer", registration.Issuer) ||
            !Matches(metadata, "authorization_endpoint", registration.AuthorizationEndpoint) ||
            !Matches(metadata, "token_endpoint", registration.TokenEndpoint) ||
            !metadata.TryGetProperty("code_challenge_methods_supported", out var methods) ||
            methods.ValueKind != JsonValueKind.Array ||
            !methods.EnumerateArray().Any(method => method.ValueKind == JsonValueKind.String && method.GetString() == "S256"))
            throw new InvalidOperationException("Discovery does not meet the pinned client policy.");
    }

    public Uri AuthorizationUri()
    {
        VerifyPinnedEndpoints();
        if (!IsLoopbackRedirect(registration.RedirectUri) ||
            registration.ResourceParameter is not ("resource" or "audience") ||
            string.IsNullOrWhiteSpace(registration.ClientId) || string.IsNullOrWhiteSpace(registration.Resource) ||
            string.IsNullOrWhiteSpace(registration.Scope))
            throw new InvalidOperationException("Public client registration is invalid.");

        KeyValuePair<string, string>[] parameters =
        [
            new("response_type", "code"), new("client_id", registration.ClientId),
            new("redirect_uri", registration.RedirectUri.AbsoluteUri), new("scope", registration.Scope),
            new(registration.ResourceParameter, registration.Resource), new("state", state),
            new("code_challenge_method", "S256"),
            new("code_challenge", Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))))
        ];
        return new UriBuilder(registration.AuthorizationEndpoint)
        {
            Query = string.Join("&", parameters.Select(item =>
                Uri.EscapeDataString(item.Key) + "=" + Uri.EscapeDataString(item.Value)))
        }.Uri;
    }

    public HttpRequestMessage Redeem(Uri callback, string? returnedState, string? code)
    {
        if (callback.GetLeftPart(UriPartial.Path) != registration.RedirectUri.AbsoluteUri ||
            returnedState is null || returnedState.Length != state.Length ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(returnedState)) ||
            string.IsNullOrWhiteSpace(code) || code.Length > 4096 || !IsHttps(registration.TokenEndpoint) ||
            Interlocked.Exchange(ref redeemed, 1) != 0)
            throw new InvalidOperationException("The sign-in callback was rejected.");

        return new(HttpMethod.Post, registration.TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = registration.ClientId,
                ["redirect_uri"] = registration.RedirectUri.AbsoluteUri,
                ["code"] = code,
                ["code_verifier"] = verifier
            })
        };
    }

    public Task<string> SignInAsync(CancellationToken cancellationToken) => SignInAsync(null, cancellationToken);

    public async Task<string> SignInAsync(X509Certificate2? issuerRoot, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        var authorization = AuthorizationUri();
        using var http = CreateIssuerClient(issuerRoot);
        await VerifyIssuerAsync(http, token);

        using var listener = new HttpListener();
        listener.Prefixes.Add(registration.RedirectUri.AbsoluteUri);
        listener.Start();
        using var browser = Process.Start(new ProcessStartInfo(authorization.AbsoluteUri) { UseShellExecute = true });
        for (var attempts = 0; attempts < 8; attempts++)
        {
            var context = await listener.GetContextAsync().WaitAsync(token);
            var request = context.Request;
            HttpRequestMessage? exchange = null;
            try
            {
                if (request.HttpMethod == "GET" && request.Url is { } callback &&
                    request.QueryString.GetValues("state") is [var returnedState] &&
                    request.QueryString.GetValues("code") is [var code] &&
                    request.QueryString.GetValues("error") is null)
                    exchange = Redeem(callback, returnedState, code);
            }
            catch (InvalidOperationException)
            {
                // Invalid callbacks cannot spend the one-time exchange.
            }

            context.Response.Headers["Cache-Control"] = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.StatusCode = exchange is null ? 400 : 204;
            context.Response.Close();
            if (exchange is null) continue;
            using (exchange)
            using (var response = await http.SendAsync(exchange, token))
            {
                response.EnsureSuccessStatusCode();
                using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
                if (body.RootElement.TryGetProperty("token_type", out var type) &&
                    type.ValueKind == JsonValueKind.String &&
                    string.Equals(type.GetString(), "Bearer", StringComparison.OrdinalIgnoreCase) &&
                    body.RootElement.TryGetProperty("access_token", out var access) &&
                    access.ValueKind == JsonValueKind.String && access.GetString() is { Length: > 0 and <= 8185 } bearer)
                    return bearer;
                throw new InvalidOperationException("The issuer supplied no usable API access token.");
            }
        }
        throw new InvalidOperationException("The callback limit was exceeded.");
    }

    public async Task VerifyIssuerAsync(X509Certificate2? issuerRoot, CancellationToken cancellationToken)
    {
        using var http = CreateIssuerClient(issuerRoot);
        await VerifyIssuerAsync(http, cancellationToken);
    }

    private async Task VerifyIssuerAsync(HttpClient http, CancellationToken cancellationToken)
    {
        using var metadata = JsonDocument.Parse(await http.GetByteArrayAsync(registration.Discovery, cancellationToken));
        ValidateDiscovery(metadata.RootElement);
    }

    internal HttpClient CreateIssuerClient(X509Certificate2? issuerRoot)
    {
        VerifyPinnedEndpoints();
        if (issuerRoot is null) return CreateClient();

        var authority = registration.Issuer.GetLeftPart(UriPartial.Authority);
        if (registration.AuthorizationEndpoint.GetLeftPart(UriPartial.Authority) != authority ||
            registration.TokenEndpoint.GetLeftPart(UriPartial.Authority) != authority ||
            !issuerRoot.Extensions.OfType<X509BasicConstraintsExtension>().Any(extension => extension.CertificateAuthority))
            throw new ArgumentException("A private issuer CA requires a CA certificate and one pinned HTTPS authority.");

        return new HttpClient(new IssuerRequests(registration, PrivateHttps.CreateHandler(issuerRoot)))
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = MaximumResponseBytes
        };
    }

    private sealed class IssuerRequests(PublicClientRegistration registration, HttpMessageHandler transport) : DelegatingHandler(transport)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (!(request.Method == HttpMethod.Get && request.RequestUri == registration.Discovery ||
                request.Method == HttpMethod.Post && request.RequestUri == registration.TokenEndpoint) ||
                request.Headers.Host is not null)
                throw new InvalidOperationException("The request is outside the configured issuer endpoints.");
            return base.SendAsync(request, token);
        }
    }

    public static HttpClient CreateClient() =>
        new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = MaximumResponseBytes
        };

    private void VerifyPinnedEndpoints()
    {
        if (!IsHttps(registration.Issuer) || !IsHttps(registration.Discovery) ||
            !IsHttps(registration.AuthorizationEndpoint) || !IsHttps(registration.TokenEndpoint) ||
            registration.Issuer.GetLeftPart(UriPartial.Authority) != registration.Discovery.GetLeftPart(UriPartial.Authority))
            throw new InvalidOperationException("Public client requires pinned HTTPS endpoints.");
    }

    private static bool Matches(JsonElement metadata, string property, Uri expected) =>
        metadata.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String &&
        value.GetString() == expected.OriginalString;

    internal static bool IsHttps(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Length != 0 && uri.UserInfo.Length == 0 &&
        uri.Fragment.Length == 0 && uri.Query.Length == 0;

    private static bool IsLoopbackRedirect(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttp && uri.Host == "127.0.0.1" && uri.Port >= 1024 &&
        uri.AbsolutePath == "/callback/" && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && uri.Query.Length == 0;

    private static string RandomValue() => Encode(RandomNumberGenerator.GetBytes(32));
    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

internal static class PrivateHttps
{
    internal static SocketsHttpHandler CreateHandler(X509Certificate2 root, X509RevocationMode? revocationMode = null)
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false };
        handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            CustomTrustStore = { root },
            ApplicationPolicy = { new Oid("1.3.6.1.5.5.7.3.1") },
            DisableCertificateDownloads = true,
            RevocationMode = revocationMode ?? handler.SslOptions.CertificateRevocationCheckMode
        };
        return handler;
    }

    internal static X509Certificate2 ReadIssuerAnchor(string path)
    {
        if (!Path.IsPathFullyQualified(path) || new FileInfo(path).Length is <= 0 or > 32768)
            throw new ArgumentException("Issuer CA requires an absolute path to a bounded PEM file.");
        using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > 32768) throw new ArgumentException("Issuer CA PEM size is invalid.");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        var pem = Encoding.ASCII.GetString(bytes).Trim();
        if (file.ReadByte() != -1 || !PemEncoding.TryFind(pem, out var fields) ||
            fields.Location.GetOffsetAndLength(pem.Length) != (0, pem.Length) ||
            !pem.AsSpan()[fields.Label].SequenceEqual("CERTIFICATE"))
            throw new ArgumentException("Issuer CA must contain exactly one PEM certificate.");
        return X509Certificate2.CreateFromPem(pem);
    }
}
