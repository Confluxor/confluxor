CREATE TABLE orchestration.team_workspace_creation (
    deployment_id uuid NOT NULL,
    actor_id uuid NOT NULL,
    operation_id uuid NOT NULL,
    workspace_id uuid NOT NULL,
    command_digest text NOT NULL CHECK (command_digest ~ '^[a-f0-9]{64}$'),
    PRIMARY KEY (deployment_id, actor_id, operation_id),
    UNIQUE (workspace_id)
);

DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.team_workspace_creation FROM PUBLIC;
    IF EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
               WHERE c.oid='orchestration.team_workspace_creation'::regclass AND a.grantee<>c.relowner)
    THEN RAISE EXCEPTION 'Unexpected team workspace creation privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.team_workspace_creation TO %I',runtime_role);
END;
$privileges$;
