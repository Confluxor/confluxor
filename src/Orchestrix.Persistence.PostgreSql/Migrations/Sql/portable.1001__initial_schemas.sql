DO $migration$
DECLARE
    runtime_role name := pg_catalog.current_setting('orchestrix.runtime_role');
BEGIN
    CREATE SCHEMA orchestration;
    CREATE SCHEMA accounting;
    CREATE SCHEMA observability;

    REVOKE ALL ON SCHEMA orchestration, accounting, observability FROM PUBLIC;
    EXECUTE pg_catalog.format(
        'GRANT USAGE ON SCHEMA orchestration, accounting, observability TO %I', runtime_role);

    ALTER DEFAULT PRIVILEGES REVOKE EXECUTE ON ROUTINES FROM PUBLIC;
    ALTER DEFAULT PRIVILEGES REVOKE USAGE ON TYPES FROM PUBLIC;
END;
$migration$;
