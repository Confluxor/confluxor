using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core.Scheduling;

namespace Orchestrix.Worker.Management;

internal static partial class WorkspaceNameConfiguration
{
    internal sealed record Manifest([property: JsonRequired] int Version, [property: JsonRequired] Guid Deployment,
        [property: JsonRequired] bool ManagePersonal, [property: JsonRequired] WorkspaceNameEnrollment[] Workspaces);
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(Manifest))]
    private sealed partial class WorkspaceNamePolicyJson : JsonSerializerContext;

    internal static WorkspaceNamePolicy? Read(Func<string, string?> environment, Guid? deployment)
    {
        var file = environment("ORCHESTRIX_MANAGEMENT_WORKSPACE_NAMES_FILE");
        var pin = environment("ORCHESTRIX_MANAGEMENT_WORKSPACE_NAMES_SHA256");
        if (file == null && pin == null) return null;
        if (file == null || !Path.IsPathFullyQualified(file) || deployment is null || !WorkspaceNamePolicy.IsDigest(pin))
            throw new InvalidDataException("Workspace name ownership requires a pinned deployment file.");
        byte[] ReadBytes()
        {
            using var input = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(file) : PosixPrivateStorage.OpenDeploymentFile(file);
            if (input.Length is < 1 or > 524288) throw new InvalidDataException("Invalid workspace ownership file size.");
            var bytes = new byte[(int)input.Length];
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1) throw new InvalidDataException("Workspace ownership changed during read.");
            return bytes;
        }
        var initial = ReadBytes();
        if (Convert.ToHexStringLower(SHA256.HashData(initial)) != pin) throw new InvalidDataException("Workspace name ownership differs from approved input.");
        var value = JsonSerializer.Deserialize(initial, WorkspaceNamePolicyJson.Default.Manifest);
        if (value is not { Version: 1, Workspaces: not null } || value.Deployment != deployment) throw new InvalidDataException("Invalid workspace name declaration.");
        var retired = 0;
        bool Current()
        {
            if (Volatile.Read(ref retired) != 0) return false;
            try
            {
                if (Convert.ToHexStringLower(SHA256.HashData(ReadBytes())) == pin)
                    return Volatile.Read(ref retired) == 0;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
            Interlocked.Exchange(ref retired, 1);
            return false;
        }
        return new(deployment.Value, pin!, value.ManagePersonal, value.Workspaces, Current);
    }
}
