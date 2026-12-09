using System.Buffers;
using System.Runtime.InteropServices;

namespace Orchestrix.Worker.Transport;

/// <summary>The optional split ABI uses the same verified libcurl/OpenSSL library as the gateway.</summary>
internal sealed class HybridCurlSource
{
    private readonly Open open;
    private readonly Io send;
    private readonly Io receive;
    private readonly Close close;

    private HybridCurlSource(IntPtr open, IntPtr send, IntPtr receive, IntPtr close)
    {
        this.open = Marshal.GetDelegateForFunctionPointer<Open>(open);
        this.send = Marshal.GetDelegateForFunctionPointer<Io>(send);
        this.receive = Marshal.GetDelegateForFunctionPointer<Io>(receive);
        this.close = Marshal.GetDelegateForFunctionPointer<Close>(close);
    }

    internal static HybridCurlSource? TryLoad(IntPtr library)
    {
        // Older approved gateway artifacts have neither the new connection owner nor a send path.
        if (!NativeLibrary.TryGetExport(library, "ox_curl_source_open_v1", out var open) ||
            !NativeLibrary.TryGetExport(library, "ox_curl_source_send_v1", out var send) ||
            !NativeLibrary.TryGetExport(library, "ox_curl_source_receive_v1", out var receive) ||
            !NativeLibrary.TryGetExport(library, "ox_curl_source_close_v1", out var close))
            return null;
        return new(open, send, receive, close);
    }

    internal Task<Connection> ConnectAsync(Uri endpoint, CancellationToken token) =>
        ConnectAsync(endpoint, token, null, null);

    // The disposable peer can supply its private root and a loopback address for the same HTTPS name.
    // Stock connector composition never supplies either argument.
    internal Task<Connection> ConnectAsync(Uri endpoint, CancellationToken token, byte[]? fixturePem, string? fixtureDestination) =>
        Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var handle = open(endpoint.GetLeftPart(UriPartial.Authority), fixturePem, fixturePem?.Length ?? 0,
                fixtureDestination, () => token.IsCancellationRequested ? 1 : 0);
            if (handle == IntPtr.Zero)
            {
                token.ThrowIfCancellationRequested();
                throw new HttpRequestException("Source HTTPS peer did not satisfy the hybrid transport policy.");
            }
            if (token.IsCancellationRequested)
            {
                close(handle);
                token.ThrowIfCancellationRequested();
            }
            return new Connection(this, handle);
        }, token);

    internal sealed class Connection : IDisposable
    {
        private readonly HybridCurlSource source;
        private readonly object sync = new();
        private IntPtr handle;

        internal Connection(HybridCurlSource source, IntPtr handle) => (this.source, this.handle) = (source, handle);

        // Never wait inside the scheduler writer for another user of the easy handle.
        internal int TrySend(byte[] buffer, int length)
        {
            if (!Monitor.TryEnter(sync)) return -1;
            try
            {
                ObjectDisposedException.ThrowIf(handle == IntPtr.Zero, this);
                return source.send(handle, buffer, length);
            }
            finally { Monitor.Exit(sync); }
        }

        internal async ValueTask<int> ReceiveAsync(Memory<byte> buffer, CancellationToken token)
        {
            if (buffer.IsEmpty) return 0;
            var length = Math.Min(buffer.Length, 16 * 1024);
            var bytes = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                while (true)
                {
                    int read;
                    lock (sync)
                    {
                        token.ThrowIfCancellationRequested();
                        ObjectDisposedException.ThrowIf(handle == IntPtr.Zero, this);
                        read = source.receive(handle, bytes, length);
                    }
                    if (read >= 0 && read <= length)
                    {
                        bytes.AsSpan(0, read).CopyTo(buffer.Span);
                        return read;
                    }
                    if (read != -2) throw new IOException("The source HTTPS connection failed while receiving.");
                    await Task.Delay(10, token).ConfigureAwait(false);
                }
            }
            finally { ArrayPool<byte>.Shared.Return(bytes, clearArray: true); }
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (handle == IntPtr.Zero) return;
                source.close(handle);
                handle = IntPtr.Zero;
            }
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr Open([MarshalAs(UnmanagedType.LPUTF8Str)] string origin, byte[]? root, int rootLength,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? fixtureDestination, Cancel cancel);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Cancel();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Io(IntPtr connection, [In, Out] byte[] bytes, int length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Close(IntPtr connection);
}
