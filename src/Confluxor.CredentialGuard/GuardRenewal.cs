using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Confluxor.Worker.Inference;

namespace Confluxor.CredentialGuard;

/// <summary>
/// NotSent: OpenAI did not use the refresh token, so it may be tried again. Lost: OpenAI refused it, or may have used it
/// without a usable answer.
/// </summary>
internal enum RenewalResult { Renewed, NotSent, Lost }

/// <summary>Exchanges the refresh token for new tokens at one fixed address. The request is the same as the Worker's today.</summary>
internal static class GuardRenewal
{
    internal static readonly Uri Address = new("https://auth.openai.com/api/accounts/oauth/token");
    internal const string Resource = "https://api.openai.com/v1";
    private const int MaximumAnswer = 128 * 1024;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };

    /// <summary>
    /// The same connection rules as the Worker's direct provider connections. One handler opens one connection, because
    /// .NET would otherwise repeat a request by itself after a dropped connection.
    /// </summary>
    /// <param name="lists">Gives the issuers' lists when the system leaves revocation unknown. Without it the guard refuses.</param>
    internal static SocketsHttpHandler Transport(Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connect = null,
        Func<Uri, CancellationToken, byte[]>? lists = null)
    {
        var connections = 0;
        var handler = Rules();
        if (lists is not null) IssuerRevocationLists.Apply(handler.SslOptions, lists);
        handler.ConnectCallback = (context, token) => Interlocked.Increment(ref connections) == 1
            ? (connect ?? Connect)(context, token) : throw new IOException("A second connection was refused.");
        return handler;
    }

    private static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(context.DnsEndPoint, token);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    private static SocketsHttpHandler Rules() => new()
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false, Credentials = null,
        AutomaticDecompression = DecompressionMethods.None, MaxResponseHeadersLength = 16,
        ActivityHeadersPropagator = null, MaxResponseDrainSize = 0,
        SslOptions = new()
        {
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateChainPolicy = new()
            {
                DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.Offline,
                ApplicationPolicy = { new Oid("1.3.6.1.5.5.7.3.1") }
            }
        }
    };

    internal static async Task<(RenewalResult Result, GuardSession? Session)> SendAsync(GuardSession session, TimeProvider clock,
        Func<HttpMessageHandler> transport)
    {
        using var form = new Form(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = session.Client, ["refresh_token"] = session.RefreshToken, ["resource"] = Resource
        });
        try
        {
            using var client = new HttpClient(transport()) { MaxResponseContentBufferSize = MaximumAnswer, Timeout = Limit };
            using var response = await client.PostAsync(Address, form);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) return (RenewalResult.NotSent, null); // Turned away before use.
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "application/json")
                return (RenewalResult.Lost, null);
            using var answer = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(), Strict);
            return Read(answer.RootElement, session, clock.GetUtcNow()) is { } next ? (RenewalResult.Renewed, next) : (RenewalResult.Lost, null);
        }
        catch (Exception) // Whatever went wrong, the only question is whether the refresh token may have left.
        {
            return (form.Started ? RenewalResult.Lost : RenewalResult.NotSent, null);
        }
    }

    internal static GuardSession? Read(JsonElement answer, GuardSession prior, DateTimeOffset now)
    {
        if (!string.Equals(answer.GetProperty("token_type").GetString(), "Bearer", StringComparison.OrdinalIgnoreCase) ||
            !answer.GetProperty("expires_in").TryGetInt32(out var seconds) ||
            answer.GetProperty("access_token").GetString() is not { } access ||
            answer.GetProperty("refresh_token").GetString() is not { } refresh || refresh == prior.RefreshToken ||
            answer.GetProperty("scope").GetString() is not { } scopes)
            return null;
        var next = prior with
        {
            AccessToken = access, RefreshToken = refresh, Issued = now, Expires = now.AddSeconds(seconds),
            Scopes = scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries), Renewing = false
        };
        return next.Valid ? next : null;
    }

    /// <summary>Notes the moment when the refresh token may leave this computer. Before it, there is a verified TLS connection.</summary>
    private sealed class Form(Dictionary<string, string> fields) : FormUrlEncodedContent(fields)
    {
        private volatile bool started; // A time limit can look at it from another thread.
        internal bool Started => started;

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken token)
        {
            started = true;
            return base.SerializeToStreamAsync(stream, context, token);
        }
    }
}
