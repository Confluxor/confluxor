using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Orchestrix.Persistence.PostgreSql.Migrations;
using System.Data;
using System.Data.Common;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace Orchestrix.Persistence.PostgreSql;

/// <summary>Owns one Npgsql pool. Create once per purpose and reuse for the host's lifetime.</summary>
public sealed class PostgreSqlConnectionSource : IDisposable, IAsyncDisposable
{
    private NpgsqlDataSource? _dataSource;
    private readonly Func<bool>? credentialEpoch;
    private readonly X509Certificate2Collection? approvedRoots;

    internal PostgreSqlConnectionPurpose Purpose { get; }
    internal TimeSpan OperationTimeout { get; }
    internal PostgreSqlMigrationLineage Lineage { get; }
    internal PortableDatabaseBoundary? PortableBoundary { get; }

    /// <summary>Builds a pool using an externally supplied password without opening a connection.</summary>
    public PostgreSqlConnectionSource(PostgreSqlConnectionOptions options, string password)
        : this(options, password, null) { }

    internal PostgreSqlConnectionSource(PostgreSqlConnectionOptions options, string password, Func<bool>? credentialEpoch,
        X509Certificate2Collection? approvedRoots = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var host = options.ValidateAndGetHost(password);
        this.credentialEpoch = credentialEpoch;
        this.approvedRoots = approvedRoots;
        Purpose = options.Purpose;
        Lineage = options.Lineage;
        PortableBoundary = Lineage == PostgreSqlMigrationLineage.PortableV1 ? new(options) : null;
        OperationTimeout = TimeSpan.FromSeconds(options.CommandTimeoutSeconds);

        var settings = new NpgsqlConnectionStringBuilder
        {
            Host = host,
            Port = options.Port,
            Database = options.Database,
            Username = options.Username,
            Timeout = options.ConnectionTimeoutSeconds,
            CommandTimeout = options.CommandTimeoutSeconds,
            Pooling = true,
            // An ambient transaction can retain a connector outside the pool's discard path.
            Enlist = Purpose is PostgreSqlConnectionPurpose.ProductionRuntime or PostgreSqlConnectionPurpose.TestRuntime,
            MinPoolSize = options.MinPoolSize,
            MaxPoolSize = options.MaxPoolSize,
            ApplicationName = options.ApplicationName,
            SslMode = options.TlsMode == PostgreSqlTlsMode.VerifyFull ? SslMode.VerifyFull : SslMode.Disable,
            GssEncryptionMode = GssEncryptionMode.Disable,
            RequireAuth = "ScramSHA256",
            PersistSecurityInfo = false,
            IncludeErrorDetail = false,
            LogParameters = false
        };
        if (approvedRoots is not null && (options.TlsMode != PostgreSqlTlsMode.VerifyFull || approvedRoots.Count == 0))
            throw new InvalidOperationException("An approved PostgreSQL trust epoch requires verified TLS and a nonempty root set.");
        if (approvedRoots is null && options.RootCertificateFile is { } rootCertificateFile)
            settings.RootCertificate = rootCertificateFile;
        if (PortableBoundary is not null)
        {
            settings.SearchPath = "pg_catalog, pg_temp";
            settings.Enlist = false;
        }

        var builder = new NpgsqlDataSourceBuilder(settings.ConnectionString) { Name = options.Purpose.ToString() };
        if (options.TlsMode == PostgreSqlTlsMode.VerifyFull)
            builder.UseSslClientAuthenticationOptionsCallback(ssl => ssl.EnabledSslProtocols =
                options.TransportPolicy == PostgreSqlTransportPolicy.Tls13
                    ? SslProtocols.Tls13 : SslProtocols.Tls12 | SslProtocols.Tls13);
        if (approvedRoots is not null) builder.UseRootCertificates(approvedRoots);
        // Keep the credential outside the connection string for the entire lifetime of the pool.
        _dataSource = builder
            .UseLoggerFactory(NullLoggerFactory.Instance)
            .UsePasswordProvider(_ => password, (_, _) => ValueTask.FromResult(password))
            .Build();
    }

    /// <summary>Opens a pooled connection. The caller must dispose the returned connection.</summary>
    public ValueTask<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
    {
        var dataSource = Volatile.Read(ref _dataSource)
            ?? throw new ObjectDisposedException(nameof(PostgreSqlConnectionSource));

        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<NpgsqlConnection>(cancellationToken);
        if (credentialEpoch is not null)
            return OpenCurrentEpochAsync(dataSource, cancellationToken);
        return PortableBoundary is { } boundary
            ? OpenVerifiedRuntimeAsync(dataSource, boundary, cancellationToken)
            : dataSource.OpenConnectionAsync(cancellationToken);
    }

    private async ValueTask<NpgsqlConnection> OpenCurrentEpochAsync(NpgsqlDataSource dataSource, CancellationToken token)
    {
        if (!credentialEpoch!())
        {
            dataSource.Clear();
            throw new InvalidOperationException("The PostgreSQL credential epoch was fenced.");
        }
        var connection = PortableBoundary is { } boundary
            ? await OpenVerifiedRuntimeAsync(dataSource, boundary, token)
            : await dataSource.OpenConnectionAsync(token);
        if (credentialEpoch()) return connection;
        dataSource.Clear();
        await connection.DisposeAsync();
        throw new InvalidOperationException("The PostgreSQL credential epoch changed during checkout.");
    }

