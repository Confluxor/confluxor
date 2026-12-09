CREATE TABLE orchestration.installation_stop_policy (
    deployment_id uuid NOT NULL,
    version bigint NOT NULL CHECK (version > 0),
    operation_id uuid NOT NULL,
    actor_id uuid NOT NULL,
    action smallint NOT NULL CHECK (action BETWEEN 1 AND 3),
    source_version bigint NOT NULL CHECK (source_version >= 0 AND source_version < version),
    base_revision text NOT NULL CHECK (base_revision ~ '^[a-f0-9]{64}$'),
    admission_enabled boolean NOT NULL,
    dispatch_enabled boolean NOT NULL,
    publication_enabled boolean NOT NULL,
    disabled_providers text[] NOT NULL CHECK (cardinality(disabled_providers) <= 128),
    PRIMARY KEY (deployment_id,version),
    UNIQUE (deployment_id,operation_id)
);

CREATE INDEX installation_stop_policy_selected ON orchestration.installation_stop_policy
    (deployment_id,version DESC) WHERE action IN (2,3);

DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.installation_stop_policy FROM PUBLIC;
    IF EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid='orchestration.installation_stop_policy'::regclass AND a.grantee<>c.relowner)
    THEN RAISE EXCEPTION 'Unexpected installation stop policy privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.installation_stop_policy TO %I', runtime_role);
END;
$privileges$;
