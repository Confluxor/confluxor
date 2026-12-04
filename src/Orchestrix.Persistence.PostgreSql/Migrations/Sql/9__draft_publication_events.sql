CREATE TABLE orchestration.draft_publication_events (
    digest text NOT NULL REFERENCES orchestration.draft_publication_intents ON DELETE RESTRICT,
    has_receipt boolean NOT NULL,
    payload jsonb NOT NULL CHECK (jsonb_typeof(payload) = 'object'),
    PRIMARY KEY (digest, has_receipt)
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
    REVOKE ALL ON orchestration.draft_publication_events FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid = 'orchestration.draft_publication_events'::regclass AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected draft publication table defaults'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.draft_publication_events TO %I', runtime_role);
END;
$privileges$;
