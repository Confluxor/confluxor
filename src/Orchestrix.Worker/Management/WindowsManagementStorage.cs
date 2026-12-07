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

    internal static ManagementAccess LoadManagementAccess(string path)
    {
        var file = new FileInfo(path);
        VerifyDirectory(file.Directory ?? throw new InvalidOperationException("Missing grant directory."));
        if ((file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
            throw new InvalidOperationException("Management grants require a private regular file.");
        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        VerifyFile(stream);
        // Two fixed 64-character ASCII tokens, each followed by a single LF.
        if (stream.Length != 130)
            throw new InvalidOperationException("Invalid management grant frames.");
        using var reader = new StreamReader(stream, System.Text.Encoding.ASCII, detectEncodingFromByteOrderMarks: false);
        return ManagementAccess.Load("stdin", _ => null, reader);
    }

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
