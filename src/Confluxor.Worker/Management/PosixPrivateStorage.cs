using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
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

    internal static bool DirectoryTreesOverlap(string first, string second)
    {
        if (Mac)
        {
            first = first.Normalize(NormalizationForm.FormD).ToUpperInvariant();
            second = second.Normalize(NormalizationForm.FormD).ToUpperInvariant();
        }
        return first == second || first.StartsWith(second + "/", StringComparison.Ordinal) ||
            second.StartsWith(first + "/", StringComparison.Ordinal);
    }

    internal const string InstalledConsoleRoot = "/Applications/Confluxor/console";

    internal static SafeFileHandle OpenDirectory(string path, bool requirePrivate = true, bool toolPath = false) =>
        OpenDirectory(path, requirePrivate, toolPath, installedConsole: false);

    private static SafeFileHandle OpenDirectory(string path, bool requirePrivate, bool toolPath, bool installedConsole)
    {
        if ((!Mac && !OperatingSystem.IsLinux()) ||
            RuntimeInformation.ProcessArchitecture is not (Architecture.Arm64 or Architecture.X64) ||
            !Path.IsPathFullyQualified(path) || Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) != path)
            throw Refused();
        var current = OpenAt(Mac ? -2 : -100, "/", Flags | DirectoryFlag);
        try
        {
            VerifyDirectory(current, onlyOwner: false, toolPath);
            var componentIndex = 0;
            foreach (var component in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = OpenAt(Fd(current), component, Flags | DirectoryFlag);
                current.Dispose();
                current = next;
                if (installedConsole)
                {
                    var entry = Read(current);
                    // The native installer owns this fixed bundle. Permit only the
                    // system Applications directory to have the admin write bit.
                    if (entry.Owner != 0 || (entry.Mode & 0xF000) != 0x4000 || (entry.Mode & 0x2) != 0 ||
                        (entry.Mode & 0x10) != 0 && (componentIndex != 0 || entry.Group != 80) ||
                        !HasDenyOnlyDarwinAcl(current))
                        throw Refused();
                }
                else VerifyDirectory(current, onlyOwner: false, toolPath);
                componentIndex++;
            }
            if (requirePrivate) VerifyDirectory(current, onlyOwner: true, toolPath: false);
            return current;
        }
        catch { current.Dispose(); throw; }
    }

    internal static SafeFileHandle OpenChildDirectory(SafeFileHandle parent, string name, bool requirePrivate)
    {
        if (name is "" or "." or ".." || name.Contains('/') || name.Contains('\0')) throw Refused();
        var handle = OpenAt(Fd(parent), name, Flags | DirectoryFlag);
        try
        {
            VerifyDirectory(handle, requirePrivate, toolPath: false);
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    // PublishReceipt replaces a receipt by renaming a complete staged file over it. A reader that opened the
    // former file just before that rename finds it with no remaining link: superseded, not hard-linked or
    // foreign. Its name is read again, a bounded number of times, so an atomic replacement is never seen as
    // a missing or refused receipt. Any other link count, owner or mode is still refused at once.
    private const int SupersededReceiptReads = 8;

    internal static SafeFileHandle? OpenReceipt(SafeFileHandle directory, string name)
    {
        if (name is "." or ".." || name.Contains('/')) throw Refused();
        for (var read = 1; ; read++)
        {
            var descriptor = NativeMetadata.OpenAt(Fd(directory), name, Flags, 0);
            if (descriptor < 0 && Marshal.GetLastPInvokeError() == 2) return null; // ENOENT
            using var handle = descriptor < 0 ? throw Refused() : new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
            var entry = Read(handle);
            if (entry.Owner != NativeMetadata.EffectiveUser() || entry.Mode != 0x8180)
                throw Refused();
            if (entry.Links == 0 && read < SupersededReceiptReads) continue;
            if (entry.Links != 1) throw Refused();
            var result = new SafeFileHandle(handle.DangerousGetHandle(), ownsHandle: true);
            handle.SetHandleAsInvalid();
            return result;
        }
    }

    internal static FileStream OpenDeploymentFile(string path) => OpenDeploymentFile(path, installedConsole: false);

    internal static FileStream OpenInstalledConsoleAsset(string path)
    {
        if (!Mac || !path.StartsWith(InstalledConsoleRoot + "/", StringComparison.Ordinal))
            throw Refused();
        return OpenDeploymentFile(path, installedConsole: true);
    }

    private static FileStream OpenDeploymentFile(string path, bool installedConsole)
    {
        var parent = Path.GetDirectoryName(path)!;
        using var directory = OpenDirectory(parent, requirePrivate: false, toolPath: false, installedConsole);
        var handle = OpenAt(Fd(directory), Path.GetFileName(path), Flags);
        try
        {
            var entry = Read(handle);
            if ((entry.Mode & 0xF000) != 0x8000 || entry.Links != 1 ||
                entry.Owner != 0 && (installedConsole || entry.Owner != User) || (entry.Mode & 0x12) != 0 ||
                installedConsole && !HasDenyOnlyDarwinAcl(handle))
                throw Refused();
            return new FileStream(handle, FileAccess.Read);
        }
        catch { handle.Dispose(); throw; }
    }

    /// <summary>Reads a file that only the installer's account (root) can change. Unlike the other checks here, a file or
    /// folder of the current user is refused, and so is a shared folder such as /tmp around the file.</summary>
    internal static byte[] ReadInstallerFile(string path, int maximumBytes, uint installer = 0)
    {
        // The exact spelling only: "/a//b" or "/a/../b" would name a folder other than the text does.
        if (!Path.IsPathFullyQualified(path) || Path.GetFullPath(path) != path) throw Refused();
        using var folder = OpenInstallerFolder(Path.GetDirectoryName(path) ?? throw Refused(), out var chain);
        if (!InstallerChain(chain, installer)) throw Refused();
        using var file = OpenSourceFile(folder, Path.GetFileName(path));
        var entry = Read(file.SafeFileHandle);
        if (!InstallerOnly(entry.Owner, entry.Mode, installer)) throw Refused();
        var bytes = new byte[maximumBytes + 1];
        var length = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        return length > 0 && length <= maximumBytes ? bytes[..length] : throw Refused();
    }

    /// <summary>Opens a folder from "/" down, each one inside the folder that is already open, and reports the owner and mode
    /// of every folder that it went through. The file is then read inside the same open folder.</summary>
    internal static SafeFileHandle OpenInstallerFolder(string path, out List<(uint Owner, uint Mode)> chain)
    {
        if (!Mac && !OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture is not (Architecture.Arm64 or Architecture.X64))
            throw Refused();
        var seen = chain = [];
        var current = OpenAt(Mac ? -2 : -100, "/", Flags | DirectoryFlag);
        try
        {
            Check();
            foreach (var component in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = OpenAt(Fd(current), component, Flags | DirectoryFlag);
                current.Dispose();
                current = next;
                Check();
            }
            return current;
        }
        catch { current.Dispose(); throw; }

        void Check()
        {
            VerifyDirectory(current, onlyOwner: false, toolPath: false);
            var entry = Read(current);
            seen.Add((entry.Owner, entry.Mode));
        }
    }

    internal static bool InstallerChain(IReadOnlyList<(uint Owner, uint Mode)> chain, uint installer) =>
        chain.Count > 0 && chain.Select((entry, index) => InstallerOnly(entry.Owner, entry.Mode, installer, above: index < chain.Count - 1)).All(ok => ok);

    // A folder further above may belong to root, and may be a shared one with the sticky bit, which protects each entry.
    internal static bool InstallerOnly(uint owner, uint mode, uint installer, bool above = false) =>
        above ? owner == 0 || owner == installer : owner == installer && (mode & 0x12) == 0;

    internal static FileStream OpenSourceFile(SafeFileHandle root, string relative)
    {
        var parts = relative.Split('/');
        if (parts.Any(part => part is "" or "." or ".." || part.Contains('\0'))) throw Refused();
        SafeFileHandle current = root;
        try
        {
            foreach (var component in parts[..^1])
            {
                var next = OpenAt(Fd(current), component, Flags | DirectoryFlag);
                if (current != root) current.Dispose();
                current = next;
                VerifyDirectory(current, onlyOwner: false, toolPath: false);
            }
            var file = OpenAt(Fd(current), parts[^1], Flags);
            try
            {
                var entry = Read(file);
                if ((entry.Mode & 0xF000) != 0x8000 || entry.Links != 1 ||
                    (entry.Owner != 0 && entry.Owner != User) || (entry.Mode & 0x12) != 0)
                    throw Refused();
                return new FileStream(file, FileAccess.Read);
            }
            catch { file.Dispose(); throw; }
        }
        finally { if (current != root) current.Dispose(); }
    }

    // A missing component is evidence of absence only under already verified parents.
    internal static bool IsSourcePathAbsent(SafeFileHandle root, string relative)
    {
        var parts = relative.Split('/');
        if (parts.Any(part => part is "" or "." or ".." || part.Contains('\0'))) throw Refused();
        var current = root;
        try
        {
            for (var i = 0; i < parts.Length; i++)
            {
                var final = i == parts.Length - 1;
                var descriptor = NativeMetadata.OpenAt(Fd(current), parts[i], Flags | (final ? 0 : DirectoryFlag), 0);
                if (descriptor < 0)
                {
                    if (Marshal.GetLastPInvokeError() == 2) return true; // ENOENT
                    throw Refused();
                }
                if (current != root) current.Dispose();
                current = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
                if (final) return false;
                VerifyDirectory(current, onlyOwner: false, toolPath: false);
            }
            return false;
        }
        finally { if (current != root) current.Dispose(); }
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

    // An existing permit is deliberately never reclaimed, even with an absent digest.
    internal static SafeFileHandle? CreateExclusiveDirectory(SafeFileHandle directory, string name)
    {
        if (name is "" or "." or ".." || name.Contains('/') || name.Contains('\0')) throw Refused();
        if (MkdirAt(Fd(directory), name, 0x1C0) == 0) // 0700
            return OpenChildDirectory(directory, name, requirePrivate: true);
        return Marshal.GetLastPInvokeError() == 17 ? null : throw Refused(); // EEXIST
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

    internal static void RequireExclusiveAcl(SafeFileHandle entry)
    {
        if (Mac && !HasDenyOnlyDarwinAcl(entry)) throw Refused();
    }

    internal static void Sync(SafeFileHandle directory)
    {
        if (Fsync(Fd(directory)) != 0) throw Refused();
    }

    // Callers serialize publication with their existing private state lock, or pass uniqueStage when separate
    // processes may publish the same receipt: each then stages its own file, so no publisher can remove or rename
    // another's partly written stage, and the last complete rename wins.
    internal static void PublishReceipt(SafeFileHandle directory, string name, ReadOnlySpan<byte> contents,
        bool uniqueStage = false)
    {
        RequireReceiptName(name);
        string staged = "." + name +
            (uniqueStage ? "." + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)) : "") +
            ".stage";
        RemoveReceipt(directory, staged);
        try
        {
            int create = Mac ? 0x200 | 0x800 : 0x40 | 0x80; // O_CREAT | O_EXCL
            using (var file = OpenAt(Fd(directory), staged, Flags | create | 1, 0x180)) // O_WRONLY, 0600
            {
                var entry = Read(file);
                if (entry.Owner != User || entry.Links != 1 || entry.Mode != 0x8180)
                    throw Refused();
                RequireExclusiveAcl(file);
                using var stream = new FileStream(file, FileAccess.Write);
                stream.Write(contents);
                stream.Flush(flushToDisk: true);
            }
            if (RenameAt(Fd(directory), staged, Fd(directory), name) != 0)
                throw Refused();
        }
        finally { RemoveReceipt(directory, staged); }
    }

    internal static void RemoveReceipt(SafeFileHandle directory, string name)
    {
        RequireReceiptName(name);
        if (UnlinkAt(Fd(directory), name, 0) != 0 && Marshal.GetLastPInvokeError() != 2)
            throw Refused();
    }

    private static void RequireReceiptName(string name)
    {
        if (name is "" or "." or ".." || name.Contains('/') || name.Contains('\0'))
            throw Refused();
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

    private static SafeFileHandle OpenAt(int directory, string component, int flags, uint mode = 0)
    {
        // Darwin ARM64 passes openat's variadic mode in the first stack slot.
        var fd = Mac && Arm && mode != 0
            ? OpenAtDarwinArm(directory, component, flags, 0, 0, 0, 0, 0, mode)
            : NativeMetadata.OpenAt(directory, component, flags, mode);
        return fd >= 0 ? new SafeFileHandle((IntPtr)fd, ownsHandle: true) : throw Refused();
    }

    private static int Fd(SafeFileHandle handle) => handle.DangerousGetHandle().ToInt32();

    private static bool HasDenyOnlyDarwinAcl(SafeFileHandle handle)
    {
        const int ExtendedAcl = 0x100;
        const int FirstEntry = 0;
        const int NextEntry = -1;
        const int ExtendedDeny = 2;
        var acl = GetAcl(Fd(handle), ExtendedAcl);
        if (acl == IntPtr.Zero) return Marshal.GetLastPInvokeError() == 2; // ENOENT
        try
        {
            var selector = FirstEntry;
            while (GetAclEntry(acl, selector, out var entry) == 0)
            {
                if (GetAclTag(entry, out var tag) != 0 || tag != ExtendedDeny) return false;
                selector = NextEntry;
            }
            return true;
        }
        finally { FreeAcl(acl); }
    }

    [DllImport("libc", EntryPoint = "acl_get_fd_np", SetLastError = true)]
    private static extern IntPtr GetAcl(int descriptor, int type);
    [DllImport("libc", EntryPoint = "acl_get_entry")]
    private static extern int GetAclEntry(IntPtr acl, int selector, out IntPtr entry);
    [DllImport("libc", EntryPoint = "acl_get_tag_type")]
    private static extern int GetAclTag(IntPtr entry, out int tag);
    [DllImport("libc", EntryPoint = "acl_free")]
    private static extern int FreeAcl(IntPtr acl);

    private static IOException Refused() => new("Private POSIX storage is unavailable or its ownership differs.");

    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Flock(int descriptor, int flags);

    [DllImport("libc", EntryPoint = "mkdirat", SetLastError = true)]
    private static extern int MkdirAt(int descriptor, string path, uint mode);

    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenAtDarwinArm(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int flags, ulong unusedX3, ulong unusedX4, ulong unusedX5, ulong unusedX6, ulong unusedX7, ulong mode);

    [DllImport("libc", EntryPoint = "renameat", SetLastError = true)]
    private static extern int RenameAt(int source, string from, int destination, string to);

    [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
    private static extern int UnlinkAt(int directory, string name, int flags);

    [DllImport("libc", EntryPoint = "fsync")]
    private static extern int Fsync(int descriptor);
}
