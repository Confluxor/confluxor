using System.Net.Sockets;

namespace Orchestrix.Worker.WorkSources;

// A stock source GET is assigned one HTTP/1.1 connection and cannot be replayed by the shared handler.
internal sealed class WorkSourceTransport
{
    internal static readonly HttpRequestOptionsKey<WorkSourceTransport> Connection = new("Orchestrix.WorkSource.Connection");
    private int connected;

    internal sealed class UnsupportedHybridInvocation : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            throw new WorkSourceInvocationDenied();
    }

    internal static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var request = context.InitialRequestMessage;
        if (!request.Options.TryGetValue(Connection, out var attempt) || request.Method != HttpMethod.Get ||
            request.RequestUri is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0 } uri ||
            uri.IdnHost is not ("api.github.com" or "api.atlassian.com") ||
            !string.Equals(context.DnsEndPoint.Host, uri.IdnHost, StringComparison.OrdinalIgnoreCase) ||
            context.DnsEndPoint.Port != 443 || Interlocked.Exchange(ref attempt.connected, 1) != 0)
            throw new HttpRequestException("Unexpected source HTTPS destination or connection replay.");
        token.ThrowIfCancellationRequested();
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(context.DnsEndPoint, token);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
