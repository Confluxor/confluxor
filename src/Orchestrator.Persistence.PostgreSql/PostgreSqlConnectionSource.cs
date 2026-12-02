using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Orchestrator.Persistence.PostgreSql;

/// <summary>Owns one Npgsql pool. Create once per purpose and reuse for the host's lifetime.</summary>
public sealed class PostgreSqlConnectionSource : IDisposable, IAsyncDisposable
{
    private NpgsqlDataSource? _dataSource;

    internal PostgreSqlConnectionPurpose Purpose { get; }
    internal TimeSpan OperationTimeout { get; }

    /// <summary>Builds a pool using an externally supplied password without opening a connection.</summary>
    public PostgreSqlConnectionSource(PostgreSqlConnectionOptions options, string password)
    {
        ArgumentNullException.ThrowIfNull(options);
        var host = options.ValidateAndGetHost(password);
        Purpose = options.Purpose;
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

        return cancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled<NpgsqlConnection>(cancellationToken)
            : dataSource.OpenConnectionAsync(cancellationToken);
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
