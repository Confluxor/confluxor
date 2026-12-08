using System.Collections.Immutable;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Orchestrix.Core;
using Orchestrix.Persistence.PostgreSql;

namespace Orchestrix.Host;

internal enum DeploymentProfile { Portable, MacosReference }
internal enum DeploymentKind { Native, Container }
internal enum HostPlatform
{
    Macos, Linux, Windows, Other
}

internal static class HostPlatformDetection
{
    internal static HostPlatform Current => OperatingSystem.IsMacOS() ? HostPlatform.Macos :
        OperatingSystem.IsLinux() ? HostPlatform.Linux :
        OperatingSystem.IsWindows() ? HostPlatform.Windows : HostPlatform.Other;
}

internal enum RoutingStrategy
{
    SubscriptionFirst, LocalFirst, CostFirst, QualityFirst, LatencyFirst, PrivacyFirst,
    CloudOnly, OfflineOnly, ExplicitProvider, Weighted
}

internal enum RoutingObjective { Subscription, Locality, Cost, Quality, Latency, Privacy }

internal sealed record RoutingPreferences
{
    public RoutingStrategy Strategy { get; init; } = RoutingStrategy.QualityFirst;
    public ImmutableArray<string> PreferredProviders { get; init; } = [];
    public ImmutableArray<ObjectiveWeight> Weights { get; init; } = [];
}

internal sealed record ObjectiveWeight(RoutingObjective Objective, decimal Weight);

internal enum EndpointKind { LocalProcess, LocalHttp, RemoteHttps }

internal sealed record ExecutionEndpoint(EndpointKind Kind, string? Address = null, string? Executable = null);

internal sealed record ProviderConfiguration(string Id, string Adapter, bool Enabled, ExecutionEndpoint Endpoint)
{
    public bool IsolatedLocalInferenceConfirmed { get; init; }
}

internal sealed record ResourcePolicy
{
    public bool AllowSubscription { get; init; }
    public bool AllowLocal { get; init; }
    public int MaximumDurationSeconds { get; init; } = 300;
}

internal sealed record SecurityPolicy
{
    public bool AllowAgentExecution { get; init; }
    public bool AllowOnwardDisclosure { get; init; }
    public bool RequireHumanApproval { get; init; } = true;
}

internal enum DatabaseIdentityName { Legacy, Orchestrix, Custom }
internal enum CredentialBackend { None, Environment, LegacyKeychain, MountedSecret }

internal sealed record DatabaseConnection(
    PostgreSqlConnectionPurpose Purpose, string Host, int Port, PostgreSqlTlsMode TlsMode, string? CredentialReference = null)
{
    public PostgreSqlTransportPolicy TransportPolicy { get; init; } = PostgreSqlTransportPolicy.Compatible;
    public string? RootCertificateFile { get; init; }
}

internal sealed record DatabaseConfiguration
{
    public required DatabaseIdentityName Identity { get; init; }
    public PostgreSqlDeploymentIdentity? CustomIdentity { get; init; }
    public PostgreSqlMigrationLineage Lineage { get; init; }
    public CredentialBackend Credentials { get; init; }
    public string? MountedSecretDirectory { get; init; }
    public ImmutableArray<DatabaseConnection> Connections { get; init; } = [];

    internal PostgreSqlDeploymentIdentity Map => Identity switch
    {
        DatabaseIdentityName.Legacy when CustomIdentity is null => PostgreSqlDeploymentIdentity.Legacy,
        DatabaseIdentityName.Orchestrix when CustomIdentity is null => PostgreSqlDeploymentIdentity.Orchestrix,
        DatabaseIdentityName.Custom when CustomIdentity is not null && !CustomIdentity.SupportsCurrentLineage => CustomIdentity,
        _ => throw new ConfigurationException("Invalid PostgreSQL identity selection.")
    };

    internal PostgreSqlConnectionOptions OptionsFor(DatabaseConnection connection)
    {
        var identity = Map;
        var (database, login) = identity.GetConnectionIdentity(connection.Purpose);
        return new(connection.Purpose, connection.TlsMode, identity, Lineage)
        {
            Host = connection.Host,
            Port = connection.Port,
            TransportPolicy = connection.TransportPolicy,
            RootCertificateFile = connection.RootCertificateFile,
            Database = database,
            Username = login,
            ApplicationName = "Orchestrix"
        };
    }

