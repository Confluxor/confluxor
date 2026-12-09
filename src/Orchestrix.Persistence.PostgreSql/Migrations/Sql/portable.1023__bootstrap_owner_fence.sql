CREATE TABLE orchestration.bootstrap_owner_fence (
    revision bigint PRIMARY KEY CHECK (revision > 0),
    owner_id uuid NOT NULL,
    receipt_id uuid NOT NULL UNIQUE,
    previous_receipt uuid REFERENCES orchestration.bootstrap_owner_fence(receipt_id),
    declaration_sha256 text NOT NULL CHECK (declaration_sha256 ~ '^[a-f0-9]{64}$'),
    operator_sha256 text NOT NULL CHECK (operator_sha256 ~ '^[a-f0-9]{64}$'),
    CHECK ((revision=1) = (previous_receipt IS NULL))
);
DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.bootstrap_owner_fence FROM PUBLIC;
    IF EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid='orchestration.bootstrap_owner_fence'::regclass AND a.grantee<>c.relowner)
    THEN RAISE EXCEPTION 'Unexpected bootstrap owner fence defaults'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.bootstrap_owner_fence TO %I', runtime_role);
END;
$privileges$;
