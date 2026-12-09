CREATE TABLE orchestration.workspace_provider_read_delegations (
    deployment_id uuid NOT NULL,
    workspace_id uuid NOT NULL,
    principal_id uuid NOT NULL,
    actor_id uuid NOT NULL,
    revision bigint NOT NULL CHECK (revision > 0),
    operation_id uuid NOT NULL,
    activation_id uuid NOT NULL,
    issuer_revision bigint NOT NULL CHECK (issuer_revision > 0),
    recipient_revision bigint NOT NULL CHECK (recipient_revision > 0),
    active boolean NOT NULL,
    expires_at timestamptz,
    command_digest text NOT NULL CHECK (command_digest ~ '^[a-f0-9]{64}$'),
    PRIMARY KEY (workspace_id, principal_id, revision),
    UNIQUE (workspace_id, operation_id),
    CHECK (active OR expires_at IS NULL)
);

DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.workspace_provider_read_delegations FROM PUBLIC;
    IF EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
               WHERE c.oid='orchestration.workspace_provider_read_delegations'::regclass AND a.grantee<>c.relowner)
    THEN RAISE EXCEPTION 'Unexpected workspace provider delegation privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.workspace_provider_read_delegations TO %I',runtime_role);
END;
$privileges$;
