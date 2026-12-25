-- The required checks on each round's candidate before its review. The first row of a round is its only result, so a
-- continuation repeats neither the checks nor a different review request. Rows are append-only for the runtime.
CREATE TABLE orchestration.engineering_candidate_checks (
    run_id uuid NOT NULL REFERENCES orchestration.engineering_runs (run_id) ON DELETE RESTRICT,
    ordinal integer NOT NULL CHECK (ordinal BETWEEN 0 AND 8),
    candidate_digest text COLLATE "C" NOT NULL CHECK (candidate_digest ~ '^[A-Fa-f0-9]{64}$'),
    author_dispatch uuid NOT NULL,
    passed boolean NOT NULL,
    report text NOT NULL CHECK (octet_length(report) BETWEEN 1 AND 24576),
    report_digest text COLLATE "C" NOT NULL CHECK (report_digest = encode(sha256(convert_to(report,'UTF8')),'hex')),
    recorded_at timestamptz NOT NULL CHECK (isfinite(recorded_at)),
    PRIMARY KEY (run_id, ordinal)
);

DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.engineering_candidate_checks FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid = 'orchestration.engineering_candidate_checks'::regclass AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected Build candidate check privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.engineering_candidate_checks TO %I', runtime_role);
END;
$privileges$;
