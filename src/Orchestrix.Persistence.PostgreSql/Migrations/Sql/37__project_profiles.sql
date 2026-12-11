ALTER TABLE orchestration.engineering_project_membership_events
    ADD COLUMN actor_id uuid,
    ADD COLUMN operation_id uuid,
    ADD CONSTRAINT engineering_project_membership_command_check CHECK ((actor_id IS NULL) = (operation_id IS NULL)),
    ADD UNIQUE (workspace_id, project_id, actor_id, operation_id);

CREATE TABLE orchestration.engineering_code_profiles (
    workspace_id uuid NOT NULL,
    project_id uuid NOT NULL,
    profile_id uuid NOT NULL,
    revision bigint NOT NULL CHECK (revision > 0),
    actor_id uuid NOT NULL,
    operation_id uuid NOT NULL,
    display_name text COLLATE "C" NOT NULL CHECK (length(display_name) BETWEEN 1 AND 120 AND btrim(display_name) = display_name),
    policy_id uuid NOT NULL,
    policy_digest text COLLATE "C" NOT NULL CHECK (policy_digest ~ '^[a-f0-9]{64}$'),
    PRIMARY KEY (workspace_id, project_id, profile_id, revision),
    UNIQUE (workspace_id, project_id, actor_id, operation_id),
    FOREIGN KEY (workspace_id, project_id)
        REFERENCES orchestration.engineering_projects (workspace_id, project_id) ON DELETE RESTRICT
);

DO $privileges$
DECLARE
    runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON TABLE orchestration.engineering_code_profiles FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid = 'orchestration.engineering_code_profiles'::regclass AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected engineering code profile privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON TABLE orchestration.engineering_code_profiles TO %I', runtime_role);
    EXECUTE format('GRANT INSERT ON TABLE orchestration.engineering_project_membership_events TO %I', runtime_role);
END;
$privileges$;