    internal void Validate(HostPlatform host, DeploymentKind deployment)
    {
        try
        {
            Map.Validate();
            if (!Enum.IsDefined(Lineage))
                throw new ConfigurationException("Unsupported PostgreSQL migration lineage.");
            if (Lineage == PostgreSqlMigrationLineage.PortableV1 && Identity == DatabaseIdentityName.Legacy)
                throw new ConfigurationException("Portable migration lineage requires a portable database identity.");
            if (Credentials == CredentialBackend.MountedSecret)
            {
                if (!MountedSecretCredentials.Supports(host) || !MountedSecretCredentials.ValidDirectory(MountedSecretDirectory))
                    throw new ConfigurationException("Mounted secrets require a supported host and an explicit absolute directory.");
            }
            else if (MountedSecretDirectory is not null)
                throw new ConfigurationException("A mounted secret directory requires the mounted secret backend.");

            if (Connections.IsEmpty)
            {
                if (Credentials != CredentialBackend.None)
                    throw new ConfigurationException("A database credential backend requires connection purposes.");
                if (Lineage == PostgreSqlMigrationLineage.PortableV1)
                    throw new ConfigurationException("The portable migration lineage requires explicit connection purposes.");
                return;
            }

            if (Lineage == PostgreSqlMigrationLineage.Legacy && !Map.SupportsCurrentLineage)
                throw new ConfigurationException("The selected database identity has no supported migration lineage.");
            if (Credentials == CredentialBackend.None || Connections.Any(connection => connection is null) ||
                Connections.Select(connection => connection.Purpose).Distinct().Count() != Connections.Length)
                throw new ConfigurationException("Database connections require distinct purposes and an explicit credential backend.");
            if (Credentials == CredentialBackend.LegacyKeychain &&
                (host != HostPlatform.Macos || deployment != DeploymentKind.Native || Lineage != PostgreSqlMigrationLineage.Legacy))
                throw new ConfigurationException("Legacy Keychain credentials require native macOS operator tooling.");

            var references = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var connection in Connections)
            {
                var reference = connection.CredentialReference;
                var validReference = Credentials switch
                {
                    CredentialBackend.Environment => EnvironmentCredentials.ValidReference(reference),
                    CredentialBackend.MountedSecret => MountedSecretCredentials.ValidReference(reference),
                    CredentialBackend.LegacyKeychain => reference is null,
                    _ => false
                };
                if (!validReference || (reference is not null && !references.Add(reference)))
                    throw new ConfigurationException("Database credential references must match the backend and be unique to their purpose.");

                if (Credentials == CredentialBackend.LegacyKeychain &&
                    (!IPAddress.TryParse(connection.Host, out var address) || !IPAddress.IsLoopback(address)))
                    throw new ConfigurationException("Legacy Keychain credentials require a literal loopback PostgreSQL host.");

                OptionsFor(connection).ValidateSettings();
            }
        }
        catch (ArgumentException)
        {
            throw new ConfigurationException("Invalid PostgreSQL role mapping, connection or transport settings.");
        }
    }
}

