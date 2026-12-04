CREATE TABLE observability.reporting_events (
    workspace_id uuid NOT NULL,
    event_id uuid NOT NULL,
    kind smallint NOT NULL CHECK (kind BETWEEN 0 AND 3),
    logical_id uuid NOT NULL,
    revision bigint NOT NULL CHECK (revision > 0),
    recorded_at timestamptz NOT NULL,
    payload jsonb NOT NULL CHECK (jsonb_typeof(payload) = 'object'),
    PRIMARY KEY (workspace_id, event_id),
    UNIQUE (workspace_id, kind, logical_id, revision)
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
    REVOKE ALL ON observability.reporting_events FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid = 'observability.reporting_events'::regclass AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected reporting table defaults'; END IF;
    EXECUTE format('GRANT SELECT, INSERT, DELETE ON observability.reporting_events TO %I', runtime_role);
END;
$privileges$;
