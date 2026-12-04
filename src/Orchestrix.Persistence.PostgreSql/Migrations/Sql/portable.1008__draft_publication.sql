CREATE TABLE orchestration.draft_publication_intents (
    digest text PRIMARY KEY CHECK (digest ~ '^[0-9A-F]{64}$'),
    job_id uuid NOT NULL REFERENCES orchestration.scheduled_jobs ON DELETE RESTRICT,
    payload jsonb NOT NULL CHECK (jsonb_typeof(payload) = 'object')
);

DO $privileges$
DECLARE
    runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.draft_publication_intents FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid = 'orchestration.draft_publication_intents'::regclass AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected draft publication table defaults'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.draft_publication_intents TO %I', runtime_role);
END;
$privileges$;
