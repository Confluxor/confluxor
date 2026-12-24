using System.Diagnostics;
using System.Net;
using Confluxor.Worker.Transport;

/// <summary>Isolated loopback checks of the configured native transfer bound. Driven by subscription_timed_transfer_fixture.py.</summary>
internal static class SubscriptionTimedTransferChecks
{
    /// <summary>Sends one body of an exact size through the pinned bridge. Zero as the maximum keeps the transport's default.</summary>
    internal static async Task RequestBound(string address, string root, string crls, int bytes, int maximum, string expected)
    {
        var endpoint = new Uri(address);
        if (endpoint.Scheme != "https" || endpoint.Host != "localhost" || expected is not ("pass" or "refused" or "unsupported"))
            throw new Exception("Invalid isolated request bound fixture input.");
        var bridge = HybridCurlTransport.RequireConfigured();
        HttpMessageHandler handler;
        try
        {
            handler = maximum == 0
                ? bridge.HandlerWithRevocation(uri => uri == endpoint, File.ReadAllBytes(root), File.ReadAllBytes(crls), 64 * 1024, 900)
                : bridge.HandlerWithRevocation(uri => uri == endpoint, File.ReadAllBytes(root), File.ReadAllBytes(crls), 64 * 1024, 900, maximum);
        }
        catch (InvalidOperationException) when (expected == "unsupported")
        {
            Console.WriteLine($"PASS a request bound of {maximum} bytes is refused");
            return;
        }
        if (expected == "unsupported") throw new Exception("An unsupported request bound was accepted.");
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        var body = new byte[bytes];
        for (var index = 0; index < bytes; index++) body[index] = (byte)('a' + index % 23);
        try
        {
            using var response = await client.PostAsync(endpoint, new ByteArrayContent(body));
            var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(body));
            if (expected != "pass" || response.StatusCode != HttpStatusCode.OK || await response.Content.ReadAsStringAsync() != digest)
                throw new Exception("The peer did not receive the exact request body.");
            Console.WriteLine($"PASS the peer received all {bytes} request bytes");
        }
        catch (HttpRequestException) when (expected == "refused")
        {
            Console.WriteLine($"PASS a {bytes}-byte request is refused before any connection");
        }
    }

    internal static async Task Fixture(string address, string root, string crls, string seconds, string expected)
    {
        var endpoint = new Uri(address);
        if (endpoint.Scheme != "https" || endpoint.Host != "localhost" || !int.TryParse(seconds, out var bound) ||
            expected is not ("pass" or "native-deadline" or "cancelled-after-bytes" or "refused"))
            throw new Exception("Invalid isolated timed transfer fixture input.");
        var bridge = HybridCurlTransport.RequireConfigured();
        HttpMessageHandler handler;
        try
        {
            handler = bridge.HandlerWithRevocation(uri => uri == endpoint, File.ReadAllBytes(root), File.ReadAllBytes(crls),
                64 * 1024, bound);
        }
        catch (InvalidOperationException) when (expected == "refused")
        {
            Console.WriteLine($"PASS the pinned library refuses a {bound} s bound it cannot apply");
            return;
        }
        if (expected == "refused") throw new Exception("An unsupported transfer bound was accepted.");
        using var owned = handler;
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        // Only the cancellation case uses a managed deadline shorter than the native bound.
        using var deadline = new CancellationTokenSource(expected == "cancelled-after-bytes" ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(30));
        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await client.GetAsync(endpoint, deadline.Token);
            if (expected != "pass" || response.StatusCode != HttpStatusCode.OK)
                throw new Exception("The fixture produced an unexpected HTTP response.");
            Console.WriteLine($"PASS a {bound} s bound completes a response after {watch.ElapsedMilliseconds} ms");
        }
        catch (HybridCurlTransport.HybridTransferException error) when (expected == "native-deadline")
        {
            if (error.NativeCode != 28 || watch.Elapsed < TimeSpan.FromSeconds(bound - 0.25) ||
                watch.Elapsed > TimeSpan.FromSeconds(bound + 3) || IObservedTransfer.Find(error) != 0)
                throw new Exception($"Unexpected native deadline outcome {error.NativeCode} after {watch.ElapsedMilliseconds} ms.");
            Console.WriteLine($"PASS the native {bound} s bound ends a silent transfer after {watch.ElapsedMilliseconds} ms");
        }
        catch (OperationCanceledException error) when (expected == "cancelled-after-bytes")
        {
            var received = IObservedTransfer.Find(error);
            if (received != 1000 || !deadline.IsCancellationRequested)
                throw new Exception($"The cancelled transfer reported {received?.ToString() ?? "no"} received bytes.");
            Console.WriteLine("PASS a cancelled transfer reports only its received byte count (1000)");
        }
    }
}
