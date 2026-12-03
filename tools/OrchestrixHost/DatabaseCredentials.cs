using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Host;

internal interface ICredentialReader
{
    ValueTask<string> ReadAsync(PostgreSqlConnectionPurpose purpose, CancellationToken token);
}

internal sealed class EnvironmentCredentials(
    IEnumerable<DatabaseConnection> connections, Func<string, string?>? read = null) : ICredentialReader
{
    private const string Prefix = "ORCHESTRIX_SECRET_";
    private readonly Dictionary<PostgreSqlConnectionPurpose, string?> references =
        connections.ToDictionary(connection => connection.Purpose, connection => connection.CredentialReference);
    private readonly Func<string, string?> getVariable = read ?? Environment.GetEnvironmentVariable;

    internal static bool ValidReference(string? reference) =>
        reference is not null && reference.Length > Prefix.Length && reference.Length <= 80 &&
        reference.StartsWith(Prefix, StringComparison.Ordinal) &&
        reference[Prefix.Length..].All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_');

    public ValueTask<string> ReadAsync(PostgreSqlConnectionPurpose purpose, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!references.TryGetValue(purpose, out var reference) || !ValidReference(reference))
            throw Unavailable();

        var secret = getVariable(reference!);
        if (string.IsNullOrWhiteSpace(secret) || secret.Length > 4096 || secret.Contains('\0'))
            throw Unavailable();

        return ValueTask.FromResult(secret);
    }

    private static ConfigurationException Unavailable() =>
        new("The requested environment credential is unavailable.");
}

/// <summary>Read-only native Keychain compatibility for the four legacy deployment purposes.</summary>
internal sealed class LegacyKeychainCredentials(IEnumerable<DatabaseConnection> connections) : ICredentialReader
{
    private readonly HashSet<PostgreSqlConnectionPurpose> purposes = [.. connections.Select(item => item.Purpose)];
    private const string SecurityExecutable = "/usr/bin/security";

    public async ValueTask<string> ReadAsync(PostgreSqlConnectionPurpose purpose, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsMacOS() || !File.Exists(SecurityExecutable) || !purposes.Contains(purpose))
            throw Unavailable();

        var (_, account) = PostgreSqlDeploymentIdentity.Legacy.GetConnectionIdentity(purpose);
        var suffix = purpose switch
        {
            PostgreSqlConnectionPurpose.ProductionRuntime => "app",
            PostgreSqlConnectionPurpose.ProductionMigration => "migrator",
            PostgreSqlConnectionPurpose.TestRuntime => "test",
            PostgreSqlConnectionPurpose.TestMigration => "test-migrator",
            _ => throw Unavailable()
        };

        var start = new ProcessStartInfo(SecurityExecutable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { "find-generic-password", "-a", account, "-s", "engineering-orchestrator.postgresql." + suffix, "-w" })
            start.ArgumentList.Add(argument);
        start.Environment.Clear();

