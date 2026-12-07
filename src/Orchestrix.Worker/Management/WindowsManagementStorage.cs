using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Orchestrix.Worker.Management;

[SupportedOSPlatform("windows")]
internal static class WindowsManagementStorage
{
    // A service may trust the machine administrators and SYSTEM. Other local users must
    // be unable to replace an ancestor or read/write the state files, including after restart.
    private const FileSystemRights Replace = FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
        FileSystemRights.WriteAttributes | FileSystemRights.WriteExtendedAttributes |
        FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

    internal static void VerifyDirectory(DirectoryInfo directory)
    {
        var root = directory.Root;
        if (root.FullName.Length != 3 || !char.IsAsciiLetter(root.FullName[0]) ||
            directory.FullName.AsSpan(2).Contains(':') || new DriveInfo(root.FullName).DriveType != DriveType.Fixed ||
            !string.Equals(new DriveInfo(root.FullName).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Management state requires a fixed local NTFS volume.");
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("Missing service identity.");
        for (DirectoryInfo? node = directory; node is not null; node = node.Parent)
        {
            if ((node.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Management state includes a reparse point.");
            VerifyAcl(node.GetAccessControl(), user, privateObject: node == directory);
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

    internal static X509Certificate2 LoadCertificate(string pin)
    {
        if (pin.Length != 64 || !pin.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("Invalid LocalMachine certificate SHA-256 pin.");
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        var matches = store.Certificates.FindByThumbprint(HashAlgorithmName.SHA256, pin);
        if (matches.Count == 1 && matches[0].HasPrivateKey) return matches[0];
        foreach (var certificate in matches) certificate.Dispose();
        throw new InvalidOperationException("Expected one purpose-selected certificate with an accessible private key.");
    }
}
