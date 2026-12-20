-- A typed successor may reuse a verified completed author from an unclassified
-- predecessor. The predecessor, its uncertain review and all reservations stay intact.
CREATE TABLE orchestration.legacy_build_author_adoptions (
    successor_run uuid PRIMARY KEY REFERENCES orchestration.engineering_runs(run_id) ON DELETE RESTRICT,
    predecessor_run uuid NOT NULL UNIQUE REFERENCES orchestration.engineering_run_intents(run_id) ON DELETE RESTRICT,
    author_job uuid NOT NULL UNIQUE REFERENCES orchestration.scheduled_jobs(job_id) ON DELETE RESTRICT,
    author_dispatch uuid NOT NULL,
    review_job uuid NOT NULL UNIQUE REFERENCES orchestration.scheduled_jobs(job_id) ON DELETE RESTRICT,
    review_dispatch uuid NOT NULL,
    source_digest text COLLATE "C" NOT NULL CHECK (source_digest ~ '^[a-f0-9]{64}$'),
    output_digest text COLLATE "C" NOT NULL CHECK (output_digest ~ '^[a-f0-9]{64}$'),
    recorded_at timestamptz NOT NULL DEFAULT clock_timestamp() CHECK (isfinite(recorded_at)),
    CHECK (successor_run <> predecessor_run AND author_job <> review_job AND author_dispatch <> review_dispatch)
);

DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.legacy_build_author_adoptions FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid = 'orchestration.legacy_build_author_adoptions'::regclass AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected legacy Build adoption privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.legacy_build_author_adoptions TO %I', runtime_role);
END;
$privileges$;
