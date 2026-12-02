using Npgsql;
using NpgsqlTypes;
using Orchestrator.Persistence.PostgreSql;

internal static partial class LivePersistenceVerification
{
    private static async Task CheckPreflightAsync(PostgreSqlConnectionSource source, CancellationToken token)
    {
        await using var connection = await source.OpenConnectionAsync(token);
        using var command = new NpgsqlCommand("""
            SELECT current_database() = 'engineering_orchestrator_test'
                AND session_user = 'orchestrator_test_migrator' AND current_user = session_user
                AND NOT EXISTS (SELECT FROM pg_catalog.pg_event_trigger WHERE evtenabled <> 'D')
                AND NOT pg_catalog.pg_has_role(session_user, 'orchestrator_owner', 'SET')
            """, connection);
        Check(await command.ExecuteScalarAsync(token) is true);
    }

    private static async Task CheckPrivilegesAsync(PostgreSqlConnectionSource source, CancellationToken token)
    {
        await using var connection = await source.OpenConnectionAsync(token);
        using (var check = new NpgsqlCommand("""
            WITH targets(name) AS (VALUES
                ('orchestration.projects'), ('orchestration.tasks'), ('orchestration.executions'),
                ('orchestration.execution_attempts'), ('observability.execution_stages'),
                ('observability.execution_completions'), ('accounting.execution_consumption'),
                ('observability.quota_observations')
            ), relations AS (
                SELECT name, c.* FROM targets JOIN pg_catalog.pg_class c ON c.oid = to_regclass(name)
            )
            SELECT current_database() = 'engineering_orchestrator_test'
                AND session_user = 'orchestrator_test' AND current_user = session_user
                AND NOT pg_catalog.pg_has_role(session_user, 'orchestrator_test_owner', 'SET')
                AND NOT has_database_privilege(session_user, 'engineering_orchestrator', 'CONNECT')
                AND (SELECT count(*) = 3 FROM pg_namespace n
                     WHERE n.nspname IN ('orchestration', 'observability', 'accounting')
                       AND has_schema_privilege(n.oid, 'USAGE')
                       AND NOT has_schema_privilege(n.oid, 'CREATE, USAGE WITH GRANT OPTION')
                       AND NOT has_schema_privilege('orchestrator_app', n.oid, 'USAGE, CREATE')
                       AND NOT EXISTS (SELECT FROM aclexplode(n.nspacl) acl WHERE acl.grantee = 0))
                AND NOT has_function_privilege('orchestration.guard_execution_transition()', 'EXECUTE')
                AND EXISTS (
                    SELECT FROM pg_namespace n JOIN pg_class h ON h.relnamespace = n.oid
                    WHERE n.nspname = 'metadata' AND h.relname = 'schema_migrations'
                      AND NOT has_schema_privilege(session_user, n.oid, 'USAGE, CREATE')
                      AND NOT has_any_column_privilege(session_user, h.oid, 'SELECT, INSERT, UPDATE, REFERENCES')
                      AND NOT has_table_privilege(session_user, h.oid, 'DELETE, TRUNCATE, TRIGGER, MAINTAIN'))
                AND count(*) = 8 AND bool_and(
                    relkind = 'r' AND pg_get_userbyid(relowner) = 'orchestrator_test_owner'
                    AND has_table_privilege(oid, 'SELECT') AND has_any_column_privilege(oid, 'INSERT')
                    AND NOT has_table_privilege(oid, 'DELETE, TRUNCATE, TRIGGER, REFERENCES, MAINTAIN, UPDATE')
                    AND NOT has_table_privilege('orchestrator_app', oid, 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, TRIGGER, REFERENCES, MAINTAIN')
                    AND NOT has_any_column_privilege('orchestrator_app', oid, 'SELECT, INSERT, UPDATE, REFERENCES')
                    AND NOT has_any_column_privilege(oid, 'REFERENCES, SELECT WITH GRANT OPTION, INSERT WITH GRANT OPTION, UPDATE WITH GRANT OPTION')
                    AND NOT EXISTS (SELECT FROM aclexplode(relacl) a WHERE a.grantee = 0)
                    AND NOT EXISTS (
                        SELECT FROM pg_attribute attr CROSS JOIN LATERAL aclexplode(attr.attacl) a
                        WHERE attr.attrelid = oid AND a.grantee = 0)
                    AND NOT EXISTS (
                        SELECT FROM pg_attribute attr
                        WHERE attr.attrelid = relations.oid AND attr.attnum > 0 AND NOT attr.attisdropped
                          AND has_column_privilege(relations.oid, attr.attnum, 'INSERT') <>
                              (relations.name <> 'orchestration.executions' OR attr.attname IN
                                  ('execution_id', 'task_key', 'provider_id', 'mode', 'created_at')))
                    AND (CASE WHEN name = 'orchestration.executions' THEN
                         has_column_privilege(oid, 'version', 'UPDATE') AND has_column_privilege(oid, 'state', 'UPDATE')
                         AND has_column_privilege(oid, 'finished_at', 'UPDATE')
                         AND NOT has_column_privilege(oid, 'execution_id', 'UPDATE')
                         AND NOT has_column_privilege(oid, 'task_key', 'UPDATE')
                         AND NOT has_column_privilege(oid, 'provider_id', 'UPDATE')
                         AND NOT has_column_privilege(oid, 'mode', 'UPDATE')
                         AND NOT has_column_privilege(oid, 'created_at', 'UPDATE')
                         ELSE NOT has_any_column_privilege(oid, 'UPDATE') END)
                )
                AND NOT EXISTS (
                    SELECT FROM pg_trigger g JOIN relations r ON g.tgrelid = r.oid
                    WHERE NOT g.tgisinternal AND g.tgenabled <> 'D'
                      AND (r.name <> 'orchestration.executions' OR g.tgname <> 'guard_execution_transition'))
            FROM relations
            """, connection))
            Check(await check.ExecuteScalarAsync(token) is true);

        foreach (var sql in new[]
        {
            "SELECT migration_id FROM metadata.schema_migrations WHERE FALSE",
            "UPDATE orchestration.execution_attempts SET started_at = now() WHERE FALSE",
            "UPDATE observability.execution_stages SET recorded_at = now() WHERE FALSE",
            "UPDATE observability.execution_completions SET evidence = '{}' WHERE FALSE",
            "UPDATE accounting.execution_consumption SET attempts = 0 WHERE FALSE",
            "UPDATE observability.quota_observations SET evidence = '{}' WHERE FALSE",
            "DELETE FROM accounting.execution_consumption WHERE FALSE",
            "UPDATE orchestration.executions SET provider_id = 'unused' WHERE FALSE"
        })
        {
            await using var transaction = await connection.BeginTransactionAsync(token);
            using var probe = new NpgsqlCommand(sql, connection, transaction);
            try
            {
                await probe.ExecuteNonQueryAsync(token);
                throw new InvalidOperationException("A forbidden runtime operation was permitted.");
            }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.InsufficientPrivilege)
            {
                await transaction.RollbackAsync(token);
            }
        }
    }

    private static async Task RejectStartWithoutAttemptAsync(PostgreSqlConnectionSource source, Guid id, CancellationToken token)
    {
        await using var connection = await source.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        using var command = new NpgsqlCommand("""
            UPDATE orchestration.executions SET state = 1, version = 2 WHERE execution_id = $1
            """, connection, transaction);
        command.Parameters.AddWithValue(NpgsqlDbType.Uuid, id);
        try
        {
            await command.ExecuteNonQueryAsync(token);
            throw new InvalidOperationException("A start without an attempt was permitted.");
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.CheckViolation)
        {
            await transaction.RollbackAsync(token);
        }
    }

    private static async Task CheckIdentityIsolationAsync(PostgreSqlConnectionSource source, Fixture fixture, CancellationToken token)
    {
        await using var connection = await source.OpenConnectionAsync(token);
        using var query = new NpgsqlCommand("""
            SELECT NOT EXISTS (SELECT FROM orchestration.projects WHERE project_id = $1)
               AND NOT EXISTS (SELECT FROM orchestration.tasks WHERE task_id = $2 AND (project_id = $1 OR project_id IS NULL))
               AND NOT EXISTS (SELECT FROM observability.quota_observations WHERE observation_id = ANY($3))
               AND NOT EXISTS (SELECT FROM orchestration.execution_attempts WHERE attempt_id = ANY($4))
            """, connection);
        query.Parameters.AddWithValue(NpgsqlDbType.Text, fixture.Project);
        query.Parameters.AddWithValue(NpgsqlDbType.Text, fixture.TaskId);
        query.Parameters.AddWithValue(NpgsqlDbType.Array | NpgsqlDbType.Uuid, fixture.QuotaIds);
        query.Parameters.AddWithValue(NpgsqlDbType.Array | NpgsqlDbType.Uuid,
            new[] { fixture.Id("attempt"), fixture.Id("second-attempt"), fixture.Id("rollback-attempt") });
        Check(await query.ExecuteScalarAsync(token) is true);
    }

    private static async Task InsertSequenceLimitAsync(PostgreSqlConnectionSource source, Guid id, CancellationToken token)
    {
        await using var connection = await source.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        using var command = new NpgsqlCommand("""
            INSERT INTO observability.execution_stages
                (execution_id, sequence, transition, stage, outcome, recorded_at)
            VALUES ($1, 9223372036854775807, 1, 0, 0, now())
            """, connection, transaction);
        command.Parameters.AddWithValue(NpgsqlDbType.Uuid, id);
        Check(await command.ExecuteNonQueryAsync(token) == 1);
        await CommitFixtureAsync(transaction, nameof(InsertSequenceLimitAsync), token);
    }

    private static async Task CommitFixtureAsync(NpgsqlTransaction transaction, string operation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            await transaction.CommitAsync(token);
        }
        catch (Exception error)
        {
            throw new PostgreSqlPersistenceException(operation, error, commitMayHaveSucceeded: true);
        }
    }

    private static async Task CheckRollbackAsync(PostgreSqlConnectionSource source, Guid id, CancellationToken token)
    {
        await using var connection = await source.OpenConnectionAsync(token);
        using var command = new NpgsqlCommand("""
            SELECT NOT EXISTS (SELECT FROM observability.execution_completions WHERE execution_id = $1)
               AND NOT EXISTS (SELECT FROM accounting.execution_consumption WHERE execution_id = $1)
               AND (SELECT count(*) = 1 FROM observability.execution_stages WHERE execution_id = $1)
            """, connection);
        command.Parameters.AddWithValue(NpgsqlDbType.Uuid, id);
        Check(await command.ExecuteScalarAsync(token) is true);
    }

    private static async Task CleanupAsync(PostgreSqlConnectionSource source, Fixture fixture, CancellationToken token)
    {
        await using var connection = await source.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        using (var guard = new NpgsqlCommand("""
            SELECT current_database() = 'engineering_orchestrator_test'
                AND session_user = 'orchestrator_test_migrator' AND current_user = session_user
            """, connection, transaction))
            Check(await guard.ExecuteScalarAsync(token) is true);
        using (var role = new NpgsqlCommand("SET LOCAL ROLE orchestrator_test_owner", connection, transaction))
            await role.ExecuteNonQueryAsync(token);

        using (var quota = new NpgsqlCommand("""
            DELETE FROM observability.quota_observations WHERE observation_id = ANY($1) AND provider_id IN ($2, $3)
            """, connection, transaction))
        {
            quota.Parameters.AddWithValue(NpgsqlDbType.Array | NpgsqlDbType.Uuid, fixture.QuotaIds);
            quota.Parameters.AddWithValue(NpgsqlDbType.Text, fixture.Provider);
            quota.Parameters.AddWithValue(NpgsqlDbType.Text, fixture.UnmatchedProvider);
            await quota.ExecuteNonQueryAsync(token);
        }

        foreach (var sql in new[]
        {
            "DELETE FROM observability.execution_stages WHERE execution_id = ANY($1)",
            "DELETE FROM observability.execution_completions WHERE execution_id = ANY($1)",
            "DELETE FROM accounting.execution_consumption WHERE execution_id = ANY($1)",
            "DELETE FROM orchestration.execution_attempts WHERE execution_id = ANY($1)",
            "DELETE FROM orchestration.executions WHERE execution_id = ANY($1)"
        })
        {
            using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue(NpgsqlDbType.Array | NpgsqlDbType.Uuid, fixture.ExecutionIds);
            await command.ExecuteNonQueryAsync(token);
        }

        using (var tasks = new NpgsqlCommand("""
            DELETE FROM orchestration.tasks WHERE task_id = $1 AND (project_id = $2 OR project_id IS NULL)
            """, connection, transaction))
        {
            tasks.Parameters.AddWithValue(NpgsqlDbType.Text, fixture.TaskId);
            tasks.Parameters.AddWithValue(NpgsqlDbType.Text, fixture.Project);
            await tasks.ExecuteNonQueryAsync(token);
        }

        using (var project = new NpgsqlCommand("""
            DELETE FROM orchestration.projects WHERE project_id = $1
            """, connection, transaction))
        {
            project.Parameters.AddWithValue(NpgsqlDbType.Text, fixture.Project);
            await project.ExecuteNonQueryAsync(token);
        }
        await CommitFixtureAsync(transaction, nameof(CleanupAsync), token);
    }
}
