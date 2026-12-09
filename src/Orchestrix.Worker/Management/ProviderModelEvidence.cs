using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core;
using Orchestrix.Worker.Inference;

namespace Orchestrix.Worker.Management;

internal sealed class PinnedProviderEvidence(string path, string pin)
{
    internal byte[] Read()
    {
        if (!Path.IsPathFullyQualified(path) || !InstalledCredentialReferences.IsDigest(pin))
            throw new InvalidDataException("Provider model evidence requires an absolute path and lowercase SHA-256 pin.");
        using var file = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(path) :
            PosixPrivateStorage.OpenDeploymentFile(path);
        if (file.Length is < 1 or > 65536) throw new InvalidDataException("Provider model evidence size is invalid.");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1 || Digest(bytes) != pin)
            throw new InvalidDataException("Provider model evidence differs from the approved bytes.");
        return bytes;
    }

    private int withdrawn;
    internal bool Current()
    {
        if (Volatile.Read(ref withdrawn) != 0) return false;
        try
        {
            _ = Read();
            return Volatile.Read(ref withdrawn) == 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            Interlocked.Exchange(ref withdrawn, 1);
            return false;
        }
    }

    internal static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    internal static PinnedProviderEvidence? Configured(string prefix)
    {
        var file = Environment.GetEnvironmentVariable(prefix + "_FILE");
        var pin = Environment.GetEnvironmentVariable(prefix + "_SHA256");
        if (file is null && pin is null) return null;
        if (string.IsNullOrWhiteSpace(file) || !InstalledCredentialReferences.IsDigest(pin))
            throw new InvalidDataException("Provider model evidence requires a file and its independently approved pin.");
        return new(file, pin!);
    }
}

internal sealed partial class InstalledModelCatalogue
{
    internal sealed record Entry(string Provider, PublicModelIdentifier[] Models);
    internal sealed record Declaration(int Version, Guid Deployment, Guid Revision, DateTimeOffset ObservedAtUtc,
        DateTimeOffset ExpiresAtUtc, Entry[] Catalogues);

    private readonly PinnedProviderEvidence evidence;
    private readonly Declaration declaration;
    private readonly Dictionary<string, InstallationManagementApi.DiscoveredModels> pages;
    private readonly TimeProvider clock;

    internal InstalledModelCatalogue(PinnedProviderEvidence evidence, Guid deployment, Func<string, bool> registered, TimeProvider clock)
    {
        this.evidence = evidence;
        this.clock = clock;
        declaration = JsonSerializer.Deserialize(evidence.Read(), EvidenceWire.Default.Declaration) ??
            throw new InvalidDataException("Missing model catalogue declaration.");
        var now = clock.GetUtcNow();
        if (deployment == Guid.Empty || declaration.Deployment != deployment || declaration.Revision == Guid.Empty ||
            declaration.Version != 1 || declaration.Catalogues is not { Length: > 0 and <= 16 } ||
            !ValidWindow(declaration.ObservedAtUtc, declaration.ExpiresAtUtc, now) ||
            declaration.Catalogues.Any(entry => entry is null || !ModelDiscoveryEnrollment.ProviderId(entry.Provider) ||
                !registered(entry.Provider) || entry.Models is null) ||
            declaration.Catalogues.DistinctBy(entry => entry.Provider, StringComparer.Ordinal).Count() != declaration.Catalogues.Length)
            throw new InvalidDataException("Invalid deployment model catalogue.");
        pages = declaration.Catalogues.ToDictionary(entry => entry.Provider, entry =>
            ModelDiscoveryEnrollment.PublicPage(entry.Provider, new(entry.Models, false)), StringComparer.Ordinal);
    }

    internal bool Contains(string provider) => pages.ContainsKey(provider);
    internal bool Current() => evidence.Current() && ValidWindow(declaration.ObservedAtUtc, declaration.ExpiresAtUtc, clock.GetUtcNow());
    internal ModelDiscoveryEnrollment.Observation Observe(string provider) => Current() ?
        new(pages[provider], "approved-catalogue", declaration.ObservedAtUtc, declaration.ExpiresAtUtc, declaration.Revision, Current) :
        throw new InvalidOperationException("The selected model catalogue is unavailable.");

    internal static bool ValidWindow(DateTimeOffset observed, DateTimeOffset expires, DateTimeOffset now) =>
        observed.Offset == TimeSpan.Zero && expires.Offset == TimeSpan.Zero && observed <= now && now < expires &&
        expires - observed <= TimeSpan.FromDays(31);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false)]
    [JsonSerializable(typeof(Declaration))]
    private sealed partial class EvidenceWire : JsonSerializerContext;
}

internal sealed partial class ProviderModelQualifications
{
    internal sealed record Entry(string Provider, string Model, string ModelRevision, string GatewayQualificationSha256,
        string ReviewSha256, DateTimeOffset QualifiedAtUtc, DateTimeOffset ExpiresAtUtc);
    internal sealed record Declaration(int Version, Guid Deployment, Entry[] Qualifications);

    private readonly PinnedProviderEvidence evidence;
    private readonly Dictionary<(string Provider, string Model, string GatewayDigest), Entry> qualifications;

    internal ProviderModelQualifications(PinnedProviderEvidence evidence, Guid deployment)
    {
        this.evidence = evidence;
        var document = JsonSerializer.Deserialize(evidence.Read(), QualificationWire.Default.Declaration);
        if (deployment == Guid.Empty || document is not { Version: 1, Qualifications.Length: > 0 and <= 64 } ||
            document.Deployment != deployment || document.Qualifications.Any(entry => entry is null ||
                !QualifiedGateway.Identifier(entry.Provider) || !QualifiedGateway.Identifier(entry.Model) ||
                !QualifiedGateway.Identifier(entry.ModelRevision) ||
                !InstalledCredentialReferences.IsDigest(entry.GatewayQualificationSha256) ||
                !InstalledCredentialReferences.IsDigest(entry.ReviewSha256) ||
                entry.QualifiedAtUtc.Offset != TimeSpan.Zero || entry.ExpiresAtUtc.Offset != TimeSpan.Zero ||
                entry.ExpiresAtUtc <= entry.QualifiedAtUtc || entry.ExpiresAtUtc - entry.QualifiedAtUtc > TimeSpan.FromDays(31)) ||
            document.Qualifications.DistinctBy(entry => (entry.Provider, entry.Model, entry.GatewayQualificationSha256)).Count() != document.Qualifications.Length)
            throw new InvalidDataException("Invalid independent model qualifications.");
        // Routes are keyed by their exact gateway evidence as well, so successor and rollback candidates can coexist.
        qualifications = document.Qualifications.ToDictionary(entry => (entry.Provider, entry.Model, entry.GatewayQualificationSha256));
    }

    internal Func<bool> Bind(QualifiedGateway gateway)
    {
        var entry = qualifications.GetValueOrDefault((gateway.Route.ProviderId, gateway.Route.Model, gateway.EvidenceDigest.ToLowerInvariant()));
        return () => entry is not null && entry.ModelRevision == gateway.Evidence.ModelRevision && evidence.Current() &&
            InstalledModelCatalogue.ValidWindow(entry.QualifiedAtUtc, entry.ExpiresAtUtc, gateway.Clock.GetUtcNow());
    }

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false)]
    [JsonSerializable(typeof(Declaration))]
    private sealed partial class QualificationWire : JsonSerializerContext;
}
