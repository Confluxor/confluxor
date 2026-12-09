CREATE TABLE accounting.global_funding_ceilings (
    account_id uuid NOT NULL REFERENCES accounting.capacity_accounts(account_id),
    version bigint NOT NULL CHECK (version > 0),
    deployment_id uuid NOT NULL,
    actor_id uuid NOT NULL,
    operation_id uuid NOT NULL UNIQUE,
    ceiling numeric NOT NULL CHECK (ceiling >= 0 AND ceiling < 'Infinity'::numeric AND scale(ceiling) <= 6),
    PRIMARY KEY (account_id, version)
);
DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON accounting.global_funding_ceilings FROM PUBLIC;
    IF EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
               WHERE c.oid='accounting.global_funding_ceilings'::regclass AND a.grantee<>c.relowner)
    THEN RAISE EXCEPTION 'Unexpected global funding ceiling privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON accounting.global_funding_ceilings TO %I', runtime_role);
END;
$privileges$;
