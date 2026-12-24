-- Required checks that failed on a review-accepted candidate while the sealed policy still allowed a revision round.
-- The row is the durable reason the run entered that round. Its bounded report is evidence for the next author and
-- reviewers. Rows are append-only for the runtime.
CREATE TABLE orchestration.engineering_verification_failures (
    run_id uuid NOT NULL REFERENCES orchestration.engineering_runs (run_id) ON DELETE RESTRICT,
    ordinal integer NOT NULL CHECK (ordinal BETWEEN 0 AND 7),
    candidate_digest text COLLATE "C" NOT NULL CHECK (candidate_digest ~ '^[A-Fa-f0-9]{64}$'),
    author_dispatch uuid NOT NULL,
    review_dispatch uuid NOT NULL,
    report text NOT NULL CHECK (octet_length(report) BETWEEN 1 AND 4096),
    report_digest text COLLATE "C" NOT NULL CHECK (report_digest = encode(sha256(convert_to(report,'UTF8')),'hex')),
    recorded_at timestamptz NOT NULL CHECK (isfinite(recorded_at)),
    PRIMARY KEY (run_id, ordinal),
    CHECK (author_dispatch <> review_dispatch)
);

DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.engineering_verification_failures FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid = 'orchestration.engineering_verification_failures'::regclass AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected Build verification failure privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.engineering_verification_failures TO %I', runtime_role);
END;
$privileges$;
