CREATE TABLE orchestration.workspace_provider_policy_events (
    workspace_id uuid NOT NULL,
    revision bigint NOT NULL CHECK (revision > 0),
    operation_id uuid NOT NULL,
    actor_id uuid NOT NULL,
    deployment_id uuid NOT NULL,
    grant_revision text NOT NULL CHECK (grant_revision ~ '^[a-f0-9]{64}$'),
    installation_revision text NOT NULL CHECK (installation_revision ~ '^[a-f0-9]{64}$'),
    allowed_providers text[] NOT NULL CHECK (cardinality(allowed_providers) <= 64),
    recorded_at timestamptz NOT NULL,
    PRIMARY KEY (workspace_id, revision),
    UNIQUE (workspace_id, operation_id)
);

DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.workspace_provider_policy_events FROM PUBLIC;
    IF EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
               WHERE c.oid='orchestration.workspace_provider_policy_events'::regclass AND a.grantee<>c.relowner)
    THEN RAISE EXCEPTION 'Unexpected workspace provider policy privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.workspace_provider_policy_events TO %I',runtime_role);
END;
$privileges$;
