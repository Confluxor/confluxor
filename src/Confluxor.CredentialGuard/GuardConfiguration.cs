using System.Runtime.Versioning;
using System.Text.Json;
using Confluxor.Worker.Management;

namespace Confluxor.CredentialGuard;

/// <summary>Settings written by the installer. Only root or the guard's own account may be able to change the file.</summary>
internal sealed record GuardConfiguration(int Version, uint OwnerUserId, uint SenderUserId, uint GuardUserId, string SocketDirectory,
    string? SignInDirectory = null)
{
    private const int MaximumBytes = 4096;

    internal GuardCallers Callers => new(OwnerUserId, SenderUserId, GuardUserId);

    [UnsupportedOSPlatform("windows")]
    internal static GuardConfiguration Load(string path)
    {
        using var file = PosixPrivateStorage.OpenDeploymentFile(path);
        var bytes = new byte[MaximumBytes + 1];
        var length = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        if (length > MaximumBytes || JsonSerializer.Deserialize<GuardConfiguration>(bytes.AsSpan(0, length), GuardMessages.Json)
            is not { Version: 1, Callers.Valid: true } configuration)
            throw new InvalidDataException("The credential guard's settings are invalid.");
        return configuration;
    }
}
