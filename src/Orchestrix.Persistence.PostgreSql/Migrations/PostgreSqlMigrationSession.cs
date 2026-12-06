using System.Collections.Immutable;
using System.Data;
using Npgsql;

namespace Orchestrix.Persistence.PostgreSql.Migrations;

internal sealed class PostgreSqlMigrationSession(
    NpgsqlConnection connection, PostgreSqlConnectionPurpose purpose, Action discard,
    PortableDatabaseBoundary? portable = null) : IMigrationSession
{
    internal const long AdvisoryLockId = 0x454F4D4947524154;
    private static readonly MigrationIdentity Production = LegacyMigrationIdentity(PostgreSqlDeploymentIdentity.Legacy.Production);
    private static readonly MigrationIdentity Test = LegacyMigrationIdentity(PostgreSqlDeploymentIdentity.Legacy.Test);

    private static MigrationIdentity LegacyMigrationIdentity(PostgreSqlRoleSet roles) =>
        new(roles.Database, roles.Migrator, roles.Owner, roles.Runtime, $"SET LOCAL ROLE {roles.Owner}");

    private readonly MigrationIdentity _identity = IdentityFor(purpose);

    internal static MigrationIdentity IdentityFor(PostgreSqlConnectionPurpose purpose) => purpose switch
    {
        PostgreSqlConnectionPurpose.ProductionMigration => Production,
        PostgreSqlConnectionPurpose.TestMigration => Test,
        _ => throw new ArgumentException("A migration connection purpose is required.", nameof(purpose))
    };

    public async Task<bool> VerifyIdentityAsync(CancellationToken token)
    {
        if (portable is not null)
            return await portable.VerifySessionAsync(connection, null, token);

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
            await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, token),
            portable?.AssumeRole ?? _identity.AssumeRole, portable?.Runtime ?? _identity.Runtime, portable);

    public void Discard() => discard();
    public ValueTask DisposeAsync() => connection.DisposeAsync();

    internal static NpgsqlCommand Command(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql) =>
        new(sql, connection, transaction) { CommandTimeout = 30 };

    internal sealed record MigrationIdentity(string Database, string Login, string Owner, string Runtime, string AssumeRole);
}

internal sealed class PostgreSqlMigrationTransaction(
    NpgsqlConnection connection, NpgsqlTransaction transaction, string assumeRole, string runtime,
    PortableDatabaseBoundary? portable = null) : IMigrationTransaction
{
    public async Task ConfigureAsync(bool readOnly, CancellationToken token)
    {
        await ExecuteAsync(readOnly ? "SET TRANSACTION READ ONLY" : "SET TRANSACTION READ WRITE", token);
        await ExecuteAsync("SET LOCAL search_path = pg_catalog, pg_temp; SET LOCAL statement_timeout = '30s'", token);
        if (portable is not null && !await portable.VerifySessionAsync(connection, transaction, token))
            throw new MigrationValidationException(MigrationError.IdentityMismatch, "Unexpected portable database or role boundary.");
        await ExecuteAsync(assumeRole, token);
    }

    public async Task<MigrationHistory> ReadHistoryAsync(CancellationToken token)
    {
        using (var inspect = Command(portable is null ? MigrationHistorySql.Inspect : MigrationHistorySql.PortableInspect))
        {
            inspect.Parameters.Add(new NpgsqlParameter<string> { TypedValue = runtime });
            var state = await inspect.ExecuteScalarAsync(token);
            if (state is null)
            {
                if (portable is not null && !await portable.VerifySchemaAsync(connection, transaction, false, false, false, token))
                    return new(MigrationInfrastructure.Unexpected, []);
                return new(MigrationInfrastructure.Uninitialised, []);
            }
            if (state is not true)
                return new(MigrationInfrastructure.Unexpected, []);
        }

        using var read = Command("""
            SELECT migration_id, name, checksum, applied_at, execution_duration_ms
            FROM metadata.schema_migrations ORDER BY migration_id
            """);
        var rows = ImmutableArray.CreateBuilder<AppliedMigration>();
        await using (var reader = await read.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
            {
                var row = ReadRow(reader);
                if (row.AppliedAt == DateTimeOffset.MinValue || row.AppliedAt == DateTimeOffset.MaxValue)
                    throw new MigrationValidationException(MigrationError.Drift, "Invalid migration timestamp.");
                rows.Add(row);
            }
        }

        if (portable is not null)
        {
            // Preserve the runner's precise history drift errors before inspecting the matching schema stage.
            var applied = MigrationPlan.Create(MigrationCatalog.LoadEmbedded(PostgreSqlMigrationLineage.PortableV1), rows).Applied;
            if (!await portable.VerifySchemaAsync(connection, transaction, true, applied.Length >= 1, applied.Length >= 2, token, applied.Length >= 3, applied.Any(m => m.Id == 1004), applied.Any(m => m.Id == 1005), applied.Any(m => m.Id == 1006), applied.Any(m => m.Id == 1007), applied.Any(m => m.Id == 1008), applied.Any(m => m.Id == 1009), applied.Any(m => m.Id == 1010), applied.Any(m => m.Id == 1011), applied.Any(m => m.Id == 1012), applied.Any(m => m.Id == 1013), applied.Any(m => m.Id == 1014)))
                return new(MigrationInfrastructure.Unexpected, []);
        }
        return new(rows.Count == 0 ? MigrationInfrastructure.Empty : MigrationInfrastructure.Existing, rows.ToImmutable());
    }

    public Task BootstrapAsync(CancellationToken token) =>
        ExecuteAsync(portable is null ? MigrationHistorySql.Bootstrap : MigrationHistorySql.PortableBootstrap, token);

    public async Task ExecuteSqlAsync(MigrationDefinition migration, CancellationToken token)
    {
        if (portable is not null)
        {
            using var configure = Command("SELECT pg_catalog.set_config('orchestrix.runtime_role', $1, true)");
            configure.Parameters.Add(new NpgsqlParameter<string> { TypedValue = runtime });
            await configure.ExecuteNonQueryAsync(token);
        }
        await ExecuteAsync(migration.Sql, token);
    }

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
        AppliedMigration row;
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            if (!await reader.ReadAsync(token))
                throw new MigrationValidationException(MigrationError.ExecutionFailure, "Migration history insert returned no row.");
            row = ReadRow(reader);
        }
        if (portable is not null && (await ReadHistoryAsync(token)).Infrastructure != MigrationInfrastructure.Existing)
            throw new MigrationValidationException(MigrationError.UnexpectedInfrastructure, "Portable migration boundary validation failed.");
        return row;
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
