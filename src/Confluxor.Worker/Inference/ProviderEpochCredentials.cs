using System.Text.Json;
using System.Text.Json.Serialization;
using Confluxor.Core;
using Confluxor.Worker.Management;

namespace Confluxor.Worker.Inference;

// The public epoch pins only routing and opaque custody versions. Secret bytes stay in the custody directory.
internal sealed partial class ProviderEpochCredentials
{
    internal sealed record Entry(string Provider, string Model, string Binding, Guid CredentialVersion, string Commitment);
    internal sealed record Manifest(int Version, Entry[] Routes);
    [JsonSourceGenerationOptions(PropertyNamingPolicy=JsonKnownNamingPolicy.CamelCase,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties=false)]
    [JsonSerializable(typeof(Manifest))]
    private sealed partial class ProviderEpochJson : JsonSerializerContext;

    private readonly CredentialEpochFence epoch;
    private readonly string directory;
    private readonly Dictionary<string,Entry> entries;

    internal ProviderEpochCredentials(CredentialEpochFence epoch, string manifestPath, string directory)
    {
        this.epoch = epoch;
        this.directory = directory;
        // This adapter interlocks with the approved POSIX epoch coordinator's rotation.lock.
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Provider credential rotation requires a qualified epoch writer.");
        using var privateRoot = PosixPrivateStorage.OpenDirectory(directory);
        using var gate = epoch.HoldProviderInvocation();
        using var input = epoch.OpenApprovedPublicArtifact("provider", manifestPath, 32768);
        var manifest = ValidateManifest(JsonSerializer.Deserialize(input, ProviderEpochJson.Default.Manifest));
        foreach (var route in manifest.Routes)
        {
            if (epoch.ProviderVersionRetired(route.CredentialVersion))
                throw new InvalidDataException("Credential epoch selects a retired provider version.");
            ProviderCredentialVersion.RequireNotRetired(privateRoot, route.CredentialVersion);
        }
        if (epoch.PersonalEnrollment is not null &&
            (manifestPath != Path.Combine(epoch.Root, "provider-inventory.json") ||
                directory != Path.Combine(epoch.Root, "versions")))
            throw PersonalProviderEnrollment.Refused();
        entries = manifest.Routes.ToDictionary(x => x.Provider,StringComparer.Ordinal);
    }

    internal static Manifest ReadManifest(byte[] bytes) =>
        ValidateManifest(JsonSerializer.Deserialize(bytes, ProviderEpochJson.Default.Manifest));

    private static Manifest ValidateManifest(Manifest? manifest)
    {
        if (manifest is not { Version:1, Routes.Length: > 0 and <= 16 } ||
            manifest.Routes.Any(x => x is null || string.IsNullOrEmpty(x.Provider) || x.Provider.Length > 128 ||
                string.IsNullOrEmpty(x.Model) || x.Model.Length > 256 || string.IsNullOrEmpty(x.Binding) ||
                !x.Binding.StartsWith("CONFLUXOR_GATEWAY_TOKEN_",StringComparison.Ordinal) ||
                x.Binding["CONFLUXOR_GATEWAY_TOKEN_".Length..] is not {Length:64} hex || !hex.All(char.IsAsciiHexDigitUpper) ||
                x.CredentialVersion == Guid.Empty || x.Commitment is not {Length:64} || !x.Commitment.All(char.IsAsciiHexDigitLower)) ||
            manifest.Routes.DistinctBy(x => x.Provider).Count() != manifest.Routes.Length ||
            manifest.Routes.DistinctBy(x => x.CredentialVersion).Count() != manifest.Routes.Length)
            throw new InvalidDataException("Invalid public provider credential version inventory.");
        return manifest;
    }

    internal IReadOnlyList<(string Provider, string Model, Guid Version)> SelectedVersions() =>
        entries.Values.Select(entry => (entry.Provider, entry.Model, entry.CredentialVersion)).ToArray();

    internal Guid? SelectedGeneration(RouteIdentity route) => entries.TryGetValue(route.ProviderId, out var entry) &&
        entry.Model == route.Model ? entry.CredentialVersion : null;

    internal bool Current => epoch.Current();
    internal string EpochReceipt => epoch.ApprovalReceipt;

    internal IDisposable HoldInvocation() => epoch.HoldProviderInvocation();

    internal void RequireCoverage(IEnumerable<QualifiedGateway> gateways)
    {
        var routes = gateways.ToArray();
        if (routes.Length != entries.Count || routes.Any(gateway => !entries.TryGetValue(gateway.Route.ProviderId,out var selection) ||
            selection.Model != gateway.Route.Model || selection.Binding != gateway.CredentialVariable))
            throw new InvalidDataException("Every qualified provider requires its own exact credential binding.");
        if (epoch.PersonalEnrollment is { } enrollment &&
            (routes is not [var personal] || !personal.InstallationCatalogueQualification ||
                personal.Route.ProviderId != enrollment.Provider || personal.Route.Model != enrollment.Model ||
                personal.CredentialVariable != enrollment.Binding))
            throw PersonalProviderEnrollment.Refused();
    }

    // Validates the private envelope in place. No credential or provider state leaves custody.
    internal void VerifySelected(string provider, Guid expected)
    {
        using var lease=HoldInvocation();
        if (!entries.TryGetValue(provider,out var entry) || entry.CredentialVersion!=expected)
            throw new InvalidDataException("Provider custody selection differs from the expected version.");
        ProviderCredentialVersion.Verify(directory,expected,entry.Commitment,entry.Provider,entry.Binding);
        if(!Current) throw new InvalidOperationException("Provider credential approval was withdrawn.");
    }

    internal string Read(string provider, string model, string binding)
    {
        if (OperatingSystem.IsWindows() || !epoch.Current() || !entries.TryGetValue(provider,out var entry) ||
            entry.Model != model || entry.Binding != binding) throw new InvalidOperationException("Provider credential authority was withdrawn.");
        var value = ProviderCredentialVersion.Open(directory,entry.CredentialVersion,entry.Commitment);
        return epoch.Current() ? value : throw new InvalidOperationException("Provider epoch was fenced.");
    }
}
