namespace Orchestrix.Persistence.PostgreSql.Migrations;

internal static class MigrationHistorySql
{
    private const string LegacyMarker = "engineering-orchestrator:migration-metadata:v1";
    private const string LegacyTableMarker = "engineering-orchestrator:schema-migrations:v1";
    internal const string PortableMarker = "orchestrix:portable-v1:migration-metadata";
    internal const string PortableTableMarker = "orchestrix:portable-v1:schema-migrations";
    internal const string Bootstrap = BootstrapSchema + LegacyMarker + BootstrapTable + LegacyTableMarker + "';";
    internal const string PortableBootstrap = BootstrapSchema + PortableMarker + BootstrapTable + PortableTableMarker + "';";
    private const string BootstrapSchema = """
        CREATE SCHEMA metadata;
        REVOKE ALL ON SCHEMA metadata FROM PUBLIC;
        COMMENT ON SCHEMA metadata IS '
        """;
    private const string BootstrapTable = """
        ';

        CREATE TABLE metadata.schema_migrations (
            migration_id bigint NOT NULL,
            name text COLLATE "C" NOT NULL,
            checksum text COLLATE "C" NOT NULL,
            applied_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            execution_duration_ms bigint NOT NULL,
            CONSTRAINT schema_migrations_pkey PRIMARY KEY (migration_id),
            CONSTRAINT schema_migrations_id CHECK (migration_id > 0),
            CONSTRAINT schema_migrations_name CHECK (name ~ '^[a-z][a-z0-9_]{0,62}$'),
            CONSTRAINT schema_migrations_checksum CHECK (checksum ~ '^[0-9a-f]{64}$'),
            CONSTRAINT schema_migrations_applied_at CHECK (isfinite(applied_at)),
            CONSTRAINT schema_migrations_duration CHECK (execution_duration_ms >= 0)
        );
        REVOKE ALL ON TABLE metadata.schema_migrations FROM PUBLIC;
        COMMENT ON TABLE metadata.schema_migrations IS '
        """;

    // No row means the schema is absent. A schema with any incompatible signature is unexpected.
    // Deparse is evaluated with the fixed pg_catalog search path and PostgreSQL 17 definitions.
    internal static string Inspect { get; } = Inspection(LegacyMarker, LegacyTableMarker);
    internal static string PortableInspect { get; } = Inspection(PortableMarker, PortableTableMarker);

    // Only the fixed lineage literals above are used to construct these statements.
    private static string Inspection(string schemaMarker, string tableMarker) => $$"""
        SELECT COALESCE(
            n.nspowner = current_user::regrole
            AND obj_description(n.oid, 'pg_namespace') = '{{schemaMarker}}'
            AND NOT EXISTS (
                SELECT FROM aclexplode(COALESCE(n.nspacl, acldefault('n', n.nspowner))) AS acl
                WHERE acl.grantee <> n.nspowner
            )
            AND c.relowner = n.nspowner
            AND c.relkind = 'r' AND c.relpersistence = 'p' AND NOT c.relispartition
            AND NOT c.relrowsecurity AND NOT c.relforcerowsecurity
            AND obj_description(c.oid, 'pg_class') = '{{tableMarker}}'
            AND runtime.oid IS NOT NULL
            AND NOT runtime.rolsuper
            AND NOT pg_has_role(runtime.oid, n.nspowner, 'MEMBER')
            AND NOT pg_has_role(runtime.oid, session_user::regrole, 'MEMBER')
            AND NOT has_schema_privilege(runtime.oid, n.oid, 'USAGE, CREATE')
            AND NOT EXISTS (
                SELECT FROM aclexplode(COALESCE(c.relacl, acldefault('r', c.relowner))) AS acl
                WHERE acl.grantee <> c.relowner
            )
            AND NOT has_table_privilege(runtime.oid, c.oid, 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER, MAINTAIN')
            AND NOT has_any_column_privilege(runtime.oid, c.oid, 'SELECT, INSERT, UPDATE, REFERENCES')
            AND has_table_privilege(c.oid, 'SELECT')
            AND has_table_privilege(c.oid, 'INSERT')
            AND NOT EXISTS (SELECT FROM pg_inherits WHERE inhrelid = c.oid OR inhparent = c.oid)
            AND NOT EXISTS (SELECT FROM pg_trigger WHERE tgrelid = c.oid)
            AND NOT EXISTS (SELECT FROM pg_rewrite WHERE ev_class = c.oid)
            AND NOT EXISTS (SELECT FROM pg_policy WHERE polrelid = c.oid)
            AND (SELECT count(*) FROM pg_attribute WHERE attrelid = c.oid AND attnum > 0) = 5
            AND NOT EXISTS (
                SELECT FROM (VALUES
                    (1, 'migration_id', 'bigint'::regtype, 0::oid, NULL),
                    (2, 'name', 'text'::regtype, '"C"'::regcollation::oid, NULL),
                    (3, 'checksum', 'text'::regtype, '"C"'::regcollation::oid, NULL),
                    (4, 'applied_at', 'timestamptz'::regtype, 0::oid, 'clock_timestamp()'),
                    (5, 'execution_duration_ms', 'bigint'::regtype, 0::oid, NULL)
                ) AS expected(num, name, type, collation_oid, default_expr)
                LEFT JOIN pg_attribute AS a ON a.attrelid = c.oid AND a.attnum = expected.num
                LEFT JOIN pg_attrdef AS d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
                WHERE a.attnum IS NULL OR a.attname <> expected.name OR a.atttypid <> expected.type
                   OR a.attcollation <> expected.collation_oid OR a.atttypmod <> -1
                   OR NOT a.attnotnull OR a.attisdropped OR a.atthasmissing
                   OR a.attidentity <> '' OR a.attgenerated <> '' OR a.attacl IS NOT NULL
                   OR pg_get_expr(d.adbin, d.adrelid) IS DISTINCT FROM expected.default_expr
            )
            AND (SELECT count(*) FROM pg_constraint WHERE conrelid = c.oid) = 6
            AND (SELECT count(*) FROM pg_index WHERE indrelid = c.oid) = 1
            AND EXISTS (
                SELECT FROM pg_index WHERE indrelid = c.oid AND indisprimary AND indisvalid AND indisready AND indislive
            )
            AND NOT EXISTS (
                SELECT FROM (VALUES
                    ('schema_migrations_pkey', 'PRIMARY KEY (migration_id)'),
                    ('schema_migrations_id', 'CHECK (migration_id > 0)'),
                    ('schema_migrations_name', 'CHECK (name ~ ''^[a-z][a-z0-9_]{0,62}$''::text)'),
                    ('schema_migrations_checksum', 'CHECK (checksum ~ ''^[0-9a-f]{64}$''::text)'),
                    ('schema_migrations_applied_at', 'CHECK (isfinite(applied_at))'),
                    ('schema_migrations_duration', 'CHECK (execution_duration_ms >= 0)')
                ) AS expected(name, definition)
                LEFT JOIN pg_constraint AS check_constraint
                    ON check_constraint.conrelid = c.oid AND check_constraint.conname = expected.name
                WHERE check_constraint.oid IS NULL OR NOT check_constraint.convalidated
                   OR NOT check_constraint.conislocal OR check_constraint.coninhcount <> 0
                   OR pg_get_constraintdef(check_constraint.oid, true) <> expected.definition
            ), false)
        FROM pg_namespace AS n
        LEFT JOIN pg_class AS c ON c.relnamespace = n.oid AND c.relname = 'schema_migrations'
        LEFT JOIN pg_roles AS runtime ON runtime.rolname::text = $1
        WHERE n.nspname = 'metadata'
        """;
}
