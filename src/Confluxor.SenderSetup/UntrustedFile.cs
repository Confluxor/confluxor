using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using Native = Confluxor.Persistence.PostgreSql.PostgreSqlMountedCredential.Native;

namespace Confluxor.SenderSetup;

/// <summary>
/// Reads small files that others can change. Opening and reading never wait for a pipe or a device, and a read has an end, so
/// nobody can stop the setup while it runs as root and holds the lock.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal static class UntrustedFile
{
    private static readonly bool Mac = OperatingSystem.IsMacOS(), Arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
    // O_CLOEXEC, O_NONBLOCK and O_NOCTTY. The numbers depend on the system, and for the other two also on the processor.
    private static readonly int Careful = Mac ? 0x1000000 | 0x4 | 0x20000 : 0x80000 | 0x800 | 0x100,
        NoLink = Mac ? 0x100 : Arm ? 0x8000 : 0x20000, Folder = Mac ? 0x100000 : Arm ? 0x4000 : 0x10000;

    /// <summary>A file that the administrator names. It may be a link.</summary>
    internal static byte[] Read(string path, int maximum) => Contents(Open(null, path, 0), maximum);

    /// <summary>A file in a folder of a service account, which may have put anything in its place. No link is followed, and a
    /// second name of another file is refused. The folder above <paramref name="home"/> must belong to root.</summary>
    internal static byte[] Read(string home, string folder, string name, int maximum)
    {
        using var outer = Open(null, home, NoLink | Folder);
        using var inner = Open(outer, folder, NoLink | Folder);
        return Contents(Open(inner, name, NoLink), maximum, accounts: true);
    }

    private static SafeFileHandle Open(SafeFileHandle? parent, string name, int more)
    {
        var descriptor = Native.OpenAt(parent is null ? Mac ? -2 : -100 : (int)parent.DangerousGetHandle(), name, Careful | more, 0);
        return descriptor >= 0 ? new((IntPtr)descriptor, ownsHandle: true) : throw Refused();
    }

    private static byte[] Contents(SafeFileHandle handle, int maximum, bool accounts = false)
    {
        using (handle)
        {
            if (accounts && !OnlyName(handle)) throw Refused();
            using var file = new FileStream(handle, FileAccess.Read);
            if (!file.CanSeek) throw Refused(); // A pipe. A device can remain, and gives at most the bytes that are asked for.
            var bytes = new byte[maximum + 1];
            var length = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            return length <= maximum ? bytes[..length] : throw Refused();
        }
    }

    // A normal file without a second name.
    private static bool OnlyName(SafeFileHandle handle)
    {
        var descriptor = (int)handle.DangerousGetHandle();
        try { return (Mac ? Native.ReadMac(descriptor, Arm) : Native.ReadLinux(descriptor)) is { Links: 1 } entry && (entry.Mode & 0xF000) == 0x8000; }
        catch (InvalidOperationException) { throw Refused(); }
    }

    private static IOException Refused() => new("The file cannot be used.");
}
