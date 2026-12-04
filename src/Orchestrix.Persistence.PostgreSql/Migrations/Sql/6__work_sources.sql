CREATE TABLE orchestration.work_sources (
    workspace_id uuid NOT NULL,
    connection_id uuid NOT NULL,
    container_id text NOT NULL CHECK (container_id <> ''),
    payload jsonb NOT NULL CHECK (jsonb_typeof(payload) = 'object'),
    PRIMARY KEY (workspace_id, connection_id, container_id)
);

DO $privileges$
DECLARE
    runtime_role name;
BEGIN
    CASE current_database()
        WHEN 'engineering_orchestrator' THEN
            runtime_role := 'orchestrator_app';
            IF current_user <> 'orchestrator_owner' THEN RAISE EXCEPTION 'Unexpected migration owner'; END IF;
        WHEN 'engineering_orchestrator_test' THEN
            runtime_role := 'orchestrator_test';
            IF current_user <> 'orchestrator_test_owner' THEN RAISE EXCEPTION 'Unexpected migration owner'; END IF;
        ELSE RAISE EXCEPTION 'Unsupported application database';
    END CASE;
    REVOKE ALL ON orchestration.work_sources FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid = 'orchestration.work_sources'::regclass AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected work source table defaults'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.work_sources TO %I', runtime_role);
    EXECUTE format('GRANT UPDATE (payload) ON orchestration.work_sources TO %I', runtime_role);
END;
$privileges$;
