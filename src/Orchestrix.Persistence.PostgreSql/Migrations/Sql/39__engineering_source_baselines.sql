CREATE TABLE orchestration.engineering_source_baselines (
    workspace_id uuid NOT NULL,
    run_id uuid PRIMARY KEY,
    repository_id uuid NOT NULL,
    source_policy text COLLATE "C" NOT NULL CHECK (source_policy ~ '^[a-f0-9]{64}$'),
    artifact_digest text COLLATE "C" NOT NULL CHECK (artifact_digest ~ '^[a-f0-9]{64}$'),
    FOREIGN KEY (run_id) REFERENCES orchestration.engineering_run_intents (run_id) ON DELETE RESTRICT
);

DO $privileges$
DECLARE
    runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON TABLE orchestration.engineering_source_baselines FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid = 'orchestration.engineering_source_baselines'::regclass AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected engineering source baseline privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON TABLE orchestration.engineering_source_baselines TO %I', runtime_role);
END;
$privileges$;
