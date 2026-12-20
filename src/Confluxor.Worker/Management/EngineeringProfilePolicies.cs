using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core.Workflows;
using Confluxor.Core.Scheduling;

namespace Confluxor.Worker.Management;

/// <summary>Operator-enrolled policy identities. Project settings never issue repository credentials.</summary>
internal sealed partial class EngineeringProfilePolicies
{
    private const int MaximumBytes = 65536;
    private sealed record Inventory([property: JsonRequired] int Version, [property: JsonRequired] Policy[] Policies);
    internal sealed record Policy(
        [property: JsonRequired] Guid Id,
        [property: JsonRequired] Guid Workspace,
        [property: JsonRequired] Guid Project,
        [property: JsonRequired] Guid Repository,
        [property: JsonRequired] string SourceKind,
        [property: JsonRequired] string SourcePolicy,
        [property: JsonRequired] string? ExecutionPolicy,
        [property: JsonRequired] Guid[] Principals,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? WorkSourceConnection = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? WorkSourceContainer = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool PreSubmit = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EngineeringImportedTaskPin? ImportedTask = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] BuildExecutionPolicy? BuildPolicy = null);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(Inventory))]
    [JsonSerializable(typeof(Policy))]
    private sealed partial class EngineeringProfilePoliciesWire : JsonSerializerContext;

    private readonly string path;
    private readonly string pin;
    private readonly Dictionary<Guid, (EngineeringProfileBinding Binding, Policy Policy)> entries;

    private EngineeringProfilePolicies(string path, string pin, Dictionary<Guid, (EngineeringProfileBinding, Policy)> entries) =>
        (this.path, this.pin, this.entries) = (path, pin, entries);

    internal static EngineeringProfilePolicies LoadForInstallation(string path, string pin, bool personalPreSubmit, bool managedPersonal) =>
        // The inventory can retain read-only profiles after the personal Build switch. ResolvePolicy excludes them.
        Load(path, pin, allowPreSubmit: personalPreSubmit || managedPersonal, allowPersonalTaskPin: managedPersonal);

    internal static EngineeringProfilePolicies Load(string path, string pin, bool allowPreSubmit = false,
        bool allowPersonalTaskPin = false)
    {
        if (!Path.IsPathFullyQualified(path) || !EngineeringGenerationInventory.Digest(pin))
            throw new InvalidDataException("Engineering profile policies require an absolute path and a SHA-256 pin.");
        using var input = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(path) :
            PosixPrivateStorage.OpenDeploymentFile(path);
        if (input.Length is < 1 or > MaximumBytes)
            throw new InvalidDataException("Engineering profile policy inventory length.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1 || Convert.ToHexStringLower(SHA256.HashData(bytes)) != pin)
            throw new InvalidDataException("Engineering profile policies differ from the approved inventory.");
        var inventory = JsonSerializer.Deserialize(bytes, EngineeringProfilePoliciesWire.Default.Inventory);
        if (inventory is not { Version: 1, Policies.Length: > 0 and <= 128 })
            throw new InvalidDataException("Invalid engineering profile policy inventory.");
        var entries = new Dictionary<Guid, (EngineeringProfileBinding, Policy)>();
        foreach (var policy in inventory.Policies)
        {
            if (policy is null || policy.Id == Guid.Empty || policy.Workspace == Guid.Empty || policy.Project == Guid.Empty ||
                policy.Repository == Guid.Empty || policy.SourceKind is not ("local-directory" or "local-git" or "remote-git") ||
                !EngineeringGenerationInventory.Digest(policy.SourcePolicy) ||
                (policy.PreSubmit
                    ? !allowPreSubmit || policy.SourceKind != "remote-git" || policy.ExecutionPolicy is not null ||
                        policy.WorkSourceConnection is null
                    : !EngineeringGenerationInventory.Digest(policy.ExecutionPolicy)) ||
                policy.ImportedTask is { } imported && (!allowPersonalTaskPin || policy.PreSubmit ||
                    policy.SourceKind != "remote-git" || policy.WorkSourceConnection is null || imported.Task == Guid.Empty ||
                    imported.Revision is not { Length: > 0 and <= 256 } || imported.Revision.Any(char.IsControl)) ||
                policy.BuildPolicy is { } build && (policy.PreSubmit || !build.Validate().IsEmpty) ||
                policy.Principals is not { Length: > 0 and <= 128 } || Array.Exists(policy.Principals, id => id == Guid.Empty) ||
                policy.Principals.Distinct().Count() != policy.Principals.Length ||
                (policy.WorkSourceConnection is null) != (policy.WorkSourceContainer is null) ||
                policy.WorkSourceConnection == Guid.Empty ||
                policy.WorkSourceContainer is { } container && (container.Length is 0 or > 256 || container.Any(char.IsControl)))
                throw new InvalidDataException("Invalid engineering profile policy.");
            var canonical = JsonSerializer.SerializeToUtf8Bytes(policy with { Principals = policy.Principals.Order().ToArray() },
                EngineeringProfilePoliciesWire.Default.Policy);
            var binding = new EngineeringProfileBinding(policy.Id, Convert.ToHexStringLower(SHA256.HashData(canonical)));
            if (!entries.TryAdd(policy.Id, (binding, policy)))
                throw new InvalidDataException("Ambiguous engineering profile policy.");
        }
        return new(path, pin, entries);
    }

    internal EngineeringProfileBinding? Resolve(Guid workspace, Guid project, Guid actor, Guid policy) =>
        Find(workspace, project, actor, policy)?.Binding;

    internal int MaximumBuildProviderExecutionSeconds() => entries.Values
        .Select(entry => entry.Policy.BuildPolicy?.MaximumProviderExecutionSeconds() ?? 0).Max();

    internal bool IsRemoteSource(Guid workspace, Guid project, Guid actor, EngineeringProfileBinding binding) =>
        Find(workspace, project, actor, binding.Policy) is { Policy.SourceKind: "remote-git" } entry &&
        entry.Binding == binding;

    internal EngineeringProfilePolicy? ResolvePolicy(Guid workspace, Guid project, Guid actor, Guid policy)
    {
        if (Find(workspace, project, actor, policy) is not { Policy: { PreSubmit: false, ExecutionPolicy: { } execution } picked } entry)
            return null;
        var source = picked.WorkSourceConnection is { } connection && picked.WorkSourceContainer is { } container
            ? new WorkSourceKey(workspace, connection, container) : null;
        return new(entry.Binding, picked.Repository, picked.SourceKind, picked.SourcePolicy, execution, source, picked.ImportedTask)
            { BuildPolicy = picked.BuildPolicy };
    }

    private (EngineeringProfileBinding Binding, Policy Policy)? Find(Guid workspace, Guid project, Guid actor, Guid policy)
    {
        if (!entries.TryGetValue(policy, out var entry) || entry.Policy.Workspace != workspace || entry.Policy.Project != project ||
            !entry.Policy.Principals.Contains(actor))
            return null;
        try
        {
            return EngineeringGenerations.FileMatches(path, pin, MaximumBytes) ? entry : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
