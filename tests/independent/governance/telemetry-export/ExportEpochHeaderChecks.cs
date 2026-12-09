using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Orchestrix.Core.Observability;
using Orchestrix.Worker.Management;

[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
internal static class ExportEpochHeaderChecks
{
    internal static async Task VerifyAsync(string root, RuntimeTelemetryConfiguration configuration)
    {
        var marker = Path.Combine(root, "credential-epoch.json");
        var state = """{"version":1,"phase":"active","generation":1}"""u8.ToArray();
        File.WriteAllBytes(marker, state);
        using var coordinator = PosixPrivateStorage.OpenLockFile(root, "rotation.lock");
        var epoch = new CredentialEpochFence(marker, Convert.ToHexStringLower(SHA256.HashData(state)));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(1);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var seenHeader = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var acknowledge = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Receive()
        {
            using var peer = await listener.AcceptTcpClientAsync(timeout.Token);
            using var stream = peer.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen:true);
            var matched = false;
            for (var lineCount = 0; lineCount < 32; ++lineCount)
            {
                var line = await reader.ReadLineAsync(timeout.Token);
                if (string.IsNullOrEmpty(line)) break;
                matched |= line == "Authorization: Bearer loopback-only-synthetic-fixture";
            }
            if (!matched) throw new InvalidOperationException("Expected the fixture authorization header.");
            seenHeader.SetResult();
            await acknowledge.Task.WaitAsync(timeout.Token);
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}"u8.ToArray(), timeout.Token);
        }

        var evidence = new Evidence();
        using var wire = new FixtureLoopbackTransport(port);
        using var runtime = new RuntimeTelemetry(configuration, root, 1, null, evidence, () => [], wire,
            epoch.Current, epoch.HoldActiveEpoch);
        Task Send() => (Task)typeof(RuntimeTelemetry).GetMethod("SendAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(runtime, ["logs","rejectedLogRecords",new { resourceLogs=Array.Empty<object>() },timeout.Token])!;
        var receive = Receive();
        var sending = Send();
        try
        {
            await Task.WhenAny(seenHeader.Task, receive, sending).WaitAsync(timeout.Token);
            if (!seenHeader.Task.IsCompletedSuccessfully)
                throw new InvalidOperationException("Loopback request did not reach its authorization header.");
            using var attemptedWriter = PosixPrivateStorage.OpenLockFile(root, "rotation.lock");
            if (PosixPrivateStorage.TryLock(attemptedWriter)) throw new InvalidOperationException("Rotation passed the active request.");
            Console.WriteLine("PASS coordinator cannot withdraw after the real bearer header and before receiver acknowledgment");
        }
        finally { acknowledge.TrySetResult(); }
        await Task.WhenAll(receive, sending);
        if (evidence.Rows[^1].Outcome != GovernanceOutcome.Resolved || !PosixPrivateStorage.TryLock(coordinator))
            throw new InvalidOperationException("Failed to resolve the acknowledged request or release its epoch.");
        Console.WriteLine("PASS completed receiver acknowledgment releases the real rotation coordinator");
        try { await Send(); throw new Exception("Request passed a held writer."); }
        catch (InvalidOperationException) when (wire.Calls == 1 && evidence.Rows[^1].Outcome == GovernanceOutcome.Denied) { }
        Console.WriteLine("PASS exclusive withdrawal denies the next request before its headers or body reach the transport");
    }

    // Only the disposable receiver uses cleartext so the fixture can observe the actual HTTP header.
    private sealed class FixtureLoopbackTransport(int port) : DelegatingHandler(new SocketsHttpHandler
        { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
    {
        internal int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            if (request.RequestUri != new Uri("https://synthetic.invalid/v1/logs"))
                throw new InvalidOperationException("Unexpected receiver in synthetic test.");
            request.RequestUri = new Uri($"http://127.0.0.1:{port}/v1/logs");
            return base.SendAsync(request, token);
        }
    }
}
