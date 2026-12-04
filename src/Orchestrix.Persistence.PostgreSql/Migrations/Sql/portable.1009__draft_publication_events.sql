CREATE TABLE orchestration.draft_publication_events (
    digest text NOT NULL REFERENCES orchestration.draft_publication_intents ON DELETE RESTRICT,
    has_receipt boolean NOT NULL,
    payload jsonb NOT NULL CHECK (jsonb_typeof(payload) = 'object'),
    PRIMARY KEY (digest, has_receipt)
);

DO $privileges$
DECLARE
    runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.draft_publication_events FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid = 'orchestration.draft_publication_events'::regclass AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected draft publication table defaults'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.draft_publication_events TO %I', runtime_role);
END;
$privileges$;
