CREATE TABLE orchestration.engineering_generation (
    deployment_id uuid NOT NULL,
    version bigint NOT NULL CHECK (version > 0),
    operation_id uuid NOT NULL,
    actor_id uuid NOT NULL,
    action smallint NOT NULL CHECK (action BETWEEN 1 AND 3),
    source_version bigint NOT NULL CHECK (source_version >= 0 AND source_version < version),
    inventory_revision text NOT NULL CHECK (inventory_revision ~ '^[a-f0-9]{64}$'),
    generation_id uuid NOT NULL,
    generation_revision text NOT NULL CHECK (generation_revision ~ '^[a-f0-9]{64}$'),
    PRIMARY KEY (deployment_id,version),
    UNIQUE (deployment_id,operation_id)
);

CREATE INDEX engineering_generation_selected ON orchestration.engineering_generation
    (deployment_id,version DESC) WHERE action IN (2,3);

DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.engineering_generation FROM PUBLIC;
    IF EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid='orchestration.engineering_generation'::regclass AND a.grantee<>c.relowner)
    THEN RAISE EXCEPTION 'Unexpected engineering generation privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.engineering_generation TO %I', runtime_role);
END;
$privileges$;
