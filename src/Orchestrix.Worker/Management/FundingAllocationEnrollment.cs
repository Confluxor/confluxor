using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Management;

internal sealed partial class FundingAllocationEnrollment
{
    private sealed record Declaration(int Version, Guid Deployment, FundingAllocationPool[] Pools);
    private readonly string file;
    private readonly string digest;
    private readonly Dictionary<ResourceKind, FundingAllocationPool> pools;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(Declaration))]
    private sealed partial class FundingAllocationEnrollmentWire : JsonSerializerContext;

    internal FundingAllocationEnrollment(string file, string digest, Guid deployment)
    {
        if (!Path.IsPathFullyQualified(file) || !EngineeringGenerationInventory.Digest(digest) || deployment == Guid.Empty)
            throw new InvalidDataException("Funding allocations require a private independently pinned inventory.");
        this.file = file;
        this.digest = digest;
        using var input = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(file) : PosixPrivateStorage.OpenDeploymentFile(file);
        if (input.Length is <= 0 or > 8192) throw new InvalidDataException("Funding allocation inventory length.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1 || Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest)
            throw new InvalidDataException("Funding allocation inventory differs from approval.");
        var enrollment = JsonSerializer.Deserialize(bytes, FundingAllocationEnrollmentWire.Default.Declaration);
        if (enrollment is not { Version: 1, Pools.Length: > 0 and <= 2 } || enrollment.Deployment != deployment ||
            enrollment.Pools.Any(pool => pool is null || !pool.Valid) ||
            enrollment.Pools.Select(pool => pool.Resource).Distinct().Count() != enrollment.Pools.Length ||
            enrollment.Pools.Select(pool => pool.Account).Distinct().Count() != enrollment.Pools.Length)
            throw new InvalidDataException("Invalid enrolled funding allocation pools.");
        pools = enrollment.Pools.ToDictionary(pool => pool.Resource);
    }

    internal FundingAllocationPool? Find(ResourceKind resource) => pools.GetValueOrDefault(resource);
    internal bool Current()
    {
        try { return EngineeringGenerations.FileMatches(file, digest, 8192); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { return false; }
    }
}
