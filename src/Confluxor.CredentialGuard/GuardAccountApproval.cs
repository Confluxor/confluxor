using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Confluxor.Worker.Management;
using Microsoft.Win32.SafeHandles;
using NativeMetadata = Confluxor.Persistence.PostgreSql.PostgreSqlMountedCredential.Native;

namespace Confluxor.CredentialGuard;

/// <summary>
/// An administrator's approval of one change to another ChatGPT account. Root writes the file and the guard only reads
/// it. The guard remembers the last used approval itself, so it does not need to remove the file.
/// </summary>
[UnsupportedOSPlatform("windows")]
internal sealed class GuardAccountApproval(string path, TimeProvider clock, uint owner = 0)
{
    private const string Purpose = "confluxor-chatgpt-account-change-v1";
    private const int MaximumBytes = 4096;
    private static readonly TimeSpan Life = TimeSpan.FromMinutes(10);

    private sealed record Approval(int Version, string Purpose, string Installation, Guid Id, long IssuedUnixMs);

    /// <summary>Whether the folder belongs to the approver and nobody else can write in it. A shared folder such as /tmp does not count.</summary>
    internal static bool Closed(uint owner, uint folderOwner, uint mode) => folderOwner == owner && (mode & 0x12) == 0;

    /// <summary>The number of the current approval for this installation, or null.</summary>
    internal Guid? Current(string installation)
    {
        try
        {
            using var folder = PosixPrivateStorage.OpenDirectory(Path.GetDirectoryName(path)!, requirePrivate: false);
            var (folderOwner, mode) = Entry(folder);
            if (!Closed(owner, folderOwner, mode)) return null;
            using var file = PosixPrivateStorage.OpenSourceFile(folder, Path.GetFileName(path)); // In the same, already checked folder.
            if (Entry(file.SafeFileHandle).Owner != owner) return null;
            var bytes = new byte[MaximumBytes + 1];
            var length = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (length > MaximumBytes || JsonSerializer.Deserialize<Approval>(bytes.AsSpan(0, length), GuardMessages.Json)
                is not { Version: 1, Purpose: Purpose } approval || approval.Installation != installation || approval.Id == Guid.Empty)
                return null;
            var age = clock.GetUtcNow() - DateTimeOffset.FromUnixTimeMilliseconds(approval.IssuedUnixMs);
            return age >= TimeSpan.Zero && age < Life ? approval.Id : null;
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or ArgumentException) { return null; }
    }

    private static (uint Owner, uint Mode) Entry(SafeFileHandle handle)
    {
        var descriptor = handle.DangerousGetHandle().ToInt32();
        var entry = OperatingSystem.IsMacOS()
            ? NativeMetadata.ReadMac(descriptor, RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
            : NativeMetadata.ReadLinux(descriptor);
        return (entry.Owner, entry.Mode);
    }
}
