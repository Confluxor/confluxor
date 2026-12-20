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
    internal const int MaximumBytes = 32768;

    private sealed record Document(Guid Installation, int Version, Guid Operation, Guid Workspace, decimal? MemberUsd,
        PersonalProviderFunding[] Providers, ImmutableArray<CapacityDefinition> Capacity, string? Catalog,
        ImmutableArray<CapacityDefinition> MeteredCapacity, CapacityDefinition? WorkspaceMeteredCapacity);
    private sealed record ManagedDocument(Guid Installation, int Version, Guid Workspace, Guid Administrator, string Catalog,
        PersonalProviderFunding[] Providers, ImmutableArray<CapacityDefinition> Capacity);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false, UseStringEnumConverter = true)]
    [JsonSerializable(typeof(Document))]
    [JsonSerializable(typeof(ManagedDocument))]
    private sealed partial class PersonalProvisioningWire : JsonSerializerContext;

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal static PersonalExecutionProvisioning Read(string path, string pin, Guid installation, Guid owner,
        StockEngineeringCatalog catalog, ProviderRegistry registry, bool rehearsalTls, PersonalOutputAdmission? outputUpgrade = null)
    {
        var document = JsonSerializer.Deserialize(ReadPinned(path, pin), PersonalProvisioningWire.Default.Document);
        if (document is not { Version: 1 or 2 or 3, Providers.Length: > 0 and <= 16, MemberUsd: { } member } ||
            document.Installation != installation || owner != installation || document.Workspace != catalog.Workspace ||
            document.Providers.Any(provider => provider is null || string.IsNullOrEmpty(provider.Id) ||
                !Enum.IsDefined(provider.Funding) || provider.Funding == ExecutionFunding.Unknown) ||
            document.Providers.Select(provider => provider.Id).Distinct(StringComparer.Ordinal).Count() != document.Providers.Length)
            throw InvalidPlan();

        if (document.Version == 1 && (document.Catalog is not null || !document.MeteredCapacity.IsDefaultOrEmpty) ||
            document.Version >= 2 && (rehearsalTls || !catalog.HasQualifiedGateway || document.Catalog != catalog.RunningFileDigest ||
                document.MeteredCapacity.IsDefaultOrEmpty) ||
            (document.Version == 3) != (document.WorkspaceMeteredCapacity is not null) ||
            catalog.HasDirectMeteredRoute && document.Version != 3)
            throw InvalidPlan();
        if (!MatchesProviders(registry, document.Providers, catalog.RetainsProviderProvisioningMetadata) ||
            (document.Providers.All(provider => provider.Funding == ExecutionFunding.Local) && member != 0) ||
            (rehearsalTls && (!catalog.IsDeterministicRehearsal || document.Providers.Length != 1 || member != 0 ||
                document.Providers[0] != new PersonalProviderFunding(StockEngineeringCatalog.RehearsalProvider, ExecutionFunding.Local))))
            throw InvalidPlan();

        var plan = new PersonalExecutionProvisioning(document.Operation, document.Workspace, owner, member, [.. document.Providers], document.Capacity)
        {
            MeteredCapacity = document.Version == 1 ? [] : document.MeteredCapacity,
            WorkspaceMeteredCapacity = document.WorkspaceMeteredCapacity
        };
        if (!plan.Valid || !catalog.DirectMeteredFundingFits(plan) ||
            rehearsalTls && plan.Capacity.Any(account =>
                account.Resource.Kind is not (ResourceKind.OutputTokens or ResourceKind.ConcurrentExecutions)) ||
            plan.Capacity.Any(account => account.Scope == CapacityScope.Provider &&
                !document.Providers.Any(provider => provider.Id == account.ScopeId)) ||
            !Has(CapacityScope.Global, null, ResourceKind.ConcurrentExecutions, catalog.PersonalBuildConcurrency) ||
            document.Providers.Any(provider =>
                !Has(CapacityScope.Provider, provider.Id, ResourceKind.ConcurrentExecutions, catalog.PersonalBuildConcurrency) ||
                !HasOutput(CapacityScope.Global, provider) || !HasOutput(CapacityScope.Provider, provider) ||
                catalog.RequiresImportedLocalComputeSlot(provider.Id) &&
                    !Has(CapacityScope.Provider, provider.Id, ResourceKind.LocalComputeSlots, 1)))
            throw InvalidPlan();
        return plan;

        bool HasOutput(CapacityScope scope, PersonalProviderFunding provider)
        {
            var scopeId = scope == CapacityScope.Global ? null : provider.Id;
            var minimum = rehearsalTls ? catalog.RehearsalTokenCapacity : Math.Max(1, catalog.DirectOutputTokensRequired(provider.Id));
            return Has(scope, scopeId, ResourceKind.OutputTokens, minimum) ||
                !rehearsalTls && provider.Funding == ExecutionFunding.Subscription &&
                outputUpgrade is { Version: 2, Valid: true } upgrade && upgrade.Owner == owner &&
                upgrade.Workspace == document.Workspace && upgrade.Provider == provider.Id &&
                catalog.MatchesPersonalOutputUpgrade(upgrade) &&
                plan.Capacity.Any(account => upgrade.AllowsProvisionedBaseline(account, minimum, scope, scopeId));
        }

        bool Has(CapacityScope scope, string? provider, ResourceKind resource, int minimum) =>
            plan.Capacity.Any(account => account.Scope == scope && account.ScopeId == provider &&
                account.Resource.Kind == resource && account.Limit >= minimum);
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal static ManagedExecutionCapacity ReadManaged(string path, string pin, Guid installation,
        StockEngineeringCatalog catalog, ProviderRegistry registry, bool rehearsalTls)
    {
        var document = JsonSerializer.Deserialize(ReadPinned(path, pin), PersonalProvisioningWire.Default.ManagedDocument);
        if (document is not { Version: 1, Providers.Length: > 0 and <= 16 } ||
            document.Installation != installation || document.Workspace != catalog.Workspace ||
            document.Catalog != catalog.RunningFileDigest)
            throw InvalidManagedPlan();
        var plan = new ManagedExecutionCapacity(document.Workspace, document.Administrator, [.. document.Providers], document.Capacity);
        if (!plan.Valid || !MatchesProviders(registry, document.Providers, catalog.RetainsProviderProvisioningMetadata) ||
            (rehearsalTls && (!catalog.IsDeterministicRehearsal || document.Providers.Length != 1 ||
                document.Providers[0] != new PersonalProviderFunding(StockEngineeringCatalog.RehearsalProvider, ExecutionFunding.Local))) ||
            !Has(CapacityScope.Global, null, document.Providers.Max(provider => catalog.DirectOutputTokensRequired(provider.Id))) ||
            document.Providers.Any(provider => !Has(CapacityScope.Provider, provider.Id,
                catalog.DirectOutputTokensRequired(provider.Id)) ||
                catalog.RequiresImportedLocalComputeSlot(provider.Id) && !plan.Capacity.Any(account =>
                    account.Scope == CapacityScope.Provider && account.ScopeId == provider.Id &&
                    account.Resource.Kind == ResourceKind.LocalComputeSlots && account.Limit >= 1)))
            throw InvalidManagedPlan();
        return plan;

        bool Has(CapacityScope scope, string? provider, int outputTokens) =>
            plan.Capacity.Any(account => account.Scope == scope && account.ScopeId == provider &&
                account.Resource.Kind == ResourceKind.ConcurrentExecutions &&
                account.Limit >= (catalog.ParallelAuthorEnabled ? 2 : catalog.PersonalBuildConcurrency)) &&
            plan.Capacity.Any(account => account.Scope == scope && account.ScopeId == provider &&
                account.Resource.Kind == ResourceKind.OutputTokens && account.Limit >= (rehearsalTls ? catalog.RehearsalTokenCapacity : Math.Max(1, outputTokens)));
    }

    internal static bool MatchesProviders(ProviderRegistry registry, PersonalProviderFunding[] providers,
        Func<string, bool> retainsProvisioningMetadata)
    {
        var configured = registry.ListRegistered().Where(entry => entry.Enabled ||
            retainsProvisioningMetadata(entry.Capabilities.ProviderId)).ToArray();
        return configured.Length == providers.Length &&
            providers.All(provider => configured.Any(entry => entry.Capabilities.ProviderId == provider.Id &&
                entry.Capabilities.Funding == provider.Funding));
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static byte[] ReadPinned(string path, string pin)
    {
        using var input = PosixPrivateStorage.OpenDeploymentFile(path);
        if (input.Length is < 1 or > MaximumBytes)
            throw new InvalidDataException("Execution provisioning file is empty or too large.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1 || Convert.ToHexStringLower(SHA256.HashData(bytes)) != pin)
            throw new InvalidDataException("Execution provisioning file differs from its approved SHA-256.");
        return bytes;
    }

    private static InvalidDataException InvalidManagedPlan() =>
        new("Managed execution provisioning requires an exact catalog, workspace administrator and bounded provider and global compute accounts.");

    private static InvalidDataException InvalidPlan() =>
        new("Personal execution provisioning requires an exact member allowance and bounded provider and global compute accounts.");
}
