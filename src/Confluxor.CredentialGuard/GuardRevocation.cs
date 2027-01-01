using System.Net;
using System.Text.Json;

namespace Confluxor.CredentialGuard;

/// <summary>
/// Ends the session at OpenAI for a sign-out. OpenAI's own description names the address, but the guard sends the refresh
/// token only to OpenAI's fixed sign-in host. Asking twice is safe, so a passing failure is tried again for a short time.
/// </summary>
internal static class GuardRevocation
{
    internal static readonly Uri Description = new(Issuer + "/.well-known/openid-configuration");
    private const string Issuer = "https://auth.openai.com";
    private const int MaximumAnswer = 128 * 1024;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10), FirstWait = TimeSpan.FromSeconds(1);
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };

    /// <summary>True only when OpenAI confirmed it. Stopping the guard ends it with <see cref="OperationCanceledException"/>.</summary>
    internal static async Task<bool> SendAsync(GuardSession session, Func<HttpMessageHandler> transport, CancellationToken stopping)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        limit.CancelAfter(Limit);
        try
        {
            for (var wait = FirstWait; ; wait *= 2)
            {
                if (await Try(session, transport, limit.Token) is { } confirmed) return confirmed;
                await Task.Delay(wait, limit.Token);
            }
        }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested) { return false; }
    }

    // Null means: try again.
    private static async Task<bool?> Try(GuardSession session, Func<HttpMessageHandler> transport, CancellationToken token)
    {
        try
        {
            using var ask = new HttpRequestMessage(HttpMethod.Get, Description);
            using var described = await Send(ask, transport, token);
            if (described.StatusCode != HttpStatusCode.OK) return Passing(described) ? null : false;
            using var description = JsonDocument.Parse(await described.Content.ReadAsByteArrayAsync(token), Strict);
            if (Address(description.RootElement) is not { } address) return false;
            using var end = new HttpRequestMessage(HttpMethod.Post, address)
            {
                Content = new FormUrlEncodedContent([new("token", session.RefreshToken), new("token_type_hint", "refresh_token"), new("client_id", session.Client)])
            };
            using var ended = await Send(end, transport, token);
            return ended.StatusCode == HttpStatusCode.OK ? true : Passing(ended) ? null : false;
        }
        catch (HttpRequestException error) when (error.HttpRequestError != HttpRequestError.ConfigurationLimitExceeded) { return null; }
        catch (Exception error) when (error is HttpRequestException or JsonException or InvalidOperationException) { return false; }
    }

    private static async Task<HttpResponseMessage> Send(HttpRequestMessage request, Func<HttpMessageHandler> transport, CancellationToken token)
    {
        using var client = new HttpClient(transport()) { MaxResponseContentBufferSize = MaximumAnswer };
        return await client.SendAsync(request, token); // The whole answer is read before the client is closed.
    }

    private static Uri? Address(JsonElement description) =>
        description.TryGetProperty("issuer", out var issuer) && issuer.GetString() == Issuer &&
        description.TryGetProperty("revocation_endpoint", out var named) && Uri.TryCreate(named.GetString(), UriKind.Absolute, out var address) &&
        address.GetLeftPart(UriPartial.Authority) == Issuer ? address : null;

    private static bool Passing(HttpResponseMessage answer) => (int)answer.StatusCode >= 500 || answer.StatusCode == HttpStatusCode.TooManyRequests;
}
