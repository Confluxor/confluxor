using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using NativeMetadata = Confluxor.Persistence.PostgreSql.PostgreSqlMountedCredential.Native;

namespace Confluxor.Worker.Management;

/// <summary>Descriptor-checked private service state on qualified local filesystems.</summary>
[UnsupportedOSPlatform("windows")]
internal static class PosixPrivateStorage
{
    private static readonly bool Mac = OperatingSystem.IsMacOS();
    private static readonly bool Arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
    private static int DirectoryFlag => Mac ? 0x100000 : Arm ? 0x4000 : 0x10000;
    private static int Flags => (Mac ? 0x100 | 0x1000000 | 0x4 | 0x20000 :
        (Arm ? 0x8000 : 0x20000) | 0x80000 | 0x800 | 0x100);

    internal static uint User => NativeMetadata.EffectiveUser();

    internal static SafeFileHandle OpenDirectory(string path, bool requirePrivate = true, bool toolPath = false)
    {
        if ((!Mac && !OperatingSystem.IsLinux()) ||
            RuntimeInformation.ProcessArchitecture is not (Architecture.Arm64 or Architecture.X64) ||
            !Path.IsPathFullyQualified(path) || Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) != path)
            throw Refused();
        var current = OpenAt(Mac ? -2 : -100, "/", Flags | DirectoryFlag);
        try
        {
            VerifyDirectory(current, onlyOwner: false, toolPath);
            foreach (var component in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = OpenAt(Fd(current), component, Flags | DirectoryFlag);
                current.Dispose();
                current = next;
                VerifyDirectory(current, onlyOwner: false, toolPath);
            }
            if (requirePrivate) VerifyDirectory(current, onlyOwner: true, toolPath: false);
            return current;
        }
        catch { current.Dispose(); throw; }
    }

    internal static SafeFileHandle? OpenReceipt(SafeFileHandle directory, string name)
    {
        if (name is "." or ".." || name.Contains('/')) throw Refused();
        var descriptor = NativeMetadata.OpenAt(Fd(directory), name, Flags, 0);
        if (descriptor < 0 && Marshal.GetLastPInvokeError() == 2) return null; // ENOENT
        using var handle = descriptor < 0 ? throw Refused() : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
        var entry = Read(handle);
        if (entry.Owner != NativeMetadata.EffectiveUser() || entry.Links != 1 || entry.Mode != 0x8180)
            throw Refused();
        var result = new SafeFileHandle(handle.DangerousGetHandle(), ownsHandle: true);
        handle.SetHandleAsInvalid();
        return result;
    }

    internal static FileStream OpenDeploymentFile(string path)
    {
        using var directory = OpenDirectory(Path.GetDirectoryName(path)!, requirePrivate: false);
        var handle = OpenAt(Fd(directory), Path.GetFileName(path), Flags);
        try
        {
            var entry = Read(handle);
            if ((entry.Mode & 0xF000) != 0x8000 || entry.Links != 1 ||
                entry.Owner != 0 && entry.Owner != User || (entry.Mode & 0x12) != 0)
                throw Refused();
            return new FileStream(handle, FileAccess.Read);
        }
        catch { handle.Dispose(); throw; }
    }

    internal static string VerifyTool(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw Refused();
        var tool = new FileInfo(path);
        var resolved = tool.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? tool.FullName;
        using var directory = OpenDirectory(Path.GetDirectoryName(resolved)!, requirePrivate: false, toolPath: true);
        using var handle = OpenAt(Fd(directory), Path.GetFileName(resolved), Flags);
        var entry = Read(handle);
        if ((entry.Mode & 0xF000) != 0x8000 || entry.Owner != 0 && entry.Owner != User ||
            (entry.Mode & 0x12) != 0 || (entry.Mode & 0x49) == 0)
            throw Refused();
        return resolved;
    }

    internal static string VerifyInstalledTool(string path)
    {
        var resolved = VerifyTool(path);
        if (resolved != path) throw Refused();
        using var parent = OpenDirectory(Path.GetDirectoryName(path)!, requirePrivate: false, toolPath: true);
        using var file = OpenAt(Fd(parent), Path.GetFileName(path), Flags);
        var entry = Read(file);
        if (entry.Owner != 0 || entry.Links != 1 || (entry.Mode & 0x12) != 0 || Read(parent) is not { Owner: 0 } directory || (directory.Mode & 0x12) != 0)
            throw Refused();
        return path;
    }

    internal static SafeFileHandle OpenLockFile(string directory, string name)
    {
        using var parent = OpenDirectory(directory);
        if (OpenReceipt(parent, name) is { } existing) return existing;
        var path = Path.Combine(directory, name);
        try
        {
            using var created = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            });
            created.Flush(flushToDisk: true);
        }
        catch (IOException) when (File.Exists(path)) { }
        return OpenReceipt(parent, name) ?? throw Refused();
    }

    internal static string Identity(SafeFileHandle handle) =>
        Read(handle).Inode.ToString(System.Globalization.CultureInfo.InvariantCulture);

    internal static void Lock(SafeFileHandle handle)
    {
        if (!TryLock(handle)) throw new IOException("The private POSIX resource is active.");
    }

    internal static bool TryLock(SafeFileHandle handle, bool shared = false)
    {
        if (Flock(Fd(handle), (shared ? 1 : 2) | 4) == 0) return true; // LOCK_SH/LOCK_EX | LOCK_NB
        if (Marshal.GetLastPInvokeError() == (Mac ? 35 : 11)) return false; // EWOULDBLOCK
        throw Refused();
    }

    internal static void Sync(SafeFileHandle directory)
    {
        if (Fsync(Fd(directory)) != 0) throw Refused();
    }

    private static void VerifyDirectory(SafeFileHandle directory, bool onlyOwner, bool toolPath)
    {
        var entry = Read(directory);
        var user = NativeMetadata.EffectiveUser();
        // macOS administrator-managed tool directories, including Homebrew's Cellar,
        // share the existing host-administrator trust boundary. Receipt roots do not.
        var adminTools = toolPath && Mac && entry.Group == 80 && (entry.Mode & 0x2) == 0;
        if (onlyOwner ? entry.Owner != user || entry.Mode != 0x41C0 :
            (entry.Mode & 0xF000) != 0x4000 || entry.Owner != 0 && entry.Owner != user ||
            (entry.Mode & 0x12) != 0 && !adminTools && !(entry.Owner == 0 && (entry.Mode & 0x200) != 0))
            throw Refused();
    }

    private static Confluxor.Persistence.PostgreSql.PostgreSqlMountedCredential.Entry Read(SafeFileHandle handle)
    {
        try { return Mac ? NativeMetadata.ReadMac(Fd(handle), Arm) : NativeMetadata.ReadLinux(Fd(handle)); }
        catch (Exception error) when (error is InvalidOperationException or EntryPointNotFoundException or DllNotFoundException)
        { throw Refused(); }
    }

    private static SafeFileHandle OpenAt(int directory, string component, int flags)
    {
        var fd = NativeMetadata.OpenAt(directory, component, flags, 0);
        return fd >= 0 ? new SafeFileHandle((IntPtr)fd, ownsHandle: true) : throw Refused();
    }

    private static int Fd(SafeFileHandle handle) => handle.DangerousGetHandle().ToInt32();

    private static IOException Refused() => new("Private POSIX storage is unavailable or its ownership differs.");

    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Flock(int descriptor, int flags);

    [DllImport("libc", EntryPoint = "fsync")]
    private static extern int Fsync(int descriptor);
}
