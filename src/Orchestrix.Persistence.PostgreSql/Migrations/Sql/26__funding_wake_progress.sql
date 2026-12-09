CREATE TABLE accounting.funding_wake_progress (
    sequence bigint PRIMARY KEY CHECK (sequence > 0),
    kind smallint NOT NULL CHECK (kind BETWEEN 0 AND 2),
    request_sequence bigint NOT NULL CHECK (request_sequence > 0 AND request_sequence <= sequence),
    operation_id uuid NOT NULL REFERENCES accounting.global_funding_ceilings(operation_id),
    after_id uuid NOT NULL,
    CHECK ((kind = 0) = (sequence = request_sequence))
);
CREATE INDEX funding_wake_requests ON accounting.funding_wake_progress(sequence) WHERE kind=0;
CREATE INDEX funding_wake_cursor ON accounting.funding_wake_progress(sequence DESC) WHERE kind IN (1,2);
CREATE INDEX funding_waiters_by_id ON orchestration.scheduled_jobs(funding,job_id) WHERE state=1 AND reason=4;

DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON accounting.funding_wake_progress FROM PUBLIC;
    IF EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
               WHERE c.oid='accounting.funding_wake_progress'::regclass AND a.grantee<>c.relowner)
    THEN RAISE EXCEPTION 'Unexpected financial wake progress privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON accounting.funding_wake_progress TO %I', runtime_role);
END;
$privileges$;
