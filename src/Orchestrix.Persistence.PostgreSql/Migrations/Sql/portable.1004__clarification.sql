ALTER TABLE orchestration.scheduled_jobs
    DROP CONSTRAINT scheduled_jobs_state_check,
    ADD CONSTRAINT scheduled_jobs_state_check CHECK (state BETWEEN 0 AND 8),
    ADD COLUMN governed boolean NOT NULL DEFAULT false,
    ADD CONSTRAINT scheduled_jobs_clarification_check CHECK (
        state <> 8 OR (governed AND lease_token IS NULL AND dispatch_id IS NULL AND eligible_at IS NULL)
    );

CREATE TABLE orchestration.clarification_events (
    event_id uuid PRIMARY KEY,
    job_id uuid NOT NULL REFERENCES orchestration.scheduled_jobs ON DELETE RESTRICT,
    job_version bigint NOT NULL CHECK (job_version > 0),
    event_kind smallint NOT NULL CHECK (event_kind BETWEEN 0 AND 7),
    payload jsonb NOT NULL CHECK (jsonb_typeof(payload) = 'object'),
    UNIQUE (job_id, job_version)
);

DO $privileges$
DECLARE
    runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.clarification_events FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid = 'orchestration.clarification_events'::regclass AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected clarification table defaults'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.clarification_events TO %I', runtime_role);
    EXECUTE format('GRANT SELECT (governed), INSERT (governed) ON orchestration.scheduled_jobs TO %I', runtime_role);
END;
$privileges$;
