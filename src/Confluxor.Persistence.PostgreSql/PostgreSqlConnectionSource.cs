using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Confluxor.Persistence.PostgreSql.Migrations;
using System.Data;
using System.Data.Common;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace Confluxor.Persistence.PostgreSql;

/// <summary>Owns one Npgsql pool. Create once per purpose and reuse for the host's lifetime.</summary>
public sealed class PostgreSqlConnectionSource : IDisposable, IAsyncDisposable
{
    private NpgsqlDataSource? _dataSource;
    private readonly Func<bool>? credentialEpoch;
    private readonly Func<IDisposable>? holdCredentialEpoch;
    private int retired;
    // A failed driver close has an unknown physical lifetime. Keep the OS lease alive
    // until process exit. Each such failure permanently retires its owning source.
    private static readonly System.Collections.Concurrent.ConcurrentBag<IDisposable> UncertainClosures = new();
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
        : this(options, password, credentialEpoch, approvedRoots, null) { }

    internal PostgreSqlConnectionSource(PostgreSqlConnectionOptions options, string password, Func<bool>? credentialEpoch,
        X509Certificate2Collection? approvedRoots, Func<IDisposable>? holdCredentialEpoch)
    {
        ArgumentNullException.ThrowIfNull(options);
        var host = options.ValidateAndGetHost(password);
        if (holdCredentialEpoch != null && (credentialEpoch == null ||
            options.Purpose is not (PostgreSqlConnectionPurpose.ProductionRuntime or PostgreSqlConnectionPurpose.TestRuntime)))
            throw new InvalidOperationException("Credential ownership requires a current runtime epoch.");
        this.holdCredentialEpoch = holdCredentialEpoch;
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
        // An enlisted transaction may retain a physical connector after the logical
        // checkout closes. Enrolled sessions must have one explicit lifetime.
        if (holdCredentialEpoch != null) settings.Enlist = false;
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
        if (holdCredentialEpoch != null)
            throw new InvalidOperationException("An enrolled PostgreSQL source requires an owned checkout.");
        return OpenRuntimeAsync(cancellationToken);
    }

    internal async ValueTask<RuntimeCheckout> OpenRuntimeCheckoutAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (holdCredentialEpoch == null)
            return new RuntimeCheckout(this, await OpenRuntimeAsync(token), null);
        if (Volatile.Read(ref retired) != 0) throw new InvalidOperationException("The PostgreSQL source has been retired.");
        var pool = Volatile.Read(ref _dataSource) ?? throw new ObjectDisposedException(nameof(PostgreSqlConnectionSource));
        var ownership = holdCredentialEpoch() ?? throw new InvalidOperationException("PostgreSQL credential checkout authority is unavailable.");
        NpgsqlConnection connection;
        try
        {
            RequireCurrent();
            connection = await pool.OpenConnectionAsync(token);
        }
        catch
        {
            ownership.Dispose();
            throw;
        }
        var checkout = new RuntimeCheckout(this, connection, ownership);
        try
        {
            if (PortableBoundary is { } boundary) await VerifyRuntimeAsync(connection, boundary, token);
            RequireCurrent();
            return checkout;
        }
        catch
        {
            await checkout.DisposeAsync();
            throw;
        }

        void RequireCurrent()
        {
            if (Volatile.Read(ref retired) == 0 && credentialEpoch!()) return;
            WithdrawPool();
            throw new InvalidOperationException("The PostgreSQL credential epoch is no longer current.");
        }
    }

    internal sealed class RuntimeCheckout(PostgreSqlConnectionSource source, NpgsqlConnection connection, IDisposable? ownership) : IAsyncDisposable
    {
        internal NpgsqlConnection Connection { get; } = connection;
        public async ValueTask DisposeAsync()
        {
            // Return the physical connector to its owning pool before releasing the
            // credential coordinator. A subsequent fence can now clear this idle connector.
            try { await Connection.DisposeAsync(); }
            catch when (ownership != null)
            {
                UncertainClosures.Add(ownership);
                source.WithdrawPool();
                throw;
            }
            ownership?.Dispose();
        }
    }

    private ValueTask<NpgsqlConnection> OpenRuntimeAsync(CancellationToken cancellationToken)
    {
        var dataSource = Volatile.Read(ref _dataSource)
            ?? throw new ObjectDisposedException(nameof(PostgreSqlConnectionSource));
        if (Volatile.Read(ref retired) != 0)
            throw new InvalidOperationException("The PostgreSQL source has been retired.");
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
        if (Volatile.Read(ref retired) == 0 && credentialEpoch()) return connection;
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
            await VerifyRuntimeAsync(connection,boundary,token);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static async Task VerifyRuntimeAsync(NpgsqlConnection connection, PortableDatabaseBoundary boundary, CancellationToken token)
    {
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        using var configure = PostgreSqlMigrationSession.Command(connection, transaction, "SET TRANSACTION READ ONLY");
        await configure.ExecuteNonQueryAsync(token);
        var relations = await ReadRuntimeRelationsAsync(connection, transaction, token);
        if (!await boundary.VerifySessionAsync(connection, transaction, token))
            throw new PostgreSqlRuntimeBoundaryException(sessionRejected: true);
        if (!await boundary.VerifySchemaAsync(connection, transaction, true, true, true,
                schedulingExists: relations.Scheduling, clarificationExists: relations.Scheduling,
                membershipExists: relations.Scheduling, workSourcesExist: relations.WorkSources,
                memberCreditsExist: relations.WorkSources, draftIntentsExist: relations.DraftIntents,
                draftEventsExist: relations.DraftEvents, reportingExists: relations.Reporting,
                operationalEventsExist: relations.Operational, incidentsExist: relations.Incidents,
                securityDecisionsExist: null, stageReferenceIndexExists: null, decisionRetentionExists: null, guardrailJournalExists: null, governanceArchiveExists: null, governanceAttributionExists: null, draftContinuationsExist: null, token: token))
            throw new PostgreSqlRuntimeBoundaryException(sessionRejected: false);
        await transaction.RollbackAsync(token);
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

    internal void WithdrawPool()
    {
        if (holdCredentialEpoch != null) Interlocked.Exchange(ref retired, 1);
        Volatile.Read(ref _dataSource)?.Clear();
    }

    private void DisposeRoots()
    {
        if (approvedRoots is null) return;
        foreach (var root in approvedRoots) root.Dispose();
    }
}
