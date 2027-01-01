using System.Runtime.Versioning;
using System.Text.Json;

namespace Confluxor.CredentialGuard;

/// <summary>
/// Settings written by the installer. Only root or the guard's own account may be able to change the file. The sign-in,
/// the owner's key and the proof belong together: without all of them the guard serves none.
/// <c>RevocationListDirectory</c> is optional and off by default.
/// </summary>
internal sealed record GuardConfiguration(int Version, uint OwnerUserId, uint SenderUserId, uint GuardUserId, string SocketDirectory,
    string? SignInDirectory = null, string? OwnerApprovalKey = null, string? ProofKeyDirectory = null, GuardProofSettings? Proof = null,
    string? RevocationListDirectory = null)
{
    private const int MaximumBytes = 4096;

    internal GuardCallers Callers => new(OwnerUserId, SenderUserId, GuardUserId);

    private bool Complete => SignInDirectory is null == OwnerApprovalKey is null && SignInDirectory is null == ProofKeyDirectory is null &&
        SignInDirectory is null == Proof is null &&
        (RevocationListDirectory is null || SignInDirectory is not null && Path.IsPathFullyQualified(RevocationListDirectory));

    [UnsupportedOSPlatform("windows")]
    internal static GuardConfiguration Load(string path)
    {
        using var file = GuardInstalledFiles.OpenFile(path);
        var bytes = new byte[MaximumBytes + 1];
        var length = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        if (length > MaximumBytes || JsonSerializer.Deserialize<GuardConfiguration>(bytes.AsSpan(0, length), GuardMessages.Json)
            is not { Version: 1, Callers.Valid: true, Complete: true } configuration)
            throw new InvalidDataException("The credential guard's settings are invalid.");
        return configuration;
    }
}
