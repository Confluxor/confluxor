using Orchestrix.Core;
using Orchestrix.Core.Scheduling;

sealed class NoScheduling : IAtomicSchedulingStorage
{
    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token = default) =>
        throw new InvalidOperationException("Unexpected execution effect");
    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token = default) =>
        throw new InvalidOperationException("Unexpected scheduling read");
}

sealed class Relay(HttpClient http) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var forwarded = new HttpRequestMessage(request.Method, new Uri(http.BaseAddress!, request.RequestUri!.PathAndQuery));
        forwarded.Headers.Authorization = request.Headers.Authorization;
        if (request.Content != null)
        {
            forwarded.Content = new ByteArrayContent(await request.Content.ReadAsByteArrayAsync(token));
            forwarded.Content.Headers.ContentType = request.Content.Headers.ContentType;
        }
        return await http.SendAsync(forwarded, token);
    }
}

// Required by the shared signed gateway fixture source.
sealed class FixtureClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
