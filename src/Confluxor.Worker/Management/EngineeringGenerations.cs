using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Worker.Inference;
using Confluxor.Worker.Workflows;

namespace Confluxor.Worker.Management;

internal sealed partial class EngineeringGenerations
{
    internal sealed record Manifest(int Version, Guid Deployment, Guid Default, EngineeringGeneration[] Generations, string? PreviousInventory = null);
    internal sealed record ProviderView(string Id, string? Model, bool Enabled, string Funding, string Location);
    internal sealed record View(Guid Generation, string Revision, string Profile, string Routing, string Execution, string[] Roles, ProviderView[] Providers);
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(Manifest))]
    private sealed partial class EngineeringInventoryWire : JsonSerializerContext;

    private readonly string manifestPath;
    internal EngineeringGenerationInventory Approved { get; }
    internal View[] Views { get; }
    internal IReadOnlyDictionary<Guid, StockEngineeringCatalog> Catalogs { get; }
    internal StockEngineeringCatalog Running { get; }
    internal Guid RunningGeneration { get; }
    internal long LoadedVersion { get; }

    private EngineeringGenerations(string path, EngineeringGenerationInventory approved, View[] views,
        IReadOnlyDictionary<Guid, StockEngineeringCatalog> catalogs, Guid id, long version)
        => (manifestPath, Approved, Views, Catalogs, Running, RunningGeneration, LoadedVersion) =
            (path, approved, views, catalogs, catalogs[id], id, version);

    internal static bool FileMatches(string path, string revision, int limit)
    {
        using var input = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(path) : PosixPrivateStorage.OpenDeploymentFile(path);
        if (input.Length is < 1 || input.Length > limit) return false;
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        return input.ReadByte() == -1 && Convert.ToHexStringLower(SHA256.HashData(bytes)) == revision;
    }

    internal bool CurrentFiles() =>
        FileMatches(manifestPath, Approved.Revision, 8192) && Views.All(v => FileMatches(
            Path.Combine(Path.GetDirectoryName(manifestPath)!, v.Generation.ToString("N") + ".json"), v.Revision, 65536));

    internal static async Task<EngineeringGenerations> Load(string path, string pin, Guid deployment, string defaultFile,
        IAtomicSchedulingStorage storage, IEngineeringGenerationStore store, bool rehearsal, string? gatewayTrustKey,
        ProviderEpochCredentials? credentials, Func<bool>? epoch, CancellationToken token, bool syntheticPublisher = false,
        string? gatewayTrustKeyDigest = null, bool personalInstallation = false, PersonalCatalogueSelection? personalCatalogue = null,
        bool personalPreSubmit = false, bool retainExpiredGatewayMetadata = false)
    {
        if (!EngineeringGenerationInventory.Digest(pin) || deployment == Guid.Empty || !Path.IsPathFullyQualified(path))
            throw new InvalidDataException("Engineering generations require a trusted deployment and inventory pin.");
        using var input = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(path) : PosixPrivateStorage.OpenDeploymentFile(path);
        if (input.Length is < 1 or > 8192) throw new InvalidDataException("Engineering inventory length.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1 || Convert.ToHexStringLower(SHA256.HashData(bytes)) != pin)
            throw new InvalidDataException("Engineering inventory differs from its approved revision.");
        var manifest = JsonSerializer.Deserialize(bytes, EngineeringInventoryWire.Default.Manifest);
        if (manifest is not { Version: 1, Generations.Length: > 0 and <= 16 } || manifest.Deployment != deployment ||
            manifest.Generations.Any(x => x is null) || manifest.Generations.DistinctBy(x => x.Id).Count() != manifest.Generations.Length)
            throw new InvalidDataException("Invalid engineering generation inventory.");
        var approved = new EngineeringGenerationInventory(pin, manifest.Default, manifest.Generations, manifest.PreviousInventory);
        var state = await store.ReadEngineeringGenerationsAsync(deployment, token);
        var selection = state.Selected?.Generation ?? approved.Default;
        if (!approved.CanFollow(state.Latest?.Inventory) || !approved.Approved(selection)) throw new InvalidDataException("The selected engineering generation is outside the approved inventory.");
        var directory = Path.GetDirectoryName(path)!;
        string FileFor(Guid id) => Path.Combine(directory, id.ToString("N") + ".json");
        if (defaultFile != FileFor(manifest.Default)) throw new InvalidDataException("The default catalog must match the approved deployment catalog.");
        var views = new List<View>();
        string? scope = null;
        var catalogs = new Dictionary<Guid, StockEngineeringCatalog>();
        foreach (var item in manifest.Generations)
        {
            var catalog = StockEngineeringCatalog.LoadForInstallation(FileFor(item.Id), storage, TimeProvider.System, gatewayTrustKey,
                credentialEpoch: epoch, expectedRevision: item.Revision, gatewayTrustKeyDigest: gatewayTrustKeyDigest,
                personalInstallation: personalInstallation, personalCatalogue: personalCatalogue, personalPreSubmit: personalPreSubmit,
                retainExpiredGatewayMetadata: retainExpiredGatewayMetadata);
            if (catalog.IsOfflineRehearsal && !rehearsal) throw new InvalidDataException("Offline generation requires the rehearsal database.");
            if (syntheticPublisher && !catalog.AllowsSyntheticPublisher)
                throw new InvalidDataException("A synthetic publisher requires all generations to use offline or loopback-only inference.");
            scope ??= catalog.ManagedScope;
            if (scope != catalog.ManagedScope) throw new InvalidDataException("Generation changes repository, disclosure or execution containment boundaries.");
            await using var registry = new ProviderRegistry();
            catalog.Register(registry, credentials);
            views.Add(catalog.GenerationView(item, registry));
            catalogs.Add(item.Id, catalog);
        }
        return new(path, approved, views.ToArray(), catalogs, selection.Id, state.Selected?.Version ?? 0);
    }
}
