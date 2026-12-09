using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core.Workflows;
using Orchestrix.Core.Observability;

namespace Orchestrix.Worker.Management;

internal sealed partial class InstallationEvaluationEnrollment
{
    private sealed record Declaration(int Version, Guid Deployment, Guid Workspace, InstallationEvaluationRule[] Rules);
    private readonly string path;
    private readonly string pin;
    private readonly Declaration declared;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(Declaration))]
    private sealed partial class EvaluationDeclarationWire : JsonSerializerContext;

    internal InstallationEvaluationEnrollment(string path, string pin, Guid deployment, Guid workspace)
    {
        if (!Path.IsPathFullyQualified(path) || !EngineeringGenerationInventory.Digest(pin) || deployment == Guid.Empty || workspace == Guid.Empty)
            throw new InvalidDataException("Installation evaluation requires an independently pinned operations cohort.");
        this.path = path;
        this.pin = pin;
        using var input = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(path) : PosixPrivateStorage.OpenDeploymentFile(path);
        if (input.Length is <= 0 or > 8192) throw new InvalidDataException("Installation evaluation inventory length.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1 || Convert.ToHexStringLower(SHA256.HashData(bytes)) != pin)
            throw new InvalidDataException("Installation evaluation inventory differs from approval.");
        declared = JsonSerializer.Deserialize(bytes, EvaluationDeclarationWire.Default.Declaration)
            ?? throw new InvalidDataException("Missing installation evaluation declaration.");
        if (declared is not { Version: 1, Rules.Length: > 0 and <= 16 } || declared.Deployment != deployment || declared.Workspace != workspace ||
            declared.Rules.Any(rule => rule is null || rule.Rule == Guid.Empty || rule.Version is < 1 or > 1024 ||
                !EngineeringGenerationInventory.Digest(rule.PolicySha256)) ||
            declared.Rules.Select(rule => (rule.Rule, rule.Drift)).Distinct().Count() != declared.Rules.Length)
            throw new InvalidDataException("Invalid installation evaluation cohort.");
    }

    internal Guid Workspace => declared.Workspace;
    internal InstallationEvaluationRule[] Rules(bool drift) => declared.Rules.Where(rule => rule.Drift == drift).ToArray();
    internal bool Current()
    {
        try { return EngineeringGenerations.FileMatches(path, pin, 8192); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { return false; }
    }
}
