using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Worker.Management;

internal sealed record RecoveredMembership(int Version, string CutoffSha256, DateTimeOffset Cutoff,
    DateTimeOffset ObservedAt, ImmutableArray<MembershipEvent> Events)
{
    internal static RecoveredMembership Load(string path, string? digest, string? cutoff)
    {
        const int limit = 16 * 1024 * 1024;
        if (!Path.IsPathFullyQualified(path) || !IsDigest(digest) || !IsDigest(cutoff))
            throw new InvalidOperationException("Recovery requires separately supplied membership and cutoff digests.");
        using var file = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(path)
            : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is < 1 or > limit)
            throw new InvalidOperationException("Invalid recovery membership data size.");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1 ||
            !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(digest!), SHA256.HashData(bytes)))
            throw new InvalidOperationException("Recovery membership snapshot digest mismatch.");

        var options = new JsonSerializerOptions
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowDuplicateProperties = false,
            RespectRequiredConstructorParameters = true,
            RespectNullableAnnotations = true
        };
        var data = JsonSerializer.Deserialize<RecoveredMembership>(bytes, options);
        if (data is not { Version: 1 } || !string.Equals(data.CutoffSha256, cutoff, StringComparison.OrdinalIgnoreCase) ||
            data.Events.IsDefaultOrEmpty || data.Events.Any(row => row?.Membership is null))
            throw new InvalidOperationException("Recovery membership snapshot does not match the approved cutoff.");
        return data;
    }

    private static bool IsDigest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
}