        using var process = new Process { StartInfo = start };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var started = false;
        try
        {
            started = process.Start();
            if (!started)
                throw Unavailable();

            process.StandardInput.Close();
            // Read only the exact credential format and enough bytes to detect additional output.
            var output = new char[66];
            var error = new char[1];
            var readOutput = process.StandardOutput.ReadBlockAsync(output.AsMemory(), deadline.Token).AsTask();
            var readError = process.StandardError.ReadAsync(error.AsMemory(), deadline.Token).AsTask();
            var exited = process.WaitForExitAsync(deadline.Token);
            try
            {
                await Task.WhenAll(readOutput, readError, exited).WaitAsync(deadline.Token).ConfigureAwait(false);
                if (process.ExitCode != 0 || readError.Result != 0 || readOutput.Result != 65 ||
                    output[64] != '\n' || !output.Take(64).All(char.IsAsciiHexDigit))
                    throw Unavailable();

                token.ThrowIfCancellationRequested();
                return new string(output, 0, 64);
            }
            finally
            {
                // The readers own their buffers until they complete or the pipe is closed.
                if (!exited.IsCompletedSuccessfully)
                {
                    Stop(process);
                    process.StandardOutput.Dispose();
                    process.StandardError.Dispose();
                }
                await ((Task)Task.WhenAll(readOutput, readError)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                Array.Clear(output);
                Array.Clear(error);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw Unavailable();
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException)
        {
            throw Unavailable();
        }
        finally
        {
            if (started)
                Stop(process);
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            // The lookup failed or was cancelled. There is no fallback credential.
        }
    }

    private static ConfigurationException Unavailable() =>
        new("The requested legacy Keychain credential is unavailable.");
}

internal sealed class MountedSecretCredentials(string directory, IEnumerable<DatabaseConnection> connections) : ICredentialReader
{
    private const int MaximumBytes = 4096;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly Dictionary<PostgreSqlConnectionPurpose, string?> references =
        connections.ToDictionary(connection => connection.Purpose, connection => connection.CredentialReference);

    internal static bool Supports(HostPlatform host) =>
        host is HostPlatform.Macos or HostPlatform.Linux && RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.X64;

    internal static bool ValidDirectory(string? path) =>
        path is { Length: >= 2 and <= 1024 } && path[0] == '/' && !path.Contains('\\') && !path.Any(char.IsControl) &&
        path[1..].Split('/').All(element => element.Length > 0 && element is not ("." or ".."));

    internal static bool ValidReference(string? name) =>
        name is { Length: >= 1 and <= 80 } && char.IsAsciiLetterLower(name[0]) &&
        name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_');

    public ValueTask<string> ReadAsync(PostgreSqlConnectionPurpose purpose, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Supports(HostPlatformDetection.Current) || !ValidDirectory(directory) ||
            !references.TryGetValue(purpose, out var reference) || !ValidReference(reference))
            throw Unavailable();