internal sealed record DeploymentConfiguration(
    DeploymentProfile Profile, DeploymentKind Deployment, string DataDirectory, string RecoveryDirectory,
    ImmutableArray<ProviderConfiguration> Providers, RoutingPreferences Routing, ResourcePolicy Resources,
    SecurityPolicy Security, DatabaseConfiguration? Database)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    internal static DeploymentConfiguration Load(string? path, Func<string, string?>? getEnvironment = null,
        HostPlatform? host = null)
    {
        getEnvironment ??= Environment.GetEnvironmentVariable;
        var platform = host ?? HostPlatformDetection.Current;
        var file = ReadFile(path);
        var profile = getEnvironment("ORCHESTRIX_PROFILE") switch
        {
            null => file.Profile ?? DeploymentProfile.Portable,
            "portable" => DeploymentProfile.Portable,
            "macosReference" => DeploymentProfile.MacosReference,
            _ => throw new ConfigurationException("Invalid ORCHESTRIX_PROFILE.")
        };
        var deployment = file.Deployment ?? DeploymentKind.Native;
        if (profile == DeploymentProfile.MacosReference &&
            (platform != HostPlatform.Macos || deployment != DeploymentKind.Native))
            throw new ConfigurationException("The macOS reference profile requires native macOS.");

        var reference = profile == DeploymentProfile.MacosReference;
        var defaultRoot = reference
            ? DefaultDirectory(Environment.SpecialFolder.UserProfile, ".engineering-orchestrator")
            : DefaultDirectory(Environment.SpecialFolder.LocalApplicationData, "Orchestrix");
        var data = FullDirectory(getEnvironment("ORCHESTRIX_DATA_DIRECTORY") ?? file.DataDirectory ?? defaultRoot);
        var recovery = FullDirectory(getEnvironment("ORCHESTRIX_RECOVERY_DIRECTORY") ?? file.RecoveryDirectory ??
            (reference ? defaultRoot : Path.Combine(data, "recovery")));
        var config = new DeploymentConfiguration(profile, deployment, data, recovery,
            file.Providers ?? (reference ? [new("codex", "codex", false, new(EndpointKind.LocalProcess, null, "codex"))] : []),
            file.Routing ?? (reference ? new() { Strategy = RoutingStrategy.SubscriptionFirst, PreferredProviders = ["codex"] } : new() { Strategy = RoutingStrategy.OfflineOnly }),
            file.Resources ?? new() { AllowSubscription = reference },
            file.Security ?? new() { AllowAgentExecution = reference },
            file.Database ?? (reference ? ReferenceDatabase() : null));
        config.Validate(platform);
        return config;
    }

    private static ConfigurationFile ReadFile(string? path)
    {
        if (path is null)
            return new();
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length > 256 * 1024)
                throw new ConfigurationException("The configuration file exceeds the size limit.");
            using var document = JsonDocument.Parse(input);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                document.RootElement.EnumerateObject().Any(property => property.Value.ValueKind == JsonValueKind.Null))
                throw new ConfigurationException("A JSON configuration object with explicit values is required.");
            return document.RootElement.Deserialize<ConfigurationFile>(Json)!;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new ConfigurationException("Cannot read a valid configuration file.");
        }
    }

    private static DatabaseConfiguration ReferenceDatabase() => new()
    {
        Identity = DatabaseIdentityName.Legacy,
        Credentials = CredentialBackend.LegacyKeychain,
        Connections = [.. Enum.GetValues<PostgreSqlConnectionPurpose>().Select(purpose =>
            new DatabaseConnection(purpose, "127.0.0.1", 5432, PostgreSqlTlsMode.DisableOnLoopback, null))]
    };

    private void Validate(HostPlatform host)
    {
        if (Resources.MaximumDurationSeconds is < 1 or > 86400)
            throw new ConfigurationException("The execution duration limit must be between 1 and 86400 seconds.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var provider in Providers)
        {
            if (provider is null || !ValidIdentifier(provider.Id) || !ValidIdentifier(provider.Adapter) ||
                !ids.Add(provider.Id) || provider.Endpoint is null)
                throw new ConfigurationException("Provider registrations require unique identifiers and an endpoint.");
            ValidateEndpoint(provider.Endpoint);
        }

        if (Routing.PreferredProviders.Any(id => id is null || !ids.Contains(id)) ||
            Routing.PreferredProviders.Distinct(StringComparer.Ordinal).Count() != Routing.PreferredProviders.Length ||
            (Routing.Strategy == RoutingStrategy.ExplicitProvider &&
                (Routing.PreferredProviders.Length != 1 ||
                    !Providers.Any(provider => provider.Enabled && provider.Id == Routing.PreferredProviders[0]))) ||
            (Routing.Strategy == RoutingStrategy.Weighted) != !Routing.Weights.IsEmpty ||
            Routing.Weights.Any(weight => weight is null || weight.Weight is <= 0 or > 1) ||
            Routing.Weights.Select(weight => weight.Objective).Distinct().Count() != Routing.Weights.Length)
            throw new ConfigurationException("Invalid routing preferences.");

        Database?.Validate(host, Deployment);
    }

    private static void ValidateEndpoint(ExecutionEndpoint endpoint)
    {
        if (endpoint.Kind == EndpointKind.LocalProcess && endpoint.Address is null &&
            endpoint.Executable is { Length: > 0 } executable &&
            (ValidIdentifier(executable) || IsCanonicalAbsolutePath(executable)))
            return;

        if (endpoint.Executable is null && Uri.TryCreate(endpoint.Address, UriKind.Absolute, out var uri) &&
            uri.Host.Length > 0 && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
            (endpoint.Kind == EndpointKind.RemoteHttps && uri.Scheme == Uri.UriSchemeHttps ||
             endpoint.Kind == EndpointKind.LocalHttp && uri.Scheme == Uri.UriSchemeHttp &&
                IPAddress.TryParse(uri.IdnHost, out var ip) && IPAddress.IsLoopback(ip)))
            return;

        throw new ConfigurationException("Invalid execution endpoint.");
    }

    private static bool ValidIdentifier(string? value) => value is { Length: >= 1 and <= 64 } &&
        char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

    private static string? DefaultDirectory(Environment.SpecialFolder folder, string name)
    {
        var directory = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        return string.IsNullOrEmpty(directory) ? null : Path.Combine(directory, name);
    }

    private static string FullDirectory(string? path) =>
        IsCanonicalAbsolutePath(path) ? Path.TrimEndingDirectorySeparator(path!) :
            throw new ConfigurationException("An absolute host data and recovery directory is required.");

    private static bool IsCanonicalAbsolutePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl) || !Path.IsPathFullyQualified(path))
            return false;
        if (OperatingSystem.IsWindows() && (path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            path.StartsWith(@"\\.\", StringComparison.Ordinal)))
            return false;
        try
        {
            // Reject relative elements and aliases that the host would normalise.
            return string.Equals(Path.GetFullPath(path), path, StringComparison.Ordinal);
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    private sealed record ConfigurationFile
    {
        public DeploymentProfile? Profile { get; init; }
        public DeploymentKind? Deployment { get; init; }
        public string? DataDirectory { get; init; }
        public string? RecoveryDirectory { get; init; }
        public ImmutableArray<ProviderConfiguration>? Providers { get; init; }
        public RoutingPreferences? Routing { get; init; }
        public ResourcePolicy? Resources { get; init; }
        public SecurityPolicy? Security { get; init; }
        public DatabaseConfiguration? Database { get; init; }
    }
}

internal sealed class ConfigurationException(string message) : Exception(message);
