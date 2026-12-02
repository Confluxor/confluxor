DO $migration$
DECLARE
    database_name name := pg_catalog.current_database();
    expected_owner name;
    runtime_role name;
BEGIN
    CASE database_name
        WHEN 'engineering_orchestrator' THEN
            expected_owner := 'orchestrator_owner';
            runtime_role := 'orchestrator_app';
        WHEN 'engineering_orchestrator_test' THEN
            expected_owner := 'orchestrator_test_owner';
            runtime_role := 'orchestrator_test';
        ELSE
            RAISE EXCEPTION 'Unsupported application database';
    END CASE;

    IF current_user <> expected_owner OR NOT EXISTS (
        SELECT 1
        FROM pg_catalog.pg_database AS d
        JOIN pg_catalog.pg_roles AS owner_role ON owner_role.oid = d.datdba
        WHERE d.datname = database_name
          AND owner_role.rolname = expected_owner
          AND NOT owner_role.rolcanlogin
    ) THEN
        RAISE EXCEPTION 'Unexpected application database owner';
    END IF;

    CREATE SCHEMA orchestration;
    CREATE SCHEMA accounting;
    CREATE SCHEMA observability;

    REVOKE ALL ON SCHEMA orchestration, accounting, observability FROM PUBLIC;

    -- Reject custom schema defaults that would introduce an unreviewed grant.
    IF EXISTS (
        SELECT 1
        FROM pg_catalog.pg_namespace AS n
        CROSS JOIN LATERAL pg_catalog.aclexplode(n.nspacl) AS acl
        WHERE n.nspname IN ('orchestration', 'accounting', 'observability')
          AND acl.grantee <> n.nspowner
    ) THEN
        RAISE EXCEPTION 'Unexpected application schema privileges';
    END IF;

    EXECUTE pg_catalog.format(
        'GRANT USAGE ON SCHEMA orchestration, accounting, observability TO %I', runtime_role);

    -- Per-schema defaults cannot subtract PostgreSQL's database-wide PUBLIC defaults.
    ALTER DEFAULT PRIVILEGES REVOKE EXECUTE ON ROUTINES FROM PUBLIC;
    ALTER DEFAULT PRIVILEGES REVOKE USAGE ON TYPES FROM PUBLIC;
END;
$migration$;
