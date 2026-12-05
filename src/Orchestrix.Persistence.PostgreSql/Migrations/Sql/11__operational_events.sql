-- V04 insert-only transition evidence. All writers hold the stream row until commit.
CREATE TABLE observability.operational_streams (
    workspace_id uuid PRIMARY KEY,
    last_sequence bigint NOT NULL CHECK (last_sequence > 0)
);

CREATE TABLE observability.operational_events (
    workspace_id uuid NOT NULL REFERENCES observability.operational_streams,
    sequence bigint NOT NULL CHECK (sequence > 0),
    schema_version smallint NOT NULL CHECK (schema_version = 1),
    kind text NOT NULL CHECK (kind IN ('job', 'clarification', 'dispatch-input', 'reservation', 'settlement',
        'membership', 'member-credit', 'verification', 'control-profile', 'source-authority', 'draft-approval', 'draft-publication', 'capacity')),
    task_id uuid,
    run_id uuid,
    job_id uuid,
    lease_epoch bigint CHECK (lease_epoch > 0),
    dispatch_id uuid,
    source_id uuid,
    source_version bigint CHECK (source_version >= 0),
    state integer,
    reason integer,
    observed_at timestamptz NOT NULL CHECK (isfinite(observed_at)),
    persisted_at timestamptz NOT NULL DEFAULT clock_timestamp() CHECK (isfinite(persisted_at)),
    trace_id text CHECK (trace_id ~ '^[0-9a-f]{32}$'),
    span_id text CHECK (span_id ~ '^[0-9a-f]{16}$'),
    reserved numeric CHECK (reserved >= 0 AND reserved < 'Infinity'::numeric),
    held numeric CHECK (held >= 0 AND held <= reserved),
    actual numeric CHECK (actual >= 0 AND actual < 'Infinity'::numeric),
    CHECK ((kind = 'reservation') = (reserved IS NOT NULL)),
    CHECK ((kind = 'reservation') = (held IS NOT NULL)),
    CHECK (actual IS NULL OR kind = 'reservation'),
    CHECK (kind <> 'control-profile' OR
        (workspace_id = '00000000-0000-0000-0000-000000000000' AND source_id IS NOT NULL AND
         state IS NOT NULL AND state BETWEEN 0 AND 7 AND reason IS NOT NULL AND reason BETWEEN 0 AND 128)),
    CHECK ((trace_id IS NULL) = (span_id IS NULL)),
    PRIMARY KEY (workspace_id, sequence)
);
CREATE UNIQUE INDEX operational_events_control_profile ON observability.operational_events(source_id)
    WHERE kind='control-profile';
CREATE INDEX operational_events_task ON observability.operational_events(workspace_id, task_id, sequence);
CREATE INDEX operational_events_run ON observability.operational_events(workspace_id, task_id, run_id, sequence);
CREATE INDEX operational_events_expiry ON observability.operational_events(persisted_at, workspace_id, sequence);

CREATE TABLE observability.operational_consumers (
    workspace_id uuid NOT NULL,
    destination_id uuid NOT NULL,
    cursor_value bigint NOT NULL DEFAULT 0 CHECK (cursor_value >= 0),
    offered_through bigint NOT NULL DEFAULT 0 CHECK (offered_through >= cursor_value),
    expired bigint NOT NULL DEFAULT 0 CHECK (expired >= 0),
    PRIMARY KEY (workspace_id, destination_id)
);

DO $privileges$
DECLARE
    object_name regclass;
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
    FOREACH object_name IN ARRAY ARRAY[
        'observability.operational_events'::regclass, 'observability.operational_streams'::regclass,
        'observability.operational_consumers'::regclass
    ] LOOP
        EXECUTE format('REVOKE ALL ON TABLE %s FROM PUBLIC', object_name);
        IF EXISTS (
            SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.oid = object_name AND a.grantee <> c.relowner
        ) THEN RAISE EXCEPTION 'Unexpected operational table defaults'; END IF;
        EXECUTE format('GRANT SELECT, INSERT ON TABLE %s TO %I', object_name, runtime_role);
    END LOOP;
    EXECUTE format('GRANT UPDATE (last_sequence) ON observability.operational_streams TO %I', runtime_role);
    EXECUTE format('GRANT UPDATE (cursor_value, offered_through, expired) ON observability.operational_consumers TO %I', runtime_role);
    EXECUTE format('GRANT DELETE ON observability.operational_events TO %I', runtime_role);
END;
$privileges$;
