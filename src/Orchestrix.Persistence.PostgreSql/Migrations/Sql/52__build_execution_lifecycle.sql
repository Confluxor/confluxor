-- Existing attempts, receipts, artifacts and accounting quantities remain authoritative.
ALTER TABLE orchestration.scheduled_jobs
    DROP CONSTRAINT scheduled_jobs_reason_check,
    ADD CONSTRAINT scheduled_jobs_reason_check CHECK (reason BETWEEN 0 AND 17),
    ADD COLUMN attempt integer CHECK (attempt > 0),
    ADD COLUMN step_key text COLLATE "C" CHECK (length(step_key) BETWEEN 1 AND 160),
    ADD COLUMN outcome_class smallint CHECK (outcome_class BETWEEN 1 AND 5),
    ADD COLUMN dispatched_at timestamptz CHECK (isfinite(dispatched_at)),
    ADD COLUMN grant_id uuid,
    ADD COLUMN credential_generation uuid,
    ADD COLUMN reason_code smallint CHECK (reason_code BETWEEN 0 AND 22),
    ADD CONSTRAINT scheduled_jobs_build_attempt_identity CHECK ((step_key IS NULL) = (attempt IS NULL));

-- Queued, deferred, leased and dispatching attempts are the live queue.
-- A retained reconciliation attempt is not eligible and may coexist with an authorized successor.
CREATE UNIQUE INDEX scheduled_jobs_build_live_step ON orchestration.scheduled_jobs (step_key)
    WHERE step_key IS NOT NULL AND state IN (0, 1, 2, 3);
CREATE UNIQUE INDEX scheduled_jobs_build_attempt ON orchestration.scheduled_jobs (step_key, attempt)
    WHERE step_key IS NOT NULL;

ALTER TABLE observability.operational_events
    DROP CONSTRAINT operational_security_decision,
    ADD CONSTRAINT operational_security_decision CHECK (kind <> 'security-decision' OR
        (state IS NOT NULL AND state IN (1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13)
         AND source_id IS NULL AND source_version IS NULL AND (reason IS NULL OR reason BETWEEN 0 AND 17)));
ALTER TABLE observability.governance_archive
    DROP CONSTRAINT operational_security_decision,
    ADD CONSTRAINT operational_security_decision CHECK (kind <> 'security-decision' OR
        (state IS NOT NULL AND state IN (1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13)
         AND source_id IS NULL AND source_version IS NULL AND (reason IS NULL OR reason BETWEEN 0 AND 17)));

ALTER TABLE orchestration.scheduler_state
    ADD COLUMN maintenance_mode boolean NOT NULL DEFAULT false,
    ADD COLUMN maintenance_epoch bigint NOT NULL DEFAULT 0 CHECK (maintenance_epoch >= 0);

ALTER TABLE accounting.resource_reservations
    ADD COLUMN reservation_class smallint CHECK (reservation_class IN (1, 2)),
    ADD COLUMN settlement_basis smallint CHECK (settlement_basis IN (1, 2, 3)),
    ADD COLUMN released_at timestamptz CHECK (isfinite(released_at)),
    ADD CONSTRAINT resource_reservations_build_settlement CHECK (
        settlement_basis IS NULL OR
        (settlement_basis = 1 AND held_amount = 0 AND actual_amount IS NOT NULL) OR
        (settlement_basis = 2 AND held_amount = 0 AND actual_amount IS NULL AND reservation_class = 2) OR
        (settlement_basis = 3 AND held_amount = reserved_amount AND actual_amount IS NULL AND reservation_class = 2));

-- Kind 9 is ConcurrentExecutions, kind 10 is LocalComputeSlots. SQL changes
-- classification only. Historical held, actual, consumed and reserved stay byte-for-byte intact.
UPDATE accounting.resource_reservations AS r
SET reservation_class = CASE WHEN a.resource_kind IN (9, 10) THEN 1 ELSE 2 END
FROM accounting.capacity_accounts AS a WHERE a.account_id = r.account_id;

CREATE INDEX resource_reservations_build_live_occupancy ON accounting.resource_reservations (account_id, job_id, lease_epoch)
    WHERE reservation_class = 1 AND held_amount > 0;

ALTER TABLE orchestration.work_sources
    ADD COLUMN content_revision text COLLATE "C" CHECK (content_revision ~ '^[a-f0-9]{64}$');
ALTER TABLE orchestration.engineering_run_intents
    ADD COLUMN task_content_revision text COLLATE "C" CHECK (task_content_revision ~ '^[a-f0-9]{64}$');

CREATE TABLE orchestration.execution_policies (
    digest text COLLATE "C" PRIMARY KEY CHECK (digest ~ '^[a-f0-9]{64}$'),
    version smallint NOT NULL CHECK (version = 1),
    body jsonb NOT NULL CHECK (jsonb_typeof(body) = 'object'),
    created_at timestamptz NOT NULL CHECK (isfinite(created_at))
);

CREATE TABLE orchestration.engineering_runs (
    run_id uuid PRIMARY KEY REFERENCES orchestration.engineering_run_intents (run_id) ON DELETE RESTRICT,
    state smallint NOT NULL CHECK (state BETWEEN 1 AND 14),
    stage smallint NOT NULL CHECK (stage BETWEEN 1 AND 9),
    stage_ordinal integer NOT NULL CHECK (stage_ordinal >= 0),
    blocked_reason smallint CHECK (blocked_reason BETWEEN 1 AND 22),
    resume_to smallint CHECK (resume_to BETWEEN 1 AND 9),
    policy_digest text COLLATE "C" REFERENCES orchestration.execution_policies (digest) ON DELETE RESTRICT,
    version bigint NOT NULL CHECK (version > 0),
    updated_at timestamptz NOT NULL CHECK (isfinite(updated_at)),
    CHECK ((state = 11) = (blocked_reason IS NOT NULL)),
    CHECK (state = 11 OR resume_to IS NULL),
    CHECK (policy_digest IS NOT NULL OR state IN (10, 11, 12, 13, 14))
);

