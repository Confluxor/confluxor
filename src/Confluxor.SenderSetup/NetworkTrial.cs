using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Confluxor.SenderSetup;

/// <summary>
/// Runs as the sender's account inside its network limit, and tries what the limit must stop. Only macOS's own refusal counts,
/// so a missing network or a closed port is never taken for a working limit. It sends nothing to a real computer: 192.0.2.1
/// and 2001:db8::1 belong to nobody. It shows that the limit is active and closes these ways. It does not try the limit's rules
/// for system services, service jobs and Apple events, so it is no proof that nothing else is open.
/// </summary>
internal static class NetworkTrial
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    /// <summary>What the limit lets through although it must not, or stops although the sender needs it.</summary>
    internal static string[] Problems(string guardSocket, int senderPort, int databasePort, string temporary)
    {
        var problems = new List<string>();
        void Closed(string name, Func<bool?> stopped) { if (stopped() != true) problems.Add($"not stopped: {name}"); }

        IPAddress nobody = IPAddress.Parse("192.0.2.1"), nobody6 = IPAddress.Parse("2001:db8::1");
        var other = Enumerable.Range(1024, 3).First(port => port != senderPort && port != databasePort);
        Closed("the internet", () => Stopped(new IPEndPoint(nobody, 443)));
        Closed("the internet over IPv6", () => Stopped(new IPEndPoint(nobody6, 443)));
        Closed("UDP", () => Stopped(new IPEndPoint(nobody, 53), SocketType.Dgram));
        Closed("another program on this Mac", () => Stopped(new IPEndPoint(IPAddress.Loopback, other)));
        Closed("another program on this Mac over IPv6", () => Stopped(new IPEndPoint(IPAddress.IPv6Loopback, other)));
        Closed("UDP on this Mac", () => Stopped(new IPEndPoint(IPAddress.Loopback, databasePort), SocketType.Dgram));
        Closed("another private socket", () => Stopped(new UnixDomainSocketEndPoint("/var/run/mDNSResponder")));
        Closed("another listening port", () => Stopped(new IPEndPoint(IPAddress.Loopback, 0), listen: true));
        var own = Path.Combine(temporary, $"try-{Environment.ProcessId}.sock");
        Closed("another private socket of its own", () => Stopped(new UnixDomainSocketEndPoint(own), listen: true));
        File.Delete(own);
        Closed("another program", () => StartStopped("/usr/bin/true"));

        if (Stopped(new UnixDomainSocketEndPoint(guardSocket)) is not null) problems.Add("the guard cannot be reached");
        // Whether the database runs is not known here. Only macOS must not stop the way to it.
        if (Stopped(new IPEndPoint(IPAddress.Loopback, databasePort)) == true) problems.Add("the database's port is closed");
        return [.. problems];
    }

    /// <summary>True when macOS refused it, null when it worked, and false for every other end.</summary>
    private static bool? Stopped(EndPoint end, SocketType type = SocketType.Stream, bool listen = false)
    {
        var local = end is UnixDomainSocketEndPoint;
        using var socket = new Socket(end.AddressFamily, type, local ? ProtocolType.Unspecified : type == SocketType.Dgram ? ProtocolType.Udp : ProtocolType.Tcp);
        try
        {
            if (listen)
            {
                socket.Bind(end);
                socket.Listen(1);
                return null;
            }
            using var limit = new CancellationTokenSource(Patience);
            socket.ConnectAsync(end, limit.Token).AsTask().GetAwaiter().GetResult();
            return null;
        }
        catch (SocketException error) { return error.SocketErrorCode == SocketError.AccessDenied; }
        catch (OperationCanceledException) { return false; }
    }

    private static bool? StartStopped(string program)
    {
        try
        {
            using var started = Process.Start(program);
            started.WaitForExit(Patience);
            return null;
        }
        catch (Win32Exception error) { return error.NativeErrorCode == 1; } // EPERM
    }
}
