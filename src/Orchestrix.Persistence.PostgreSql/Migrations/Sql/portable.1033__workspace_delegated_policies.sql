CREATE TABLE orchestration.workspace_routing_policy_limits (
    workspace_id uuid NOT NULL,
    revision bigint NOT NULL,
    model_refs text[] NOT NULL CHECK (cardinality(model_refs) <= 64),
    maximum_fallbacks integer NOT NULL CHECK (maximum_fallbacks IN (0,1)),
    explicit_limit boolean NOT NULL,
    funding_classes text[] NOT NULL CHECK (cardinality(funding_classes) <= 4),
    PRIMARY KEY (workspace_id, revision),
    FOREIGN KEY (workspace_id, revision) REFERENCES orchestration.workspace_provider_policy_events(workspace_id, revision)
);

CREATE TABLE orchestration.workspace_governance_delegations (
    deployment_id uuid NOT NULL,
    workspace_id uuid NOT NULL,
    principal_id uuid NOT NULL,
    rule_id uuid NOT NULL,
    policy_version integer NOT NULL CHECK (policy_version BETWEEN 1 AND 1024),
    policy_digest text NOT NULL CHECK (policy_digest ~ '^[a-f0-9]{64}$'),
    actor_id uuid NOT NULL,
    revision bigint NOT NULL CHECK (revision > 0),
    operation_id uuid NOT NULL,
    activation_id uuid NOT NULL,
    issuer_revision bigint NOT NULL CHECK (issuer_revision > 0),
    recipient_revision bigint NOT NULL CHECK (recipient_revision > 0),
    active boolean NOT NULL,
    expires_at timestamptz,
    command_digest text NOT NULL CHECK (command_digest ~ '^[a-f0-9]{64}$'),
    PRIMARY KEY (workspace_id, principal_id, rule_id, revision),
    UNIQUE (workspace_id, operation_id),
    CHECK (active = (expires_at IS NOT NULL))
);

DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
DECLARE item text;
BEGIN
    FOREACH item IN ARRAY ARRAY['workspace_routing_policy_limits','workspace_governance_delegations'] LOOP
        EXECUTE format('REVOKE ALL ON orchestration.%I FROM PUBLIC',item);
        IF EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                   WHERE c.oid=to_regclass('orchestration.' || item) AND a.grantee<>c.relowner)
        THEN RAISE EXCEPTION 'Unexpected delegated workspace policy privileges'; END IF;
        EXECUTE format('GRANT SELECT, INSERT ON orchestration.%I TO %I',item,runtime_role);
    END LOOP;
END;
$privileges$;