CREATE TABLE orchestration.engineering_stage_outputs (
    run_id uuid NOT NULL REFERENCES orchestration.engineering_runs (run_id) ON DELETE RESTRICT,
    stage smallint NOT NULL CHECK (stage BETWEEN 1 AND 9),
    ordinal integer NOT NULL CHECK (ordinal >= 0),
    attempt integer NOT NULL CHECK (attempt > 0),
    job_id uuid NOT NULL UNIQUE REFERENCES orchestration.scheduled_jobs (job_id) ON DELETE RESTRICT,
    input_digest text COLLATE "C" NOT NULL CHECK (input_digest ~ '^[a-f0-9]{64}$'),
    output_digest text COLLATE "C" NOT NULL CHECK (output_digest ~ '^[a-f0-9]{64}$'),
    artifact_ref text COLLATE "C" NOT NULL CHECK (length(artifact_ref) BETWEEN 1 AND 512),
    PRIMARY KEY (run_id, stage, ordinal)
);

CREATE TABLE orchestration.engineering_revocations (
    revocation_id uuid PRIMARY KEY,
    scope_kind smallint NOT NULL CHECK (scope_kind BETWEEN 1 AND 6),
    scope_id text COLLATE "C" NOT NULL CHECK (length(scope_id) BETWEEN 1 AND 256),
    reason smallint NOT NULL CHECK (reason BETWEEN 1 AND 22),
    revoked_at timestamptz NOT NULL CHECK (isfinite(revoked_at)),
    revoked_by uuid NOT NULL
);
CREATE INDEX engineering_revocations_scope ON orchestration.engineering_revocations (scope_kind, scope_id, revoked_at);

CREATE FUNCTION orchestration.notify_engineering_revocation() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $notify$
BEGIN
    PERFORM pg_notify('confluxor_revocation', '');
    RETURN NEW;
END;
$notify$;
REVOKE ALL ON FUNCTION orchestration.notify_engineering_revocation() FROM PUBLIC;
CREATE TRIGGER notify_engineering_revocation AFTER INSERT ON orchestration.engineering_revocations
    FOR EACH ROW EXECUTE FUNCTION orchestration.notify_engineering_revocation();

-- Only immutable terminal proofs support a terminal projection. No legacy run
-- automatically acquires a new policy or a right to dispatch. Unclassified rows
-- retain all original artifacts and job/settlement lineage for exact adoption.
INSERT INTO orchestration.engineering_runs
    (run_id, state, stage, stage_ordinal, blocked_reason, version, updated_at)
SELECT i.run_id,
    CASE WHEN archived.superseded THEN 14 WHEN archived.published THEN 10 ELSE 11 END,
    CASE WHEN archived.published THEN 9 WHEN s.run_id IS NULL THEN 1 ELSE 2 END,
    0, CASE WHEN archived.superseded OR archived.published THEN NULL ELSE 1 END, 1, i.created_at
FROM orchestration.engineering_run_intents AS i
LEFT JOIN orchestration.engineering_source_baselines AS s ON s.run_id = i.run_id
CROSS JOIN LATERAL (SELECT
    EXISTS (SELECT FROM orchestration.engineering_run_supersessions WHERE predecessor_run = i.run_id) AS superseded,
    EXISTS (SELECT FROM orchestration.draft_publication_intents AS d
        JOIN orchestration.draft_publication_events AS e USING (digest)
        WHERE d.job_id = i.run_id AND e.has_receipt) AS published) AS archived
WHERE i.mode = 1;

DO $privileges$
DECLARE runtime_role name := current_setting('orchestrix.runtime_role')::name;
BEGIN
    REVOKE ALL ON orchestration.engineering_runs, orchestration.engineering_stage_outputs,
        orchestration.execution_policies, orchestration.engineering_revocations FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid IN ('orchestration.engineering_runs'::regclass, 'orchestration.engineering_stage_outputs'::regclass,
                        'orchestration.execution_policies'::regclass, 'orchestration.engineering_revocations'::regclass)
          AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected Build execution lifecycle privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.engineering_runs, orchestration.engineering_stage_outputs,
        orchestration.execution_policies, orchestration.engineering_revocations TO %I', runtime_role);
    EXECUTE format('GRANT UPDATE (state, stage, stage_ordinal, blocked_reason, resume_to, policy_digest, version, updated_at)
        ON orchestration.engineering_runs TO %I', runtime_role);
    EXECUTE format('GRANT UPDATE (outcome_class, dispatched_at, grant_id, credential_generation, reason_code)
        ON orchestration.scheduled_jobs TO %I', runtime_role);
    EXECUTE format('GRANT UPDATE (reservation_class, settlement_basis, released_at)
        ON accounting.resource_reservations TO %I', runtime_role);
    EXECUTE format('GRANT UPDATE (maintenance_mode, maintenance_epoch) ON orchestration.scheduler_state TO %I', runtime_role);
    EXECUTE format('GRANT UPDATE (content_revision) ON orchestration.work_sources TO %I', runtime_role);
END;
$privileges$;
