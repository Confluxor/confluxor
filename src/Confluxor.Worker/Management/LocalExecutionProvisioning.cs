using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Worker.Workflows;

namespace Confluxor.Worker.Management;

/// <summary>Reads the owner's exact, pinned deployment policy before the Worker accepts requests.</summary>
internal sealed partial class LocalExecutionProvisioning
{
    private const int MaximumBytes = 32768;

    private sealed record Document(Guid Installation, int Version, Guid Operation, Guid Workspace, decimal? MemberUsd,
        PersonalProviderFunding[] Providers, ImmutableArray<CapacityDefinition> Capacity);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false, UseStringEnumConverter = true)]
    [JsonSerializable(typeof(Document))]
    private sealed partial class PersonalProvisioningWire : JsonSerializerContext;

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal static PersonalExecutionProvisioning Read(string path, string pin, Guid installation, Guid owner,
        StockEngineeringCatalog catalog, ProviderRegistry registry, bool rehearsalTls)
    {
        using var input = PosixPrivateStorage.OpenDeploymentFile(path);
        if (input.Length is < 1 or > MaximumBytes) throw InvalidPlan();
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1 || Convert.ToHexStringLower(SHA256.HashData(bytes)) != pin) throw InvalidPlan();
        var document = JsonSerializer.Deserialize(bytes, PersonalProvisioningWire.Default.Document);
        if (document is not { Version: 1, Providers.Length: > 0 and <= 16, MemberUsd: { } member } ||
            document.Installation != installation || owner != installation || document.Workspace != catalog.Workspace ||
            document.Providers.Any(provider => provider is null || string.IsNullOrEmpty(provider.Id) ||
                !Enum.IsDefined(provider.Funding) || provider.Funding == ExecutionFunding.Unknown) ||
            document.Providers.Select(provider => provider.Id).Distinct(StringComparer.Ordinal).Count() != document.Providers.Length)
            throw InvalidPlan();

        var enabled = registry.ListRegistered().Where(entry => entry.Enabled).ToArray();
        if (enabled.Length != document.Providers.Length ||
            document.Providers.Any(provider => !enabled.Any(entry => entry.Capabilities.ProviderId == provider.Id &&
                entry.Capabilities.Funding == provider.Funding)) ||
            (document.Providers.All(provider => provider.Funding == ExecutionFunding.Local) && member != 0) ||
            (rehearsalTls && (!catalog.IsDeterministicRehearsal || document.Providers.Length != 1 || member != 0 ||
                document.Providers[0] != new PersonalProviderFunding(StockEngineeringCatalog.RehearsalProvider, ExecutionFunding.Local))))
            throw InvalidPlan();

        var plan = new PersonalExecutionProvisioning(document.Operation, document.Workspace, owner, member, [.. document.Providers], document.Capacity);
        if (!plan.Valid ||
            rehearsalTls && plan.Capacity.Any(account =>
                account.Resource.Kind is not (ResourceKind.OutputTokens or ResourceKind.ConcurrentExecutions)) ||
            plan.Capacity.Any(account => account.Scope == CapacityScope.Provider &&
                !document.Providers.Any(provider => provider.Id == account.ScopeId)) ||
            !Has(CapacityScope.Global, null, ResourceKind.ConcurrentExecutions, catalog.PersonalBuildConcurrency) ||
            !Has(CapacityScope.Global, null, ResourceKind.OutputTokens, rehearsalTls ? catalog.RehearsalTokenCapacity : 1) ||
            document.Providers.Any(provider =>
                !Has(CapacityScope.Provider, provider.Id, ResourceKind.ConcurrentExecutions, catalog.PersonalBuildConcurrency) ||
                !Has(CapacityScope.Provider, provider.Id, ResourceKind.OutputTokens, rehearsalTls ? catalog.RehearsalTokenCapacity : 1)))
            throw InvalidPlan();
        return plan;

        bool Has(CapacityScope scope, string? provider, ResourceKind resource, int minimum) =>
            plan.Capacity.Any(account => account.Scope == scope && account.ScopeId == provider &&
                account.Resource.Kind == resource && account.Limit >= minimum);
    }

    private static InvalidDataException InvalidPlan() =>
        new("Personal execution provisioning requires an exact member allowance and bounded provider and global compute accounts.");
}
