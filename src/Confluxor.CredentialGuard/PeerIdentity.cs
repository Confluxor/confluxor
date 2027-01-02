using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Confluxor.CredentialGuard;

/// <summary>Reads from the kernel which account opened a private socket. The caller cannot choose this value.</summary>
internal static class PeerIdentity
{
    internal static uint? User(Socket socket)
    {
        if (OperatingSystem.IsMacOS())
        {
            var handle = socket.SafeHandle;
            var held = false;
            try
            {
                handle.DangerousAddRef(ref held);
                return GetPeerId(handle.DangerousGetHandle().ToInt32(), out var user, out _) == 0 ? user : null;
            }
            finally { if (held) handle.DangerousRelease(); }
        }
        if (OperatingSystem.IsLinux())
        {
            Span<byte> credentials = stackalloc byte[12]; // struct ucred: process, user, group
            return socket.GetRawSocketOption(1, 17, credentials) == credentials.Length // SOL_SOCKET, SO_PEERCRED
                ? MemoryMarshal.Read<uint>(credentials[4..]) : null;
        }
        return null;
    }

    [DllImport("libc", EntryPoint = "getpeereid")]
    private static extern int GetPeerId(int descriptor, out uint user, out uint group);
}
