using System.Net.Sockets;

namespace Confluxor.CredentialGuard;

/// <summary>Carries one call's encrypted bytes between the sender and OpenAI until either side leaves or the call must end.</summary>
internal sealed class GuardTunnel(GuardCall call, Socket provider, Action released) : IDisposable
{
    internal async Task RunAsync(Socket sender, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, call.Ended);
        Task[] work = [CopyAsync(sender, provider, stop.Token), CopyAsync(provider, sender, stop.Token), call.WatchAsync(stop.Token)];
        // A TLS client does not finish sending before it has its answer, so the first end is the end of the call.
        await Task.WhenAny(work);
        var cut = !call.Current || token.IsCancellationRequested;
        await stop.CancelAsync();
        try { await Task.WhenAll(work); }
        catch (Exception error) when (error is SocketException or OperationCanceledException) { }
        if (!cut) return;
        try { provider.LingerState = new(true, 0); } // Drop what was not sent yet instead of delivering it late.
        catch (SocketException) { } // The connection is already gone.
    }

    private async Task CopyAsync(Socket from, Socket to, CancellationToken token)
    {
        var buffer = new byte[64 * 1024];
        int count;
        while ((count = await from.ReceiveAsync(buffer, token)) > 0)
            for (var sent = 0; sent < count;)
            {
                if (!call.Current) return;
                sent += await to.SendAsync(buffer.AsMemory(sent, count - sent), token);
            }
    }

    public void Dispose()
    {
        provider.Dispose();
        released();
    }
}
