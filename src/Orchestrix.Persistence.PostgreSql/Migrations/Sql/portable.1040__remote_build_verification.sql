CREATE TABLE orchestration.remote_build_verification (
    run_id uuid PRIMARY KEY REFERENCES orchestration.engineering_run_intents (run_id) ON DELETE RESTRICT,
    dispatch_id uuid NOT NULL,
    next_attempt_at timestamptz NOT NULL DEFAULT transaction_timestamp(),
    verified boolean,
    candidate_reference text COLLATE "C",
    CHECK ((verified IS TRUE) = (candidate_reference IS NOT NULL)),
    CHECK (candidate_reference ~ '^t04-candidate:[0-9A-F]{64}$')
);

CREATE INDEX remote_build_verification_due ON orchestration.remote_build_verification (next_attempt_at, run_id)
    WHERE verified IS NULL;

INSERT INTO orchestration.remote_build_verification (run_id, dispatch_id)
SELECT j.job_id, j.dispatch_id
FROM orchestration.scheduled_jobs j
JOIN orchestration.engineering_run_intents i ON i.run_id=j.job_id
WHERE j.state=5 AND j.terminal_confirmed AND j.governed AND i.mode=1 AND i.source_kind='remote-git'
    AND EXISTS (SELECT FROM accounting.settlement_events s
        WHERE s.job_id=j.job_id AND s.terminal_confirmed
            AND s.evidence_reference='execution:' || replace(j.dispatch_id::text, '-', ''));

DO $privileges$
DECLARE
    runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON TABLE orchestration.remote_build_verification FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid = 'orchestration.remote_build_verification'::regclass AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected remote Build verification privileges'; END IF;
    EXECUTE format('GRANT SELECT ON TABLE orchestration.remote_build_verification TO %I', runtime_role);
    EXECUTE format('GRANT INSERT (run_id, dispatch_id) ON TABLE orchestration.remote_build_verification TO %I', runtime_role);
    EXECUTE format('GRANT UPDATE (next_attempt_at, verified, candidate_reference) ON TABLE orchestration.remote_build_verification TO %I', runtime_role);
END;
$privileges$;
