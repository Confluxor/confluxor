ALTER TABLE accounting.capacity_accounts
    DROP CONSTRAINT capacity_accounts_resource_kind_check,
    ADD CONSTRAINT capacity_accounts_resource_kind_check CHECK (resource_kind BETWEEN 0 AND 11);

CREATE TABLE accounting.member_credit_events (
    event_order bigint PRIMARY KEY CHECK (event_order > 0),
    payload jsonb NOT NULL CHECK (jsonb_typeof(payload) = 'object')
);

DO $privileges$
DECLARE
    runtime_role name;
BEGIN
    CASE current_database()
        WHEN 'engineering_orchestrator' THEN
            runtime_role := 'orchestrator_app';
            IF current_user <> 'orchestrator_owner' THEN RAISE EXCEPTION 'Unexpected migration owner'; END IF;
        WHEN 'engineering_orchestrator_test' THEN
            runtime_role := 'orchestrator_test';
            IF current_user <> 'orchestrator_test_owner' THEN RAISE EXCEPTION 'Unexpected migration owner'; END IF;
        ELSE RAISE EXCEPTION 'Unsupported application database';
    END CASE;
    REVOKE ALL ON accounting.member_credit_events FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid = 'accounting.member_credit_events'::regclass AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected member credit table defaults'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON accounting.member_credit_events TO %I', runtime_role);
END;
$privileges$;
