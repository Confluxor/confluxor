using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Text.Json;

namespace Confluxor.CredentialGuard;

/// <summary>When ChatGPT confirmed the model, on both clocks, and for which sign-in (see <see cref="GuardSignIn.IsCurrent"/>).</summary>
internal sealed record GuardObservation(DateTimeOffset At, long Counter, int SignIn);

/// <summary>
/// Asks ChatGPT whether the kept sign-in can still use the model. It asks at most once in 15 seconds, and all waiting
/// requests share the answer. After failures it waits longer.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class GuardModelCheck(GuardSignIn signIn, string model, TimeProvider clock, Func<HttpMessageHandler>? transport = null)
{
    internal static readonly Uri Address = new("https://api.openai.com/v1/models");
    private const int MaximumAnswer = 1024 * 1024;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Between = TimeSpan.FromSeconds(15), LongestWait = TimeSpan.FromMinutes(5);
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };

    private sealed record Attempt(DateTimeOffset Began, long BeganCounter, int SignIn, TimeSpan Wait, GuardObservation? Confirmed);

    private readonly Lock gate = new();
    private Task<Attempt>? running;
    private Attempt? last;

    /// <summary>When ChatGPT last confirmed the model for the present sign-in, or null when it did not.</summary>
    internal async Task<GuardObservation?> ObserveAsync(CancellationToken token)
    {
        Task<Attempt> mine;
        lock (gate)
        {
            if (running is null or { IsCompleted: true })
            {
                if (last is not null && !Due(last)) return Usable(last);
                running = Ask(last); // No caller owns the shared check, so none can cancel it. It has its own limit.
            }
            mine = running;
        }
        return Usable(await mine.WaitAsync(token));
    }

    // Two clocks, because the wall clock can be set back and the elapsed-time counter stands still while a Mac sleeps.
    private bool Due(Attempt attempt)
    {
        var wait = signIn.IsCurrent(attempt.SignIn) ? attempt.Wait : Between; // A new sign-in does not inherit a long wait.
        return clock.GetUtcNow() - attempt.Began >= wait || clock.GetElapsedTime(attempt.BeganCounter) >= wait;
    }

    private GuardObservation? Usable(Attempt attempt) =>
        attempt.Confirmed?.At <= clock.GetUtcNow() && signIn.IsCurrent(attempt.SignIn) ? attempt.Confirmed : null;

    private async Task<Attempt> Ask(Attempt? before)
    {
        await Task.Yield();
        // Renewing the token is not cancelled when the guard stops, because its answer would be lost.
        var current = await signIn.CurrentAsync();
        var (began, counter) = (clock.GetUtcNow(), clock.GetTimestamp());
        if (current is not var (session, change)) return new(began, counter, 0, TimeSpan.Zero, null);
        var confirmed = await Confirmed(session) ? new GuardObservation(clock.GetUtcNow(), clock.GetTimestamp(), change) : null;
        var wait = confirmed is null && before is { Confirmed: null } && before.SignIn == change ? before.Wait * 2 : Between;
        var attempt = new Attempt(began, counter, change, wait < LongestWait ? wait : LongestWait, confirmed);
        lock (gate) last = attempt;
        return attempt;
    }

    private async Task<bool> Confirmed(GuardSession session)
    {
        try
        {
            using var client = new HttpClient(transport?.Invoke() ?? GuardRenewal.Transport()) { MaxResponseContentBufferSize = MaximumAnswer, Timeout = Limit };
            using var request = new HttpRequestMessage(HttpMethod.Get, Address);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
            using var response = await client.SendAsync(request);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "application/json") return false;
            using var answer = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(), Strict);
            var found = answer.RootElement.GetProperty("models").EnumerateArray().Where(entry =>
                entry.TryGetProperty("slug", out var slug) && slug.ValueKind == JsonValueKind.String && slug.GetString() == model).ToArray();
            return found is [var only] && only.GetProperty("visibility").GetString() == "list";
        }
        catch (Exception) { return false; } // Only a clear yes counts.
    }
}
