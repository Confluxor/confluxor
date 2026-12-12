CREATE TABLE orchestration.engineering_run_intents (
    workspace_id uuid NOT NULL,
    principal_id uuid NOT NULL,
    operation_id uuid NOT NULL,
    project_id uuid NOT NULL,
    profile_id uuid NOT NULL,
    profile_revision bigint NOT NULL,
    task_id uuid NOT NULL,
    task_revision text COLLATE "C" NOT NULL CHECK (length(task_revision) BETWEEN 1 AND 256),
    run_id uuid NOT NULL UNIQUE,
    mode smallint NOT NULL CHECK (mode BETWEEN 0 AND 2),
    repository_id uuid NOT NULL,
    source_kind text COLLATE "C" NOT NULL CHECK (source_kind IN ('local-directory', 'local-git', 'remote-git')),
    source_policy text COLLATE "C" NOT NULL CHECK (source_policy ~ '^[a-f0-9]{64}$'),
    execution_policy text COLLATE "C" NOT NULL CHECK (execution_policy ~ '^[a-f0-9]{64}$'),
    request_digest text COLLATE "C" NOT NULL CHECK (request_digest ~ '^[a-f0-9]{64}$'),
    prompt text COLLATE "C" CHECK (octet_length(prompt) BETWEEN 1 AND 8192),
    created_at timestamp with time zone NOT NULL,
    PRIMARY KEY (workspace_id, principal_id, operation_id),
    FOREIGN KEY (workspace_id, project_id, profile_id, profile_revision)
        REFERENCES orchestration.engineering_code_profiles (workspace_id, project_id, profile_id, revision) ON DELETE RESTRICT
);

DO $privileges$
DECLARE
    runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON TABLE orchestration.engineering_run_intents FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid = 'orchestration.engineering_run_intents'::regclass AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected engineering run intent privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON TABLE orchestration.engineering_run_intents TO %I', runtime_role);
END;
$privileges$;
