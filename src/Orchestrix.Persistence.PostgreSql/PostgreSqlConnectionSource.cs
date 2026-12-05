using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Orchestrix.Persistence.PostgreSql.Migrations;
using System.Data;

namespace Orchestrix.Persistence.PostgreSql;

/// <summary>Owns one Npgsql pool. Create once per purpose and reuse for the host's lifetime.</summary>
public sealed class PostgreSqlConnectionSource : IDisposable, IAsyncDisposable
{
    private NpgsqlDataSource? _dataSource;

    internal PostgreSqlConnectionPurpose Purpose { get; }
    internal TimeSpan OperationTimeout { get; }
    internal PostgreSqlMigrationLineage Lineage { get; }
    internal PortableDatabaseBoundary? PortableBoundary { get; }

    /// <summary>Builds a pool using an externally supplied password without opening a connection.</summary>
    public PostgreSqlConnectionSource(PostgreSqlConnectionOptions options, string password)
    {
        ArgumentNullException.ThrowIfNull(options);
        var host = options.ValidateAndGetHost(password);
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
        if (PortableBoundary is not null)
        {
            settings.SearchPath = "pg_catalog, pg_temp";
            settings.Enlist = false;
        }

        var builder = new NpgsqlDataSourceBuilder(settings.ConnectionString) { Name = options.Purpose.ToString() };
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
        return PortableBoundary is { } boundary
            ? OpenVerifiedRuntimeAsync(dataSource, boundary, cancellationToken)
            : dataSource.OpenConnectionAsync(cancellationToken);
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
            using var scheduling = PostgreSqlMigrationSession.Command(connection, transaction,
                "SELECT to_regclass('orchestration.scheduler_state') IS NOT NULL");
            var schedulingExists = await scheduling.ExecuteScalarAsync(token) is true;
            using var workSources = PostgreSqlMigrationSession.Command(connection, transaction,
                "SELECT to_regclass('orchestration.work_sources') IS NOT NULL");
            using var draftIntents = PostgreSqlMigrationSession.Command(connection, transaction,
                "SELECT to_regclass('orchestration.draft_publication_intents') IS NOT NULL");
            using var draftEvents = PostgreSqlMigrationSession.Command(connection, transaction,
                "SELECT to_regclass('orchestration.draft_publication_events') IS NOT NULL");
            var draftEventsExist = await draftEvents.ExecuteScalarAsync(token) is true;
            using var reporting = PostgreSqlMigrationSession.Command(connection, transaction, "SELECT to_regclass('observability.reporting_events') IS NOT NULL");
            var reportingExists = await reporting.ExecuteScalarAsync(token) is true;
            using var operational = PostgreSqlMigrationSession.Command(connection, transaction, "SELECT to_regclass('observability.operational_events') IS NOT NULL");
            var operationalEventsExist = await operational.ExecuteScalarAsync(token) is true;
            using var incidents = PostgreSqlMigrationSession.Command(connection, transaction, "SELECT to_regclass('observability.incident_transitions') IS NOT NULL");
            var incidentsExist = await incidents.ExecuteScalarAsync(token) is true;
            var draftIntentsExist = await draftIntents.ExecuteScalarAsync(token) is true;
            var workSourcesExist = await workSources.ExecuteScalarAsync(token) is true;
            if (!await boundary.VerifySessionAsync(connection, transaction, token) ||
                !await boundary.VerifySchemaAsync(connection, transaction, true, true, true, token,
                    schedulingExists, clarificationExists: schedulingExists, membershipExists: schedulingExists,
                    workSourcesExist: workSourcesExist, memberCreditsExist: workSourcesExist, draftIntentsExist: draftIntentsExist, draftEventsExist: draftEventsExist, reportingExists: reportingExists,
                    operationalEventsExist: operationalEventsExist, incidentsExist: incidentsExist))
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
    public void Dispose() => Interlocked.Exchange(ref _dataSource, null)?.Dispose();

    /// <inheritdoc cref="Dispose"/>
    public ValueTask DisposeAsync()
    {
        var dataSource = Interlocked.Exchange(ref _dataSource, null);
        return dataSource is null ? ValueTask.CompletedTask : dataSource.DisposeAsync();
    }
}
