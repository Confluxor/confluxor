CREATE TABLE accounting.funding_allocation_events (
    pool_id uuid NOT NULL REFERENCES accounting.capacity_accounts(account_id) ON DELETE RESTRICT,
    version bigint NOT NULL CHECK (version > 0),
    operation_id uuid NOT NULL UNIQUE,
    deployment_id uuid NOT NULL,
    receipt jsonb NOT NULL CHECK (jsonb_typeof(receipt) = 'object'),
    PRIMARY KEY (pool_id,version)
);

CREATE TABLE accounting.funding_allocation_positions (
    account_id uuid NOT NULL REFERENCES accounting.capacity_accounts(account_id) ON DELETE RESTRICT,
    pool_id uuid NOT NULL,
    version bigint NOT NULL CHECK (version > 0),
    workspace_id uuid NOT NULL,
    ceiling numeric NOT NULL CHECK (ceiling >= 0 AND ceiling < 'Infinity'::numeric AND scale(ceiling) <= 6),
    PRIMARY KEY (account_id,version),
    UNIQUE (pool_id,version,workspace_id),
    FOREIGN KEY (pool_id,version) REFERENCES accounting.funding_allocation_events(pool_id,version) ON DELETE RESTRICT
);

CREATE INDEX funding_allocation_positions_pool ON accounting.funding_allocation_positions(pool_id,account_id,version DESC);

DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON accounting.funding_allocation_events, accounting.funding_allocation_positions FROM PUBLIC;
    IF EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid IN ('accounting.funding_allocation_events'::regclass,'accounting.funding_allocation_positions'::regclass)
            AND a.grantee<>c.relowner)
    THEN RAISE EXCEPTION 'Unexpected funding allocation privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON accounting.funding_allocation_events, accounting.funding_allocation_positions TO %I', runtime_role);
END;
$privileges$;
