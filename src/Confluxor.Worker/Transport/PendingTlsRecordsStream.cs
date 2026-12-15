using System.Net.Http;
using System.Net;
using System.Net.Sockets;

namespace Confluxor.Worker.Transport;

internal sealed class PendingTlsRecordsStream(Socket socket) : NetworkStream(socket, ownsSocket: true)
{
    internal static ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken token) =>
        ConnectAsync(context.DnsEndPoint, token);

    internal static async ValueTask<Stream> ConnectAsync(EndPoint endpoint, CancellationToken token)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(endpoint, token);
            return UsesMacNetworkFramework() ? new PendingTlsRecordsStream(socket) : new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    internal static bool UsesMacNetworkFramework()
    {
        if (!OperatingSystem.IsMacOS()) return false;
        if (AppContext.TryGetSwitch("System.Net.Security.UseNetworkFramework", out bool enabled)) return enabled;
        var value = Environment.GetEnvironmentVariable("DOTNET_SYSTEM_NET_SECURITY_USENETWORKFRAMEWORK");
        return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int count = await base.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        // Network.framework can cancel receive at TCP EOF with TLS records still queued.
        // Wait for verified TLS closure, HTTP framing, or the request deadline.
        if (count == 0 && !buffer.IsEmpty)
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        return count;
    }
}