    private async ValueTask<NpgsqlConnection> OpenVerifiedRuntimeAsync(NpgsqlDataSource dataSource,
        PortableDatabaseBoundary boundary, CancellationToken token)
    {
        if (Purpose is not (PostgreSqlConnectionPurpose.ProductionRuntime or PostgreSqlConnectionPurpose.TestRuntime))
            throw new InvalidOperationException("Portable migration connections require the migration runner.");
        var connection = await dataSource.OpenConnectionAsync(token);
        try
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            using var configure = PostgreSqlMigrationSession.Command(connection, transaction, "SET TRANSACTION READ ONLY");
            await configure.ExecuteNonQueryAsync(token);
            var relations = await ReadRuntimeRelationsAsync(connection, transaction, token);
            if (!await boundary.VerifySessionAsync(connection, transaction, token) ||
                !await boundary.VerifySchemaAsync(connection, transaction, true, true, true,
                    schedulingExists: relations.Scheduling, clarificationExists: relations.Scheduling,
                    membershipExists: relations.Scheduling, workSourcesExist: relations.WorkSources,
                    memberCreditsExist: relations.WorkSources, draftIntentsExist: relations.DraftIntents,
                    draftEventsExist: relations.DraftEvents, reportingExists: relations.Reporting,
                    operationalEventsExist: relations.Operational, incidentsExist: relations.Incidents,
                    securityDecisionsExist: null, stageReferenceIndexExists: null, decisionRetentionExists: null, guardrailJournalExists: null, governanceArchiveExists: null, governanceAttributionExists: null, draftContinuationsExist: null, token: token))
                throw new InvalidOperationException("The portable PostgreSQL runtime boundary could not be verified.");
            await transaction.RollbackAsync(token);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    // Each column selects the same schema stage as its former scalar probe. A false value
    // is meaningful on an older schema. The boundary verifies the entire selected stage.
    private static readonly string[] RuntimeRelationNames =
    [
        "orchestration.scheduler_state", "orchestration.work_sources",
        "orchestration.draft_publication_intents", "orchestration.draft_publication_events",
        "observability.reporting_events", "observability.operational_events", "observability.incident_transitions"
    ];

    private readonly record struct RuntimeRelations(bool Scheduling, bool WorkSources, bool DraftIntents,
        bool DraftEvents, bool Reporting, bool Operational, bool Incidents);

    private static async Task<RuntimeRelations> ReadRuntimeRelationsAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, CancellationToken token)
    {
        using var command = PostgreSqlMigrationSession.Command(connection, transaction, """
            SELECT to_regclass($1::text) IS NOT NULL, to_regclass($2::text) IS NOT NULL,
                   to_regclass($3::text) IS NOT NULL, to_regclass($4::text) IS NOT NULL,
                   to_regclass($5::text) IS NOT NULL, to_regclass($6::text) IS NOT NULL,
                   to_regclass($7::text) IS NOT NULL
            """);
        foreach (var name in RuntimeRelationNames)
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = name });

        await using var reader = await command.ExecuteReaderAsync(token);
        return await ReadRelationResultAsync(reader, token);
    }

    private static async Task<RuntimeRelations> ReadRelationResultAsync(DbDataReader reader, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (reader.FieldCount != RuntimeRelationNames.Length || !await reader.ReadAsync(token))
            throw new InvalidOperationException("The portable PostgreSQL relation result is incomplete.");

        var result = new RuntimeRelations(reader.GetBoolean(0), reader.GetBoolean(1), reader.GetBoolean(2),
            reader.GetBoolean(3), reader.GetBoolean(4), reader.GetBoolean(5), reader.GetBoolean(6));
        if (await reader.ReadAsync(token) || await reader.NextResultAsync(token))
            throw new InvalidOperationException("The portable PostgreSQL relation result has unexpected rows.");

        token.ThrowIfCancellationRequested();
        return result;
    }

    // Capture the actual owning pool. NpgsqlConnection.ClearPool searches the global connection-string pool registry.
    internal async ValueTask<(NpgsqlConnection Connection, Action Discard)> OpenMigrationConnectionAsync(
        CancellationToken cancellationToken)
    {
        if (Purpose is not (PostgreSqlConnectionPurpose.TestMigration or PostgreSqlConnectionPurpose.ProductionMigration))
            throw new InvalidOperationException("A migration connection purpose is required.");

        var dataSource = Volatile.Read(ref _dataSource)
            ?? throw new ObjectDisposedException(nameof(PostgreSqlConnectionSource));
        cancellationToken.ThrowIfCancellationRequested();
        var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return (connection, dataSource.Clear);
    }

    /// <summary>Disposes the pool. The owner should finish operations before disposing it.</summary>
    public void Dispose()
    {
        var source = Interlocked.Exchange(ref _dataSource, null);
        if (source is null) return;
        try { source.Dispose(); }
        finally { DisposeRoots(); }
    }

    /// <inheritdoc cref="Dispose"/>
    public async ValueTask DisposeAsync()
    {
        var dataSource = Interlocked.Exchange(ref _dataSource, null);
        if (dataSource is null) return;
        try { await dataSource.DisposeAsync(); }
        finally { DisposeRoots(); }
    }

    internal void WithdrawPool() => Volatile.Read(ref _dataSource)?.Clear();

    private void DisposeRoots()
    {
        if (approvedRoots is null) return;
        foreach (var root in approvedRoots) root.Dispose();
    }
}
