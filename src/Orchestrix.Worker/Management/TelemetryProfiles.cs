using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core.Workflows;

namespace Orchestrix.Worker.Management;

internal sealed partial class TelemetryProfiles
{
    private sealed record Enrollment(int Version, Guid Deployment, Guid Default, EngineeringGeneration[] Profiles,
        string? PreviousInventory = null);
    private readonly string manifestPath;
    private readonly IReadOnlyDictionary<EngineeringGeneration, RuntimeTelemetryConfiguration> profiles;
    private int retired;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
    [JsonSerializable(typeof(Enrollment))]
    private sealed partial class TelemetryEnrollmentWire : JsonSerializerContext;

    internal EngineeringGenerationInventory Approved { get; }
    internal EngineeringGeneration RunningProfile { get; }
    internal long LoadedVersion { get; }
    internal RuntimeTelemetryConfiguration Running => profiles[RunningProfile];
    internal IEnumerable<KeyValuePair<EngineeringGeneration, RuntimeTelemetryConfiguration>> Variants => profiles;

    private TelemetryProfiles(string manifestPath, EngineeringGenerationInventory approved,
        IReadOnlyDictionary<EngineeringGeneration, RuntimeTelemetryConfiguration> profiles, EngineeringGeneration running, long version)
        => (this.manifestPath, Approved, this.profiles, RunningProfile, LoadedVersion) =
            (manifestPath, approved, profiles, running, version);

    internal static async Task<TelemetryProfiles> LoadAsync(string manifestPath, string pin, Guid deployment, string defaultFile,
        ITelemetryProfileStore store, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(manifestPath) || !EngineeringGenerationInventory.Digest(pin) || deployment == Guid.Empty)
            throw new InvalidDataException("Telemetry profile selection requires a deployment-owned inventory and an independent digest.");
        var manifest = JsonSerializer.Deserialize(ReadPinned(manifestPath, pin), TelemetryEnrollmentWire.Default.Enrollment);
        if (manifest is not { Version: 1, Profiles.Length: > 0 and <= 16 } || manifest.Deployment != deployment ||
            manifest.Profiles.Any(profile => profile == null) || manifest.Profiles.DistinctBy(profile => profile.Id).Count() != manifest.Profiles.Length)
            throw new InvalidDataException("Invalid telemetry profile inventory.");
        var approved = new EngineeringGenerationInventory(pin, manifest.Default, manifest.Profiles, manifest.PreviousInventory);
        if (defaultFile != ProfileFile(manifestPath, approved.Default))
            throw new InvalidDataException("The startup profile must match the approved telemetry default.");

        var baseline = RuntimeTelemetryConfiguration.Parse(ReadPinned(defaultFile, approved.Default.Revision));
        if (baseline.Deployment != deployment)
            throw new InvalidDataException("Telemetry profile differs from deployment identity.");
        var profiles = new Dictionary<EngineeringGeneration, RuntimeTelemetryConfiguration> { [approved.Default] = baseline };
        foreach (var profile in manifest.Profiles.Where(candidate => candidate != approved.Default))
        {
            var candidate = RuntimeTelemetryConfiguration.Parse(ReadPinned(ProfileFile(manifestPath, profile), profile.Revision));
            if ((candidate with { SampleSeconds = baseline.SampleSeconds, TraceSamplePercent = baseline.TraceSamplePercent }) != baseline)
                throw new InvalidDataException("Managed telemetry profiles may change only sampling interval and trace sampling percentage.");
            profiles.Add(profile, candidate);
        }
        var state = await store.ReadTelemetryProfilesAsync(deployment, token);
        var running = state.Selected?.Generation ?? approved.Default;
        if (!approved.CanFollow(state.Latest?.Inventory) || !approved.Approved(running))
            throw new InvalidDataException("The selected telemetry profile is outside its approved inventory.");
        var loaded = new TelemetryProfiles(manifestPath, approved, profiles, running, state.Selected?.Version ?? 0);
        if (!loaded.Current()) throw new InvalidDataException("The telemetry inventory changed during startup.");
        return loaded;
    }

    internal bool Current()
    {
        if (Volatile.Read(ref retired) != 0) return false;
        try
        {
            if (EngineeringGenerations.FileMatches(manifestPath, Approved.Revision, 8192) &&
                profiles.Keys.All(profile => EngineeringGenerations.FileMatches(ProfileFile(manifestPath, profile), profile.Revision, 8192)))
                return Volatile.Read(ref retired) == 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        Interlocked.Exchange(ref retired, 1);
        return false;
    }

    private static string ProfileFile(string manifestPath, EngineeringGeneration profile) =>
        Path.Combine(Path.GetDirectoryName(manifestPath)!, profile.Id.ToString("N") + ".json");

    private static byte[] ReadPinned(string path, string digest)
    {
        using var input = OperatingSystem.IsWindows() ? WindowsManagementStorage.OpenPrivateFile(path) : PosixPrivateStorage.OpenDeploymentFile(path);
        if (input.Length is <= 0 or > 8192) throw new InvalidDataException("Invalid telemetry profile length.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1 || Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest)
            throw new InvalidDataException("Telemetry profile differs from the approved digest.");
        return bytes;
    }
}
