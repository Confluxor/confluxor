CREATE TABLE orchestration.workspace_name_events (
    workspace_id uuid NOT NULL,
    revision bigint NOT NULL CHECK (revision > 0),
    deployment_id uuid NOT NULL,
    actor_id uuid NOT NULL,
    operation_id uuid NOT NULL,
    policy_digest text NOT NULL CHECK (policy_digest ~ '^[a-f0-9]{64}$'),
    display_name text NOT NULL CHECK (length(display_name) BETWEEN 1 AND 128 AND btrim(display_name)=display_name),
    PRIMARY KEY (workspace_id,revision),
    UNIQUE (workspace_id,operation_id)
);
DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.workspace_name_events FROM PUBLIC;
    IF EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
               WHERE c.oid='orchestration.workspace_name_events'::regclass AND a.grantee<>c.relowner)
    THEN RAISE EXCEPTION 'Unexpected workspace name privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.workspace_name_events TO %I',runtime_role);
END;
$privileges$;
