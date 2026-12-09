using System.Runtime.Versioning;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Orchestrix.Worker.Management;

[SupportedOSPlatform("windows")]
internal static class WindowsManagementStorage
{
    // A service may trust the machine administrators and SYSTEM. Other local users must
    // be unable to replace an ancestor or read/write the state files, including after restart.
    private const FileSystemRights Replace = FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
        FileSystemRights.WriteAttributes | FileSystemRights.WriteExtendedAttributes |
        FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

    private const uint ReadAttributes = 0x0080;
    private const uint GenericRead = 0x80000000;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;

    internal static void VerifyDirectory(DirectoryInfo directory)
    {
        RequireLocalNtfs(directory);
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("Missing service identity.");
        for (DirectoryInfo? node = directory; node is not null; node = node.Parent)
        {
            if ((node.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Management state includes a reparse point.");
            VerifyAcl(node.GetAccessControl(), user, privateObject: node == directory);
        }
    }

    private static void RequireLocalNtfs(DirectoryInfo directory)
    {
        var root = directory.Root;
        if (root.FullName.Length != 3 || !char.IsAsciiLetter(root.FullName[0]) ||
            directory.FullName.AsSpan(2).Contains(':') || new DriveInfo(root.FullName).DriveType != DriveType.Fixed ||
            !string.Equals(new DriveInfo(root.FullName).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Management state requires a fixed local NTFS volume.");
    }

    private static DirectoryHandles HoldDirectory(DirectoryInfo directory, SecurityIdentifier user)
    {
        RequireLocalNtfs(directory);
        var ancestors = new Stack<DirectoryInfo>();
        for (DirectoryInfo? node = directory; node is not null; node = node.Parent)
            ancestors.Push(node);

        var handles = new DirectoryHandles();
        try
        {
            while (ancestors.TryPop(out var node))
            {
                // Hold the checked ancestor without delete sharing before resolving its child.
                var handle = OpenHandle(node.FullName, ReadAttributes, FileShare.Read | FileShare.Write, BackupSemantics);
                handles.Add(handle);
                VerifyOpenedName(handle, node.FullName);
                var info = FileInformation(handle);
                if ((info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != FileAttributes.Directory)
                    throw new InvalidOperationException("Management state includes an invalid directory component.");
                VerifyAcl(node.GetAccessControl(), user, privateObject: node == directory);
            }
            return handles;
        }
        catch
        {
            handles.Dispose();
            throw;
        }
    }

    private sealed class DirectoryHandles : IDisposable
    {
        private readonly Stack<SafeFileHandle> handles = new();
        internal void Add(SafeFileHandle handle) => handles.Push(handle);
        internal string Identity => FileInformation(handles.Peek()).Identity;
        public void Dispose()
        {
            while (handles.TryPop(out var handle))
                handle.Dispose();
        }
    }

    internal static void VerifyFile(FileStream stream)
    {
        using var identity = WindowsIdentity.GetCurrent();
        VerifyAcl(stream.GetAccessControl(), identity.User ?? throw new InvalidOperationException("Missing service identity."), true);
    }

    private static void VerifyAcl(FileSystemSecurity security, SecurityIdentifier service, bool privateObject)
    {
        bool Trusted(SecurityIdentifier sid) => sid.Equals(service) || sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
            sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
        var descriptor = new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0);
        if (descriptor.Owner is null || !Trusted(descriptor.Owner) || descriptor.DiscretionaryAcl is null)
            throw new InvalidOperationException("Untrusted state ownership or missing discretionary ACL.");
        foreach (GenericAce rule in descriptor.DiscretionaryAcl)
        {
            if (rule is not CommonAce ace || ace.IsCallback)
                throw new InvalidOperationException("Unsupported state ACL entry.");
            if (ace.AceQualifier == AceQualifier.AccessDenied) continue;
            if (ace.AceQualifier != AceQualifier.AccessAllowed)
                throw new InvalidOperationException("Unsupported state access qualifier.");
            if (Trusted(ace.SecurityIdentifier)) continue;
            if (!privateObject && (ace.AceFlags & AceFlags.InheritOnly) != 0) continue;
            // Generic write/all must also be denied if a filesystem returns unmapped masks.
            if (privateObject || (ace.AccessMask & ((int)Replace | 0x50000000)) != 0)
                throw new InvalidOperationException("Management state ACL permits an untrusted principal.");
        }
    }

    internal static ManagementAccess LoadManagementAccess(string path)
    {
        using var stream = OpenPrivateFile(path);
        // Two fixed 64-character ASCII tokens, each followed by a single LF.
        if (stream.Length != 130)
            throw new InvalidOperationException("Invalid management grant frames.");
        using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false);
        return ManagementAccess.Load("stdin", _ => null, reader);
    }

    internal static string LoadDatabasePassword(string directory, bool rehearsal)
    {
        const int maximumBytes = 4096;
        var bytes = new byte[maximumBytes + 1];
        try
        {
            if (!Path.IsPathFullyQualified(directory) || directory != Path.GetFullPath(directory))
                throw new InvalidOperationException();
            var path = Path.Combine(directory, rehearsal ? "test-runtime" : "production-runtime");
            using var stream = OpenPrivateFile(path);
            var length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (length == 0 || length > maximumBytes)
                throw new InvalidOperationException();
            if (bytes[length - 1] == '\n')
            {
                length--;
                if (length > 0 && bytes[length - 1] == '\r')
                    length--;
            }
            var password = new UTF8Encoding(false, true).GetString(bytes, 0, length);
            if (string.IsNullOrWhiteSpace(password) || password.Any(c => char.IsControl(c) || c == '\uFEFF'))
                throw new InvalidOperationException();
            return password;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            DecoderFallbackException or InvalidOperationException)
        {
            throw new InvalidOperationException("The Windows database credential is unavailable or could not be verified.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal static IDisposable HoldPrivateDirectory(string path)
    {
        RequireCanonicalPath(path);
        using var identity = WindowsIdentity.GetCurrent();
        return HoldDirectory(new DirectoryInfo(path),
            identity.User ?? throw new InvalidOperationException("Missing service identity."));
    }

    internal static string DirectoryIdentity(string path)
    {
        RequireCanonicalPath(path);
        using var identity = WindowsIdentity.GetCurrent();
        using var directory = HoldDirectory(new DirectoryInfo(path),
            identity.User ?? throw new InvalidOperationException("Missing service identity."));
        return directory.Identity;
    }

    internal static string EnsurePrivateChildDirectory(string parent, string name)
    {
        using var ancestry = HoldPrivateDirectory(parent);
        var path = Path.Combine(parent, name);
        RequireCanonicalPath(path);
        if (!string.Equals(Path.GetDirectoryName(path), parent, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A direct private NTFS child is required.");
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("Missing service identity.");
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).Create(acl);
        using var child = HoldPrivateDirectory(path);
        return path;
    }

    internal static void VerifyPrivateTree(string path, CancellationToken token)
    {
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((path, 0));
        int entries = 0;
        while (pending.TryPop(out var next))
        {
            using var directory = HoldPrivateDirectory(next.Path);
            foreach (var entry in Directory.EnumerateFileSystemEntries(next.Path))
            {
                token.ThrowIfCancellationRequested();
                if (++entries > 32768 || next.Depth >= 32)
                    throw new IOException("The private NTFS tree exceeds the verification limit.");
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("A private NTFS tree contains a redirected entry.");
                if ((attributes & FileAttributes.Directory) != 0) pending.Push((entry, next.Depth + 1));
                else using (OpenPrivateFile(entry)) { }
            }
        }
    }

    internal static void PublishPrivateFile(string source, string destination, bool allowPrivateMove = false)
    {
        // Same-volume rename only. Existing names, including reparse points, are never replaced.
        RequireCanonicalPath(source);
        RequireCanonicalPath(destination);
        using var from = allowPrivateMove ? HoldPrivateDirectory(Path.GetDirectoryName(source)!) : null;
        using var to = allowPrivateMove ? HoldPrivateDirectory(Path.GetDirectoryName(destination)!) : null;
        if ((!allowPrivateMove && !string.Equals(Path.GetDirectoryName(source), Path.GetDirectoryName(destination), StringComparison.OrdinalIgnoreCase)) ||
            !MoveFileEx(source, destination, 0x00000008)) // MOVEFILE_WRITE_THROUGH
            throw new IOException("Could not publish the private NTFS file.");
    }

    // Caller holds the exclusive archive-set gate across validation and atomic inventory replacement.
    internal static void PublishPrivateInventory(string source, string destination)
    {
        if (!string.Equals(Path.GetDirectoryName(source), Path.GetDirectoryName(destination), StringComparison.OrdinalIgnoreCase))
            throw new IOException("The archive inventory needs a same-directory replacement.");
        RequireCanonicalPath(destination);
        using var directory = HoldPrivateDirectory(Path.GetDirectoryName(destination)!);
        using (OpenPrivateFile(source)) { }
        try
        {
            _ = File.GetAttributes(destination);
        }
        catch (FileNotFoundException)
        {
            PublishPrivateFile(source, destination);
            return;
        }
        using (OpenPrivateFile(destination)) { }
        // MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH on the already verified private NTFS directory.
        if (!MoveFileEx(source, destination, 0x00000009))
            throw new IOException("Could not replace the private NTFS inventory.");
    }

    internal static FileStream CreatePrivateFile(string path)
    {
        RequireCanonicalPath(path);
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("Missing service identity.");
        var acl = new FileSecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
        var stream = new FileInfo(path).Create(FileMode.CreateNew,
            FileSystemRights.Write | FileSystemRights.ReadPermissions, FileShare.None, 4096, FileOptions.None, acl);
        try
        {
            VerifyOpenedName(stream.SafeFileHandle, path);
            VerifyPrivateLeaf(stream.SafeFileHandle);
            VerifyAcl(stream.GetAccessControl(), user, privateObject: true);
            return stream;
        }
        catch
        {
            stream.Dispose();
            File.Delete(path);
            throw;
        }
    }

    internal static void RequireCanonicalPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) ||
            path[1] != ':' || path[2] != '\\' || path != Path.GetFullPath(path) || path.AsSpan(2).Contains(':') ||
            path.AsSpan(2).Contains('/') || path.Length > 3 && path[3..].Split('\\').Any(InvalidPart))
            throw new InvalidOperationException("A canonical local NTFS path is required.");

        static bool InvalidPart(string part)
        {
            if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return true;
            var stem = part.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
            return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                    stem.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(stem[3]);
        }
    }

    internal static FileStream OpenPrivateFile(string path, bool exclusive = false)
    {
        RequireCanonicalPath(path);
        var file = new FileInfo(path);
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("Missing service identity.");
        using var chain = HoldDirectory(file.Directory ?? throw new InvalidOperationException("Missing grant directory."), user);
        var handle = OpenHandle(file.FullName, GenericRead, exclusive ? FileShare.None : FileShare.Read);
        try
        {
            VerifyOpenedName(handle, path);
            VerifyPrivateLeaf(handle);
            var stream = new FileStream(handle, FileAccess.Read);
            try
            {
                VerifyAcl(stream.GetAccessControl(), user, privateObject: true);
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static void VerifyPrivateLeaf(SafeFileHandle handle)
    {
        var info = FileInformation(handle);
        if (info.LinkCount != 1 ||
            (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
            throw new InvalidOperationException("A private regular NTFS file with one link is required.");
    }

    private static SafeFileHandle OpenHandle(string path, uint access, FileShare share, uint options = 0)
    {
        var handle = CreateFile(path, access, share, IntPtr.Zero, OpenExisting, OpenReparsePoint | options, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        handle.Dispose();
        throw new IOException("Could not open the private NTFS path.");
    }

    private static WindowsFileInformation FileInformation(SafeFileHandle handle) =>
        GetFileInformationByHandle(handle, out var info)
            ? info : throw new IOException("Could not verify the open NTFS object.");

    private static void VerifyOpenedName(SafeFileHandle handle, string path)
    {
        var name = new StringBuilder(path.Length + 8);
        var length = GetFinalPathNameByHandle(handle, name, (uint)name.Capacity, 0);
        if (length == 0 || length >= name.Capacity ||
            !string.Equals(name.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The opened NTFS object has a different canonical path.");
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string source, string destination, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint size, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileInformation
    {
        internal FileAttributes Attributes;
        private System.Runtime.InteropServices.ComTypes.FILETIME creation, access, write;
        private uint volumeSerial, sizeHigh, sizeLow;
        internal uint LinkCount;
        private uint indexHigh, indexLow;
        internal string Identity => $"{volumeSerial:X8}{indexHigh:X8}{indexLow:X8}";
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out WindowsFileInformation info);

    internal static X509Certificate2 LoadCertificate(string pin)
    {
        if (pin.Length != 64 || !pin.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("Invalid LocalMachine certificate SHA-256 pin.");
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        var matches = store.Certificates.FindByThumbprint(HashAlgorithmName.SHA256, pin);
        try
        {
            if (matches.Count != 1 || !CanServeLoopback(matches[0]))
                throw new InvalidOperationException("Expected a valid, usable loopback TLS server certificate.");
            return new X509Certificate2(matches[0]);
        }
        finally
        {
            foreach (var certificate in matches) certificate.Dispose();
        }
    }

    private static bool CanServeLoopback(X509Certificate2 certificate)
    {
        var now = DateTime.UtcNow;
        if (!certificate.HasPrivateKey || now < certificate.NotBefore.ToUniversalTime() ||
            now >= certificate.NotAfter.ToUniversalTime() ||
            !certificate.MatchesHostname("127.0.0.1", allowWildcards: false, allowCommonName: false) ||
            !certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>()
                .Any(ext => ext.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == "1.3.6.1.5.5.7.3.1")) ||
            certificate.Extensions.OfType<X509KeyUsageExtension>()
                .Any(ext => !ext.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature)))
            return false;

        // A store entry can point to a private key that the service identity cannot use.
        // Exercise that key before starting queue admission. Client trust is checked on each connection.
        var challenge = RandomNumberGenerator.GetBytes(32);
        using var rsa = certificate.GetRSAPrivateKey();
        if (rsa is not null)
        {
            using var verifier = certificate.GetRSAPublicKey();
            var proof = rsa.SignData(challenge, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            return verifier?.VerifyData(challenge, proof, HashAlgorithmName.SHA256, RSASignaturePadding.Pss) == true;
        }
        using var ecdsa = certificate.GetECDsaPrivateKey();
        using var publicKey = certificate.GetECDsaPublicKey();
        return ecdsa is not null && publicKey is not null &&
            publicKey.VerifyData(challenge, ecdsa.SignData(challenge, HashAlgorithmName.SHA256), HashAlgorithmName.SHA256);
    }
}
