CREATE TABLE orchestration.draft_publication_continuations (
    digest text NOT NULL REFERENCES orchestration.draft_publication_intents ON DELETE RESTRICT,
    stage smallint NOT NULL CHECK (stage BETWEEN 0 AND 3),
    PRIMARY KEY (digest, stage)
);

DO $privileges$
DECLARE
    runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.draft_publication_continuations FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid = 'orchestration.draft_publication_continuations'::regclass AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected draft continuation table defaults'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.draft_publication_continuations TO %I', runtime_role);
END;
$privileges$;
