using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Confluxor.Worker.Transport;

namespace Confluxor.Worker.WorkSources;

// Each request owns one connection. After the verified TLS handshake each
// application write needs a fresh source-authority decision.
internal sealed class WorkSourceTransport(WorkSourceInvocation? invocation, CancellationToken requestLifetime)
{
    internal static readonly HttpRequestOptionsKey<WorkSourceTransport> Connection = new("Confluxor.WorkSource.Connection");
    private readonly WorkSourceInvocation? authority = invocation;
    private GuardedSocketStream? socketStream;
    private HttpRequestMessage? request;
    private Exception? denial;
    private int connected;
    private int armed;
    private int writes;
    private int writtenBytes;
    private int writeStarted;
    private readonly object writeGate = new();
    private Task? pendingWrite;

    internal Exception? Denial => Volatile.Read(ref denial);
    internal bool WriteStarted => Volatile.Read(ref writeStarted) != 0;

    internal sealed class CompatibleClient(HttpMessageHandler inner) : HttpClient(inner);
    internal sealed class HybridClient(WorkSourceHybridHandler inner) : HttpClient(inner);

    internal sealed class UnsupportedHybridClient() : HttpClient(new UnsupportedHybridInvocation());

    private sealed class UnsupportedHybridInvocation : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            throw new WorkSourceInvocationDenied();
    }

    internal static ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken token) =>
        ConnectAsync(context, static (socket, destination, ct) => socket.ConnectAsync(destination, ct), token);

    internal static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context,
        Func<Socket, DnsEndPoint, CancellationToken, ValueTask> connect, CancellationToken token)
    {
        var request = context.InitialRequestMessage;
        if (!request.Options.TryGetValue(Connection, out var attempt) || attempt.authority == null ||
            request.Method != HttpMethod.Get || request.Content != null ||
            request.RequestUri is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0 } uri ||
            uri.IdnHost is not ("api.github.com" or "api.atlassian.com") ||
            !string.Equals(context.DnsEndPoint.Host, uri.IdnHost, StringComparison.OrdinalIgnoreCase) ||
            context.DnsEndPoint.Port != 443 || Interlocked.Exchange(ref attempt.connected, 1) != 0)
            throw new HttpRequestException("Unexpected source HTTPS destination or connection replay.");
        token.ThrowIfCancellationRequested();
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await connect(socket, context.DnsEndPoint, token);
            attempt.request = request;
            return attempt.socketStream = new GuardedSocketStream(socket, attempt);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal static ValueTask<Stream> AuthorizePlaintextAsync(SocketsHttpPlaintextStreamFilterContext context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var request = context.InitialRequestMessage;
        if (!request.Options.TryGetValue(Connection, out var attempt) || !ReferenceEquals(attempt.request, request) ||
            context.NegotiatedHttpVersion != HttpVersion.Version11 || attempt.socketStream is null)
            throw new WorkSourceInvocationDenied();
        attempt.Arm();
        return ValueTask.FromResult(context.PlaintextStream);
    }

    internal bool Armed => Volatile.Read(ref armed) == 1;

    internal void BeginHybridConnection()
    {
        if (authority == null || Interlocked.Exchange(ref connected, 1) != 0)
            throw RefuseHybridConnection();
    }

    internal WorkSourceInvocationDenied RefuseHybridConnection()
    {
        var failure = new WorkSourceInvocationDenied();
        Interlocked.CompareExchange(ref denial, failure, null);
        return failure;
    }

    internal void Arm()
    {
        if (authority == null || Interlocked.Exchange(ref armed, 1) != 0) throw new WorkSourceInvocationDenied();
    }

    internal async ValueTask WriteRecordAsync(ReadOnlyMemory<byte> record, Func<ReadOnlyMemory<byte>, int> send,
        Action close, CancellationToken token)
    {
        ValidateRecord(record.Length, close);
        await SendRecordAsync(record, send, close, token).ConfigureAwait(false);
    }

    private void ValidateRecord(int length, Action close)
    {
        if (Armed && authority != null && Denial == null && length <= 128 * 1024 && Interlocked.Increment(ref writes) <= 16 &&
            Interlocked.Add(ref writtenBytes, length) <= 128 * 1024)
            return;
        var failure = new WorkSourceInvocationDenied();
        Interlocked.CompareExchange(ref denial, failure, null);
        close();
        throw failure;
    }

    private Task QueueMacRecord(ReadOnlySpan<byte> record, Func<ReadOnlyMemory<byte>, int> send, Action close,
        CancellationToken token)
    {
        lock (writeGate)
        {
            ValidateRecord(record.Length, close);
            var copy = record.ToArray();
            var previous = pendingWrite;
            // Network.framework can call synchronous Stream.Write from its TLS
            // callback. Opening PostgreSQL TLS on that callback stalls both
            // connections. Return after copying the bounded encrypted record
            // and transmit it only inside the existing database write fence.
            return pendingWrite = Task.Run(async () =>
            {
                try
                {
                    if (previous != null) await previous.ConfigureAwait(false);
                    await SendRecordAsync(copy, send, close, token).ConfigureAwait(false);
                }
                finally { CryptographicOperations.ZeroMemory(copy); }
            });
        }
    }

    internal async Task ConfirmRequestWriteAsync(CancellationToken token)
    {
        Task? pending;
        lock (writeGate) { pending = pendingWrite; }
        if (pending != null) await pending.WaitAsync(token).ConfigureAwait(false);
        if (Denial is { } failure) throw failure;
        if (!WriteStarted) throw new WorkSourceInvocationDenied();
    }

    private async ValueTask SendRecordAsync(ReadOnlyMemory<byte> record, Func<ReadOnlyMemory<byte>, int> send,
        Action close, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, requestLifetime);
        try
        {
            if (authority == null || Denial != null)
                throw new WorkSourceInvocationDenied();
            await authority.WriteAsync(() =>
            {
                Volatile.Write(ref writeStarted, 1);
                if (send(record) != record.Length) throw new IOException("Incomplete source HTTPS write.");
            }, lifetime.Token);
        }
        catch (Exception failure)
        {
            Interlocked.CompareExchange(ref denial, failure, null);
            close();
            throw;
        }
    }

    private sealed class GuardedSocketStream(Socket socket, WorkSourceTransport transport) : NetworkStream(socket, ownsSocket: true)
    {
        private readonly bool nativeMacTls = PendingTlsRecordsStream.UsesMacNetworkFramework();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await base.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (count == 0 && !buffer.IsEmpty && nativeMacTls)
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return count;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            transport.Armed ? nativeMacTls
                ? new(transport.QueueMacRecord(buffer.Span, Send, Dispose, cancellationToken))
                : transport.WriteRecordAsync(buffer, Send, Dispose, cancellationToken) :
                base.WriteAsync(buffer, cancellationToken);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            WriteAsync(buffer.AsMemory(offset, count), token).AsTask();

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (transport.Armed)
                Write(buffer.AsSpan(offset, count));
            else
                base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (!transport.Armed)
            {
                // NetworkStream's span overload delegates to the array overload for derived streams.
                base.Write(buffer);
                return;
            }
            if (nativeMacTls)
            {
                _ = transport.QueueMacRecord(buffer, Send, Dispose, default);
                return;
            }
            var copy = buffer.ToArray();
            try { WriteAsync(copy).AsTask().GetAwaiter().GetResult(); }
            finally { CryptographicOperations.ZeroMemory(copy); }
        }

        private int Send(ReadOnlyMemory<byte> buffer)
        {
            // The source write must not wait inside the authority writer fence.
            // Keep the socket blocking for TLS and HTTP reads; changing it for the
            // entire connection also changes the behavior of NetworkStream.Read.
            Socket.Blocking = false;
            try { return Socket.Send(buffer.Span, SocketFlags.None); }
            finally { Socket.Blocking = true; }
        }
    }
}