        var bytes = new byte[MaximumBytes + 1];
        try
        {
            using var handle = OpenSecret(reference!, token);
            var length = 0;
            while (length < bytes.Length)
            {
                token.ThrowIfCancellationRequested();
                var read = RandomAccess.Read(handle, bytes.AsSpan(length), length);
                if (read == 0)
                    break;
                length += read;
            }
            if (length == 0 || length > MaximumBytes)
                throw Unavailable();
            if (bytes[length - 1] == '\n')
            {
                length--;
                if (length > 0 && bytes[length - 1] == '\r')
                    length--;
            }
            var secret = Utf8.GetString(bytes, 0, length);
            if (string.IsNullOrWhiteSpace(secret) || secret.Any(c => char.IsControl(c) || c == '\uFEFF'))
                throw Unavailable();

            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult(secret);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            DecoderFallbackException or DllNotFoundException or EntryPointNotFoundException or NotSupportedException)
        {
            throw Unavailable();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private SafeFileHandle OpenSecret(string reference, CancellationToken token)
    {
        var mac = OperatingSystem.IsMacOS();
        var arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        // Darwin and Linux expose different open(2) flags. Linux also differs by architecture.
        var directoryFlag = mac ? 0x100000 : arm ? 0x4000 : 0x10000;
        var noFollow = mac ? 0x100 : arm ? 0x8000 : 0x20000;
        var closeOnExec = mac ? 0x1000000 : 0x80000;
        var nonBlocking = mac ? 0x4 : 0x800;
        var noControllingTerminal = mac ? 0x20000 : 0x100;
        var flags = noFollow | closeOnExec | nonBlocking | noControllingTerminal;
        var owner = Native.EffectiveUser();
        using var root = Open(mac ? -2 : -100, "/", flags | directoryFlag);
        Verify(root, true, owner, mac, arm);
        SafeFileHandle? parent = null;
        try
        {
            foreach (var component in directory[1..].Split('/'))
            {
                token.ThrowIfCancellationRequested();
                var next = Open(Descriptor(parent ?? root), component, flags | directoryFlag);
                parent?.Dispose();
                parent = next;
                Verify(next, true, owner, mac, arm);
            }

            var secret = Open(Descriptor(parent ?? root), reference, flags);
            try
            {
                Verify(secret, false, owner, mac, arm);
                return secret;
            }
            catch
            {
                secret.Dispose();
                throw;
            }
        }
        finally
        {
            parent?.Dispose();
        }
    }

    private static SafeFileHandle Open(int parent, string name, int flags)
    {
        var fd = Native.OpenAt(parent, name, flags, 0);
        return fd >= 0 ? new SafeFileHandle((IntPtr)fd, ownsHandle: true) : throw Unavailable();
    }

    private static int Descriptor(SafeFileHandle handle) => handle.DangerousGetHandle().ToInt32();

    private static void Verify(SafeFileHandle handle, bool directory, uint user, bool mac, bool arm)
    {
        var fd = Descriptor(handle);
        var entry = mac ? Native.ReadMac(fd, arm) : Native.ReadLinux(fd);
        const int typeMask = 0xF000;
        const int directoryType = 0x4000;
        const int regularType = 0x8000;
        if (directory)
        {
            if ((entry.Mode & typeMask) != directoryType || (entry.Owner != 0 && entry.Owner != user) ||
                (entry.Mode & 0x12) != 0) // group/other write, including the Linux access ACL mask
                throw Unavailable();
        }
        else if (entry.Owner != user || entry.Links != 1 || entry.Size is < 1 or > MaximumBytes ||
                 (entry.Mode & typeMask) != regularType || (entry.Mode & 0xFFF) is not (0x100 or 0x180)) // 0400/0600
        {
            throw Unavailable();
        }
    }

    private static ConfigurationException Unavailable() =>
        new("The requested mounted database credential is unavailable or could not be verified.");

    private readonly record struct Entry(uint Owner, uint Links, ushort Mode, long Size);

    private static class Native
    {
        [DllImport("libc", EntryPoint = "openat")]
        internal static extern int OpenAt(int parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags, uint mode);
        [DllImport("libc", EntryPoint = "geteuid")]
        internal static extern uint EffectiveUser();

        internal static Entry ReadLinux(int fd)
        {
            const int metadata = 0x20F; // STATX_TYPE | MODE | NLINK | UID | SIZE
            if (LinuxStat(fd, "", 0x1000, metadata, out var stat) != 0 || (stat.Mask & metadata) != metadata ||
                LinuxFileSystem(fd, out var fs) != 0 ||
                fs.Type is not (0xEF53 or 0x58465342 or 0x9123683E or 0x01021994 or 0x794C7630)) // ext, XFS, Btrfs, tmpfs, overlay
                throw Unavailable();
            return new(stat.Owner, stat.Links, stat.Mode, checked((long)stat.Size));
        }

        internal static Entry ReadMac(int fd, bool arm)
        {
            var fileSystem = arm ? MacFileSystem(fd, out var fs) : MacFileSystemX64(fd, out fs);
            if (fileSystem != 0 || fs.Type != 0x73667061 || fs.NullTerminator != 0 || (fs.Flags & 0x200000) != 0) // apfs; deny ignore-ownership mounts
                throw Unavailable();

            var security = MacInitSecurity();
            if (security == IntPtr.Zero)
                throw Unavailable();
            try
            {
                if ((arm ? MacStat(fd, out var stat, security) : MacStatX64(fd, out stat, security)) != 0 ||
                    !DenyOnlyAcl(security))
                    throw Unavailable();
                return new(stat.Owner, stat.Links, stat.Mode, stat.Size);
            }
            finally
            {
                MacFreeSecurity(security);
            }
        }

        private static bool DenyOnlyAcl(IntPtr security)
        {
            if (MacGetSecurity(security, 5, out var acl) != 0) // FILESEC_ACL
                return Marshal.GetLastPInvokeError() == 2; // ENOENT: no extended ACL
            if (acl == IntPtr.Zero)
                return false;
            try
            {
                var position = 0; // ACL_FIRST_ENTRY
                while (MacAclEntry(acl, position, out var entry) == 0)
                {
                    if (MacAclTag(entry, out var tag) != 0 || tag != 2) // ACL_EXTENDED_DENY
                        return false;
                    position = -1; // ACL_NEXT_ENTRY
                }
                return Marshal.GetLastPInvokeError() == 22; // EINVAL: end of this validated ACL
            }
            finally
            {
                MacFreeAcl(acl);
            }
        }

        // Public native ABI layouts for the supported 64-bit processes. Only fields read here are declared.
        [StructLayout(LayoutKind.Explicit, Size = 256)]
        private struct LinuxStatData
        {
            [FieldOffset(0)] public uint Mask;
            [FieldOffset(16)] public uint Links;
            [FieldOffset(20)] public uint Owner;
            [FieldOffset(28)] public ushort Mode;
            [FieldOffset(40)] public ulong Size;
        }

        [StructLayout(LayoutKind.Explicit, Size = 120)]
        private struct LinuxFileSystemData
        {
            [FieldOffset(0)] public ulong Type;
        }

        [StructLayout(LayoutKind.Explicit, Size = 144)]
        private struct MacStatData
        {
            [FieldOffset(4)] public ushort Mode;
            [FieldOffset(6)] public ushort Links;
            [FieldOffset(16)] public uint Owner;
            [FieldOffset(96)] public long Size;
        }

        [StructLayout(LayoutKind.Explicit, Size = 2168)]
        private struct MacFileSystemData
        {
            [FieldOffset(64)] public uint Flags;
            [FieldOffset(72)] public uint Type;
            [FieldOffset(76)] public byte NullTerminator;
        }

        [DllImport("libc", EntryPoint = "statx")]
        private static extern int LinuxStat(int fd, string name, int flags, uint mask, out LinuxStatData stat);
        [DllImport("libc", EntryPoint = "fstatfs")]
        private static extern int LinuxFileSystem(int fd, out LinuxFileSystemData stat);
        [DllImport("libSystem.B.dylib", EntryPoint = "fstatfs")]
        private static extern int MacFileSystem(int fd, out MacFileSystemData stat);
        [DllImport("libSystem.B.dylib", EntryPoint = "fstatfs$INODE64")]
        private static extern int MacFileSystemX64(int fd, out MacFileSystemData stat);
        [DllImport("libSystem.B.dylib", EntryPoint = "fstatx_np")]
        private static extern int MacStat(int fd, out MacStatData stat, IntPtr security);
        [DllImport("libSystem.B.dylib", EntryPoint = "fstatx_np$INODE64")]
        private static extern int MacStatX64(int fd, out MacStatData stat, IntPtr security);
        [DllImport("libSystem.B.dylib", EntryPoint = "filesec_init")]
        private static extern IntPtr MacInitSecurity();
        [DllImport("libSystem.B.dylib", EntryPoint = "filesec_free")]
        private static extern void MacFreeSecurity(IntPtr security);
        [DllImport("libSystem.B.dylib", EntryPoint = "filesec_get_property", SetLastError = true)]
        private static extern int MacGetSecurity(IntPtr security, int property, out IntPtr value);
        [DllImport("libSystem.B.dylib", EntryPoint = "acl_get_entry", SetLastError = true)]
        private static extern int MacAclEntry(IntPtr acl, int position, out IntPtr entry);
        [DllImport("libSystem.B.dylib", EntryPoint = "acl_get_tag_type")]
        private static extern int MacAclTag(IntPtr entry, out int tag);
        [DllImport("libSystem.B.dylib", EntryPoint = "acl_free")]
        private static extern int MacFreeAcl(IntPtr acl);
    }
}
