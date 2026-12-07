using System.Net;

namespace Orchestrix.Persistence.PostgreSql;

public enum PostgreSqlConnectionPurpose
{
    ProductionRuntime,
    ProductionMigration,
    TestRuntime,
    TestMigration
}

public enum PostgreSqlTlsMode
{
    VerifyFull,
    DisableOnLoopback
}

public enum PostgreSqlTransportPolicy
{
    Compatible,
    Tls13,
    HybridRequired
}

/// <summary>Connection settings for one PostgreSQL purpose. Credentials are supplied separately.</summary>
public sealed record PostgreSqlConnectionOptions
{
    private readonly int _roleLimit;

    public PostgreSqlConnectionOptions(PostgreSqlConnectionPurpose purpose, PostgreSqlTlsMode tlsMode)
        : this(purpose, tlsMode, PostgreSqlDeploymentIdentity.Legacy) { }

    public PostgreSqlConnectionOptions(PostgreSqlConnectionPurpose purpose, PostgreSqlTlsMode tlsMode,
        PostgreSqlDeploymentIdentity identity) : this(purpose, tlsMode, identity, PostgreSqlMigrationLineage.Legacy) { }

    public PostgreSqlConnectionOptions(PostgreSqlConnectionPurpose purpose, PostgreSqlTlsMode tlsMode,
        PostgreSqlDeploymentIdentity identity, PostgreSqlMigrationLineage lineage)
    {
        ArgumentNullException.ThrowIfNull(identity);
        identity.ValidateLineage(lineage);

        Purpose = purpose;
        TlsMode = tlsMode;
        Identity = identity;
        Lineage = lineage;
        (MaxPoolSize, _roleLimit) = purpose switch
        {
            PostgreSqlConnectionPurpose.ProductionRuntime => (10, 20),
            PostgreSqlConnectionPurpose.TestRuntime => (5, 10),
            PostgreSqlConnectionPurpose.ProductionMigration or PostgreSqlConnectionPurpose.TestMigration => (1, 3),
            _ => throw new ArgumentException("A supported PostgreSQL connection purpose is required.", nameof(purpose))
        };
    }

    public PostgreSqlDeploymentIdentity Identity { get; }
    public PostgreSqlMigrationLineage Lineage { get; }
    public PostgreSqlConnectionPurpose Purpose { get; }
    public PostgreSqlTlsMode TlsMode { get; }
    public PostgreSqlTransportPolicy TransportPolicy { get; init; } = PostgreSqlTransportPolicy.Compatible;
    public string? RootCertificateFile { get; init; }
    /// <summary>A V06 effect-producing host requires the protected journal even on a clean older catalog.</summary>
    public bool RequireDecisionRetention { get; init; }
    public bool RequireGovernanceArchive { get; init; }
    public string Host { get; init; } = "localhost";
    public int Port { get; init; } = 5432;
    public required string Database { get; init; }
    public required string Username { get; init; }
    public int ConnectionTimeoutSeconds { get; init; } = 5;
    public int CommandTimeoutSeconds { get; init; } = 30;
    public int MinPoolSize { get; init; }
    public int MaxPoolSize { get; init; }
    public string ApplicationName { get; init; } = "EngineeringOrchestrator";

    /// <summary>Checks settings and credential presence without resolving the host or opening a connection.</summary>
    public void Validate(string? password) => ValidateAndGetHost(password);

    /// <summary>Validates the connection settings without retrieving credentials or opening a connection.</summary>
    public void ValidateSettings() => GetValidatedHost();

    internal string ValidateAndGetHost(string? password)
    {
        var host = GetValidatedHost();
        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("An externally supplied PostgreSQL password is required.", nameof(password));
        return host;
    }

    private string GetValidatedHost()
    {
        var (database, login) = Identity.GetConnectionIdentity(Purpose);
        if (Database != database || Username != login)
            throw new ArgumentException("The PostgreSQL database and login must match the connection purpose.");

        if (Port is < 1 or > 65535)
            throw new ArgumentException("The PostgreSQL port must be between 1 and 65535.", nameof(Port));
        if (ConnectionTimeoutSeconds is < 1 or > 1024)
            throw new ArgumentException("The PostgreSQL connection timeout must be between 1 and 1024 seconds.", nameof(ConnectionTimeoutSeconds));
        if (CommandTimeoutSeconds is < 1 or > int.MaxValue / 1000)
            throw new ArgumentException("The PostgreSQL command timeout must be positive and fit in milliseconds.", nameof(CommandTimeoutSeconds));
        if (MaxPoolSize < 1 || MaxPoolSize > _roleLimit || MinPoolSize < 0 || MinPoolSize > MaxPoolSize)
            throw new ArgumentException("The PostgreSQL pool sizes must be ordered and the maximum must fit the login's connection limit.");
        if (string.IsNullOrWhiteSpace(ApplicationName) || ApplicationName.Any(char.IsControl))
            throw new ArgumentException("A PostgreSQL application name without control characters is required.", nameof(ApplicationName));

        if (string.IsNullOrWhiteSpace(Host) || Uri.CheckHostName(Host) == UriHostNameType.Unknown)
            throw new ArgumentException("A single PostgreSQL TCP host without a port is required.", nameof(Host));

        if ((RequireDecisionRetention || RequireGovernanceArchive) && Lineage != PostgreSqlMigrationLineage.PortableV1)
            throw new InvalidOperationException("A verified portable journal boundary is required.");
        if (!Enum.IsDefined(TransportPolicy) || TransportPolicy == PostgreSqlTransportPolicy.HybridRequired)
            throw new ArgumentException("The requested PostgreSQL transport guarantee cannot be verified.");
        if (TlsMode != PostgreSqlTlsMode.VerifyFull &&
            (TransportPolicy != PostgreSqlTransportPolicy.Compatible || RootCertificateFile is not null))
            throw new ArgumentException("A transport policy or trust root requires verified PostgreSQL TLS.");
        if (RootCertificateFile is not null && (!Path.IsPathFullyQualified(RootCertificateFile) ||
            RootCertificateFile.Any(char.IsControl)))
            throw new ArgumentException("PostgreSQL trust requires an absolute public CA file path.");

        return TlsMode switch
        {
            PostgreSqlTlsMode.VerifyFull => Host,
            // Use a literal for plaintext localhost so name resolution cannot change the destination.
            PostgreSqlTlsMode.DisableOnLoopback when Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) => "127.0.0.1",
            PostgreSqlTlsMode.DisableOnLoopback when IPAddress.TryParse(Host, out var address) && IPAddress.IsLoopback(address) => address.ToString(),
            PostgreSqlTlsMode.DisableOnLoopback => throw new ArgumentException("Disabling PostgreSQL TLS requires a loopback host.", nameof(Host)),
            _ => throw new ArgumentException("An explicit supported PostgreSQL TLS mode is required.", nameof(TlsMode))
        };
    }

    public override string ToString() => nameof(PostgreSqlConnectionOptions);
}
