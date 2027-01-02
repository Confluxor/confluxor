using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Confluxor.CredentialGuard;

/// <summary>
/// Waits on this computer for the browser to come back from OpenAI. Any local program can call this address, so a wrong
/// call changes nothing, and one that says nothing does not hold up the browser.
/// </summary>
internal sealed class GuardReturn : IDisposable
{
    internal static readonly TimeSpan Life = TimeSpan.FromMinutes(5);
    private const int MaximumRequest = 16 * 1024, Connections = 16;
    private static readonly TimeSpan MessageLimit = TimeSpan.FromSeconds(5);

    private readonly TcpListener listener = new(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
    private readonly CancellationTokenSource ended = new(Life);
    private readonly SemaphoreSlim places = new(Connections);

    internal int Port { get; }

    internal GuardReturn()
    {
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>Hands every returned address to the given step, until <see cref="Dispose"/> or the end of its life.</summary>
    internal async Task RunAsync(Func<Uri, Task<NewSignInResult>> complete)
    {
        try
        {
            while (true)
            {
                await places.WaitAsync(ended.Token);
                _ = Serve(await listener.AcceptSocketAsync(ended.Token), complete);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException) { }
        finally { listener.Dispose(); }
    }

    private async Task Serve(Socket connection, Func<Uri, Task<NewSignInResult>> complete)
    {
        try
        {
            await using var stream = new NetworkStream(connection, ownsSocket: true);
            Uri? returned;
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ended.Token))
            {
                limit.CancelAfter(MessageLimit);
                returned = await Read(stream, limit.Token);
            }
            // The answer still goes out when the sign-in has just ended.
            var result = returned is null ? NewSignInResult.Ignored : await complete(returned);
            using var answer = new CancellationTokenSource(MessageLimit);
            await stream.WriteAsync(Page(result), answer.Token);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or SocketException) { }
        finally { places.Release(); }
    }

    private async Task<Uri?> Read(Stream stream, CancellationToken token)
    {
        var request = new byte[MaximumRequest];
        var length = 0;
        while (request.AsSpan(0, length).IndexOf("\r\n\r\n"u8) < 0)
        {
            if (length == request.Length) return null;
            var count = await stream.ReadAsync(request.AsMemory(length), token);
            if (count == 0) return null;
            length += count;
        }
        var line = Encoding.Latin1.GetString(request, 0, request.AsSpan(0, length).IndexOf("\r\n"u8));
        return line.Split(' ') is ["GET", ['/', ..] path, "HTTP/1.1"] && Uri.TryCreate($"http://127.0.0.1:{Port}{path}", UriKind.Absolute, out var returned)
            ? returned : null;
    }

    // Fixed texts only: nothing from the request or from OpenAI.
    private static byte[] Page(NewSignInResult result)
    {
        var (status, text) = result switch
        {
            NewSignInResult.Done => ("200 OK", "You are signed in with ChatGPT. Close this page and go back to Confluxor to confirm."),
            NewSignInResult.AnotherAccount => ("403 Forbidden", "This is another ChatGPT account. Your earlier sign-in is unchanged. You can close this page."),
            NewSignInResult.Ignored => ("400 Bad Request", "This address does not belong to an open sign-in."),
            _ => ("400 Bad Request", "The sign-in was not completed. Close this page and start again in Confluxor.")
        };
        var page = $"<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>Confluxor</title><p>{text}</p></html>";
        return Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {page.Length}\r\n" +
            "Cache-Control: no-store\r\nContent-Security-Policy: default-src 'none'\r\nReferrer-Policy: no-referrer\r\n" +
            $"X-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n{page}");
    }

    public void Dispose()
    {
        ended.Cancel(); // Not disposed: a connection may still look at it.
        listener.Dispose();
    }
}
