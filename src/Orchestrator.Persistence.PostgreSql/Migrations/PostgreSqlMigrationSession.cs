using System.Collections.Immutable;
using System.Data;
using Npgsql;

namespace Orchestrator.Persistence.PostgreSql.Migrations;

internal sealed class PostgreSqlMigrationSession(
    NpgsqlConnection connection, PostgreSqlConnectionPurpose purpose, Action discard) : IMigrationSession
{
    internal const long AdvisoryLockId = 0x454F4D4947524154;
    private static readonly MigrationIdentity Production = new(
        "engineering_orchestrator", "orchestrator_migrator", "orchestrator_owner", "orchestrator_app",
        "SET LOCAL ROLE orchestrator_owner");
    private static readonly MigrationIdentity Test = new(
        "engineering_orchestrator_test", "orchestrator_test_migrator", "orchestrator_test_owner", "orchestrator_test",
        "SET LOCAL ROLE orchestrator_test_owner");

    private readonly MigrationIdentity _identity = IdentityFor(purpose);

    internal static MigrationIdentity IdentityFor(PostgreSqlConnectionPurpose purpose) => purpose switch
    {
        PostgreSqlConnectionPurpose.ProductionMigration => Production,
        PostgreSqlConnectionPurpose.TestMigration => Test,
        _ => throw new ArgumentException("A migration connection purpose is required.", nameof(purpose))
    };

    public async Task<bool> VerifyIdentityAsync(CancellationToken token)
    {
        using var command = Command(connection, null, """
            SELECT pg_catalog.current_database()::pg_catalog.text = $1
               AND session_user::pg_catalog.text = $2 AND current_user = session_user
               AND pg_catalog.pg_get_userbyid(d.datdba)::pg_catalog.text = $3
            FROM pg_catalog.pg_database AS d
            WHERE d.datname = pg_catalog.current_database()
            """);
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = _identity.Database });
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = _identity.Login });
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = _identity.Owner });
        return await command.ExecuteScalarAsync(token) is true;
    }

    public Task<bool> TryLockAsync(CancellationToken token) =>
        LockAsync("SELECT pg_catalog.pg_try_advisory_lock($1)", token);

    public Task<bool> UnlockAsync(CancellationToken token) =>
        LockAsync("SELECT pg_catalog.pg_advisory_unlock($1)", token);

    private async Task<bool> LockAsync(string sql, CancellationToken token)
    {
        using var command = Command(connection, null, sql);
        command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = AdvisoryLockId });
        return await command.ExecuteScalarAsync(token) is true;
    }

    public async Task<IMigrationTransaction> BeginAsync(CancellationToken token) =>
        new PostgreSqlMigrationTransaction(connection,
            await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, token), _identity.AssumeRole, _identity.Runtime);

    public void Discard() => discard();
    public ValueTask DisposeAsync() => connection.DisposeAsync();

    internal static NpgsqlCommand Command(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql) =>
        new(sql, connection, transaction) { CommandTimeout = 30 };

    internal sealed record MigrationIdentity(string Database, string Login, string Owner, string Runtime, string AssumeRole);
}

internal sealed class PostgreSqlMigrationTransaction(
    NpgsqlConnection connection, NpgsqlTransaction transaction, string assumeRole, string runtime) : IMigrationTransaction
{
    public async Task ConfigureAsync(bool readOnly, CancellationToken token)
    {
        await ExecuteAsync(readOnly ? "SET TRANSACTION READ ONLY" : "SET TRANSACTION READ WRITE", token);
        await ExecuteAsync("SET LOCAL search_path = pg_catalog, pg_temp; SET LOCAL statement_timeout = '30s'", token);
        await ExecuteAsync(assumeRole, token);
    }

    public async Task<MigrationHistory> ReadHistoryAsync(CancellationToken token)
    {
        using (var inspect = Command(MigrationHistorySql.Inspect))
        {
            inspect.Parameters.Add(new NpgsqlParameter<string> { TypedValue = runtime });
            var state = await inspect.ExecuteScalarAsync(token);
            if (state is null)
                return new(MigrationInfrastructure.Uninitialised, []);
            if (state is not true)
                return new(MigrationInfrastructure.Unexpected, []);
        }

        using var read = Command("""
            SELECT migration_id, name, checksum, applied_at, execution_duration_ms
            FROM metadata.schema_migrations ORDER BY migration_id
            """);
        await using var reader = await read.ExecuteReaderAsync(token);
        var rows = ImmutableArray.CreateBuilder<AppliedMigration>();
        while (await reader.ReadAsync(token))
        {
            var row = ReadRow(reader);
            if (row.AppliedAt == DateTimeOffset.MinValue || row.AppliedAt == DateTimeOffset.MaxValue)
                throw new MigrationValidationException(MigrationError.Drift, "Invalid migration timestamp.");
            rows.Add(row);
        }

        return new(rows.Count == 0 ? MigrationInfrastructure.Empty : MigrationInfrastructure.Existing, rows.ToImmutable());
    }

    public Task BootstrapAsync(CancellationToken token) => ExecuteAsync(MigrationHistorySql.Bootstrap, token);

    public Task ExecuteSqlAsync(MigrationDefinition migration, CancellationToken token) => ExecuteAsync(migration.Sql, token);

    public async Task<AppliedMigration> RecordAsync(MigrationDefinition migration, long durationMs, CancellationToken token)
    {
        using var command = Command("""
            INSERT INTO metadata.schema_migrations (migration_id, name, checksum, execution_duration_ms)
            VALUES ($1, $2, $3, $4)
            RETURNING migration_id, name, checksum, applied_at, execution_duration_ms
            """);
        command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = migration.Id });
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = migration.Name });
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = migration.Checksum });
        command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = durationMs });
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
            throw new MigrationValidationException(MigrationError.ExecutionFailure, "Migration history insert returned no row.");
        return ReadRow(reader);
    }

    public Task CommitAsync(CancellationToken token) => transaction.CommitAsync(token);
    public Task RollbackAsync(CancellationToken token) => transaction.RollbackAsync(token);
    public ValueTask DisposeAsync() => transaction.DisposeAsync();

    private NpgsqlCommand Command(string sql) => PostgreSqlMigrationSession.Command(connection, transaction, sql);

    private async Task ExecuteAsync(string sql, CancellationToken token)
    {
        using var command = Command(sql);
        await command.ExecuteNonQueryAsync(token);
    }

    private static AppliedMigration ReadRow(NpgsqlDataReader reader) =>
        new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
            reader.GetFieldValue<DateTimeOffset>(3), reader.GetInt64(4));
}
