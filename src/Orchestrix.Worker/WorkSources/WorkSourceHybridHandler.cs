using System.Buffers;
using System.Net;
using Orchestrix.Worker.Transport;

namespace Orchestrix.Worker.WorkSources;

internal sealed class WorkSourceHybridHandler : HttpMessageHandler
{
    private static readonly HttpRequestOptionsKey<Uri> HttpsOrigin = new("Orchestrix.WorkSource.HttpsOrigin");
    private readonly Func<Uri, CancellationToken, Task<HybridCurlSource.Connection>> connect;
    private readonly HttpMessageInvoker framing;

    internal WorkSourceHybridHandler(Func<Uri, CancellationToken, Task<HybridCurlSource.Connection>> connect)
    {
        this.connect = connect;
        // Use the stock HTTP/1.1 codec on the in-process TLS plaintext stream. The only
        // connection callback opens the pinned HTTPS transport. There is no plaintext socket.
        framing = new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            Credentials = null,
            UseProxy = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.Zero,
            ActivityHeadersPropagator = null,
            MaxResponseDrainSize = 0,
            ConnectCallback = ConnectAsync
        });
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (!request.Options.TryGetValue(WorkSourceTransport.Connection, out var transport))
            throw new WorkSourceInvocationDenied();
        if (request.RequestUri is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true,
                UserInfo.Length: 0, Fragment.Length: 0 } https ||
            https.IdnHost is not ("api.github.com" or "api.atlassian.com") ||
            request.Method != HttpMethod.Get || request.Content != null ||
            request.Version != HttpVersion.Version11 || request.VersionPolicy != HttpVersionPolicy.RequestVersionExact ||
            request.Headers.Host != null || request.Headers.ConnectionClose != true)
            throw transport.RefuseHybridConnection();

        using var framingRequest = new HttpRequestMessage(HttpMethod.Get, "http://" + https.IdnHost + https.PathAndQuery)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        framingRequest.Options.Set(WorkSourceTransport.Connection, transport);
        framingRequest.Options.Set(HttpsOrigin, https);
        foreach (var header in request.Headers.NonValidated)
        {
            if (header.Key is not ("Authorization" or "User-Agent" or "Accept" or "Connection" or "X-GitHub-Api-Version") ||
                !framingRequest.Headers.TryAddWithoutValidation(header.Key, header.Value))
                throw transport.RefuseHybridConnection();
        }

        try
        {
            var response = await framing.SendAsync(framingRequest, token).ConfigureAwait(false);
            response.RequestMessage = request;
            return response;
        }
        catch (Exception failure) when (transport.WriteStarted && transport.Denial == null &&
            failure is HttpRequestException or IOException or OperationCanceledException)
        {
            throw new WorkSourceInvocationUnconfirmed(failure);
        }
    }

    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var request = context.InitialRequestMessage;
        if (!request.Options.TryGetValue(WorkSourceTransport.Connection, out var transport))
            throw new WorkSourceInvocationDenied();
        if (!request.Options.TryGetValue(HttpsOrigin, out var https) || context.DnsEndPoint.Host != https.IdnHost ||
            context.DnsEndPoint.Port != 80)
            throw transport.RefuseHybridConnection();
        transport.BeginHybridConnection();
        HybridCurlSource.Connection connection;
        try { connection = await connect(https, token).ConfigureAwait(false); }
        catch (HttpRequestException) { throw transport.RefuseHybridConnection(); }
        try
        {
            token.ThrowIfCancellationRequested();
            transport.Arm();
            return new GuardedCurlStream(connection, transport);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) framing.Dispose();
        base.Dispose(disposing);
    }

    private sealed class GuardedCurlStream(HybridCurlSource.Connection connection, WorkSourceTransport transport) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            ReadAsync(buffer.AsMemory(offset, count), token).AsTask();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            connection.ReceiveAsync(buffer, token);

        public override void Write(byte[] buffer, int offset, int count) =>
            WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            WriteAsync(buffer.AsMemory(offset, count), token).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            if (buffer.IsEmpty) return;
            var bytes = ArrayPool<byte>.Shared.Rent(buffer.Length);
            try
            {
                buffer.Span.CopyTo(bytes);
                await transport.WriteRecordAsync(buffer, _ => connection.TrySend(bytes, buffer.Length), Dispose, token)
                    .ConfigureAwait(false);
            }
            finally { ArrayPool<byte>.Shared.Return(bytes, clearArray: true); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) connection.Dispose();
            base.Dispose(disposing);
        }
    }
}
