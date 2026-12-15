ALTER TABLE orchestration.workspace_provider_policy_events
    ADD COLUMN subscription_input_limits jsonb,
    ADD COLUMN inherits_provider_eligibility boolean;

CREATE TABLE orchestration.subscription_input_ceiling_events (
    deployment_id uuid NOT NULL,
    revision bigint NOT NULL CHECK (revision > 0),
    operation_id uuid NOT NULL,
    actor_id uuid NOT NULL,
    provider_ref text NOT NULL CHECK (provider_ref COLLATE "C" ~ '^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$'),
    maximum_words integer NOT NULL CHECK (maximum_words BETWEEN 1 AND 65536),
    maximum_serialized_bytes integer NOT NULL CHECK (maximum_serialized_bytes BETWEEN 1 AND 65536),
    recorded_at timestamptz NOT NULL,
    PRIMARY KEY (deployment_id, revision),
    UNIQUE (deployment_id, operation_id)
);

DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.subscription_input_ceiling_events FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid='orchestration.subscription_input_ceiling_events'::regclass AND a.grantee<>c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected subscription input ceiling privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.subscription_input_ceiling_events TO %I', runtime_role);
END;
$privileges$;
