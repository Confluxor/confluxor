using System.Buffers.Binary;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace Orchestrix.Worker.Management;

internal readonly record struct HostNetworkCounters(long Received, long Sent, string Interfaces)
{
    internal static HostNetworkCounters Read()
    {
        if (OperatingSystem.IsMacOS())
        {
            try { if (MacNetworkCounters.TryRead() is {} mac) return mac; }
            catch (Exception error) when (error is SocketException or DllNotFoundException or EntryPointNotFoundException) { }
        }
        return ReadPortable();
    }

    internal (double? Received, double? Sent) RateSince(HostNetworkCounters? prior, double seconds) =>
        seconds > 0 && prior is {} previous && Interfaces == previous.Interfaces &&
            Received >= previous.Received && Sent >= previous.Sent
            ? ((Received - previous.Received) / seconds, (Sent - previous.Sent) / seconds)
            : (null, null);

    internal static HostNetworkCounters ReadPortable()
    {
        var names = new List<string>();
        long received = 0, sent = 0;
        foreach (var item in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (item.OperationalStatus != OperationalStatus.Up || item.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            var traffic = item.GetIPStatistics();
            received += traffic.BytesReceived;
            sent += traffic.BytesSent;
            names.Add(item.Id);
        }
        if (names.Count == 0) throw new NetworkInformationException();
        names.Sort(StringComparer.Ordinal);
        return new(received, sent, string.Join("|", names));
    }
}

// Darwin's routing MIB returns current 64-bit counters for every interface in one read.
// Inspect link state on each sample, including virtual interfaces that have no media.
internal static class MacNetworkCounters
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const nuint GetInterfaceMedia = 0xc02c6938; // SIOCGIFMEDIA, Darwin 64-bit struct ifmediareq
    private static readonly int[] RouteInterfaceList = [4, 17, 0, 0, 6, 0]; // CTL_NET, PF_ROUTE, NET_RT_IFLIST2
    private const int HeaderSize = 160; // Darwin SDK net/if.h: sizeof(struct if_msghdr2)

    [DllImport(LibSystem, EntryPoint = "sysctl")]
    private static extern int ReadRouteList(int[] name, uint length, [Out] byte[]? output, ref nuint bytes, nint input, nuint inputBytes);

    [DllImport(LibSystem, EntryPoint = "ioctl", SetLastError = true)]
    private static extern int ReadMediaX64(SafeSocketHandle socket, nuint request, [In, Out] byte[] media);

    // Apple's arm64 ABI puts ioctl's variadic argument on the stack following the eight integer registers.
    [DllImport(LibSystem, EntryPoint = "ioctl", SetLastError = true)]
    private static extern int ReadMediaArm64(SafeSocketHandle socket, nuint request,
        nint x2, nint x3, nint x4, nint x5, nint x6, nint x7, [In, Out] byte[] media);

    internal static HostNetworkCounters? TryRead()
    {
        if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture is not (Architecture.Arm64 or Architecture.X64))
            return null;
        nuint length = 0;
        if (ReadRouteList(RouteInterfaceList, 6, null, ref length, 0, 0) != 0 || length is 0 or > 4 * 1024 * 1024) return null;
        var buffer = new byte[(int)length];
        if (ReadRouteList(RouteInterfaceList, 6, buffer, ref length, 0, 0) != 0 || length > (nuint)buffer.Length) return null;
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        var media = new byte[44]; // 64-bit Darwin struct ifmediareq, packed with four-byte alignment
        return Parse(buffer.AsSpan(0, (int)length), name => MediaUp(socket.SafeHandle, media, name));
    }

    internal delegate bool? ReadLinkState(ReadOnlySpan<byte> name);

    internal static HostNetworkCounters? Parse(ReadOnlySpan<byte> remaining, ReadLinkState linkUp)
    {
        var names = new List<string>();
        long received = 0, sent = 0;
        while (!remaining.IsEmpty)
        {
            if (remaining.Length < 4) return null;
            var size = BinaryPrimitives.ReadUInt16LittleEndian(remaining);
            if (size < 4 || size > remaining.Length || remaining[2] != 5) return null;
            var message = remaining[..size];
            remaining = remaining[size..];
            if (message[3] != 0x12) continue; // RTM_IFINFO2
            if (size < HeaderSize + 8) return null;
            if ((BinaryPrimitives.ReadInt32LittleEndian(message[8..]) & 1) == 0 || message[32] == 24) continue; // IFF_UP, IFT_LOOP
            var address = message[HeaderSize..]; // sockaddr_dl follows if_msghdr2 with RTA_IFP
            int nameBytes = address[5];
            if (BinaryPrimitives.ReadInt32LittleEndian(message[4..]) != 0x10 || address[1] != 18 ||
                nameBytes is 0 or >= 16 || address[0] < 8 + nameBytes || address[0] > address.Length) return null;
            var name = address.Slice(8, nameBytes);
            var up = linkUp(name);
            if (up is null) return null;
            if (up == false) continue;
            var input = BinaryPrimitives.ReadInt64LittleEndian(message[96..]);
            var output = BinaryPrimitives.ReadInt64LittleEndian(message[104..]);
            if (input < 0 || output < 0 || input > long.MaxValue - received || output > long.MaxValue - sent) return null;
            received += input;
            sent += output;
            names.Add(Encoding.ASCII.GetString(name));
        }
        if (names.Count == 0) return null;
        names.Sort(StringComparer.Ordinal);
        return new(received, sent, string.Join("|", names));
    }

    private static bool? MediaUp(SafeSocketHandle socket, byte[] media, ReadOnlySpan<byte> name)
    {
        Array.Clear(media);
        name.CopyTo(media);
        int result = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
            ? ReadMediaArm64(socket, GetInterfaceMedia, 0, 0, 0, 0, 0, 0, media)
            : ReadMediaX64(socket, GetInterfaceMedia, media);
        if (result < 0)
        {
            // BSD reports EINVAL or EOPNOTSUPP for virtual interfaces without media.
            return Marshal.GetLastPInvokeError() is 22 or 102 ? true : null;
        }
        const int validAndActive = 3; // IFM_AVALID | IFM_ACTIVE
        return (BinaryPrimitives.ReadInt32LittleEndian(media.AsSpan(24)) & validAndActive) == validAndActive;
    }
}
