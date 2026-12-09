using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Orchestrix.Worker.Management;

namespace Orchestrix.Worker.Workflows;

/// <summary>Deployment-owned, per-repository SSH identity and independently qualified executables.</summary>
public sealed record GitOpenSshProfile(string ClientPath, string ClientSha256, string HostCheckPath,
    string HostCheckSha256, string IdentityPath, string Ed25519HostKey);

[UnsupportedOSPlatform("windows")]
internal static class GitOpenSshTransport
{
    private const int LogLimit = 131072;

    internal static bool Available(GitOpenSshProfile profile)
    {
        try { Validate(profile); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private static void Validate(GitOpenSshProfile profile)
    {
        ValidateTool(profile.ClientPath, profile.ClientSha256);
        ValidateTool(profile.HostCheckPath, profile.HostCheckSha256);
        ValidatePath(profile.IdentityPath);
        using var parent = PosixPrivateStorage.OpenDirectory(Path.GetDirectoryName(profile.IdentityPath)!);
        using var identity = PosixPrivateStorage.OpenReceipt(parent, Path.GetFileName(profile.IdentityPath))
            ?? throw new IOException("The dedicated SSH identity is unavailable.");
        Span<byte> key = stackalloc byte[51];
        if (profile.Ed25519HostKey?.Length != 68 ||
            !Convert.TryFromBase64String(profile.Ed25519HostKey, key, out var count) || count != key.Length ||
            !key[..19].SequenceEqual("\0\0\0\vssh-ed25519\0\0\0 "u8) ||
            Convert.ToBase64String(key) != profile.Ed25519HostKey)
            throw new IOException("The dedicated SSH host key is invalid.");
    }

    private static void ValidatePath(string path)
    {
        // These paths pass through Git's shell and the OpenSSH KnownHostsCommand tokenizer.
        if (string.IsNullOrEmpty(path) || path.Length > 1024 || !Path.IsPathFullyQualified(path) ||
            path != Path.GetFullPath(path) ||
            path.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '.' or '_')))
            throw new IOException("SSH composition requires canonical deployment-owned paths.");
    }

    private static void ValidateTool(string path, string digest)
    {
        ValidatePath(path);
        if (PosixPrivateStorage.VerifyTool(path) != path || digest?.Length != 64 || !digest.All(char.IsAsciiHexDigit))
            throw new IOException("The qualified SSH executable is unavailable.");
        using var stream = File.OpenRead(path);
        if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(digest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The SSH executable identity differs.");
    }

    internal static string Configure(ProcessStartInfo start, GitOpenSshProfile profile)
    {
        Validate(profile);
        var path = Path.Combine(start.WorkingDirectory, "git-ssh-" + Guid.NewGuid().ToString("N") + ".log");
        ValidatePath(path);
        using (new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite })) { }
        // Git supplies only the GitHub host and the validated repository command. The helper supplies
        // a stored key only after checking this OpenSSH process's selected KEX, before user auth.
        var command = $"{profile.ClientPath} -F /dev/null -v -E {path} -i {profile.IdentityPath} " +
            "-o KexAlgorithms=mlkem768x25519-sha256 -o HostKeyAlgorithms=ssh-ed25519 -o BatchMode=yes " +
            "-o StrictHostKeyChecking=yes -o UserKnownHostsFile=/dev/null -o GlobalKnownHostsFile=/dev/null " +
            "-o IdentityAgent=none -o IdentitiesOnly=yes -o CertificateFile=none -o PreferredAuthentications=publickey " +
            "-o ForwardAgent=no -o ClearAllForwardings=yes -o ControlMaster=no -o ControlPath=none -o RequestTTY=no " +
            "-o VerifyHostKeyDNS=no -o CheckHostIP=no -o UpdateHostKeys=no -o HostKeyAlias=github.com " +
            $"-o 'KnownHostsCommand={profile.HostCheckPath} github.com {profile.Ed25519HostKey} {path} %I %H %t %K'";
        start.Environment["LC_ALL"] = "C";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "ssh";
        start.Environment["GIT_SSH_VARIANT"] = "ssh";
        start.Environment["GIT_SSH_COMMAND"] = command;
        return path;
    }

    internal static bool Confirm(string path)
    {
        using var parent = PosixPrivateStorage.OpenDirectory(Path.GetDirectoryName(path)!);
        using var handle = PosixPrivateStorage.OpenReceipt(parent, Path.GetFileName(path));
        if (handle is null) return false;
        using var stream = new FileStream(handle, FileAccess.Read);
        if (stream.Length is <= 0 or > LogLimit) return false;
        var data = new byte[(int)stream.Length];
        stream.ReadExactly(data);
        return data[^1] == (byte)'\n' && stream.ReadByte() == -1 && OpenSshHybridEvidence.Read(Encoding.UTF8.GetString(data)) ==
            OpenSshHybridEvidence.Result.Verified;
    }
}
