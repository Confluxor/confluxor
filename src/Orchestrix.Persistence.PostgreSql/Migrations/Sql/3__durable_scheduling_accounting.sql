-- Milestone B: numerical capacity, durable queue, fenced leases and append-only settlement evidence.
CREATE TABLE accounting.capacity_accounts (
    account_id uuid PRIMARY KEY CHECK (account_id <> '00000000-0000-0000-0000-000000000000'),
    scope smallint NOT NULL CHECK (scope BETWEEN 0 AND 5),
    scope_id text COLLATE "C",
    task_project_id text COLLATE "C",
    resource_kind smallint NOT NULL CHECK (resource_kind BETWEEN 0 AND 10),
    currency text COLLATE "C" CHECK (currency ~ '^[A-Z]{3}$'),
    quota_window text COLLATE "C",
    capacity numeric NOT NULL CHECK (capacity >= 0 AND capacity < 'Infinity'::numeric),
    initial_consumed numeric NOT NULL CHECK (initial_consumed >= 0 AND initial_consumed < 'Infinity'::numeric),
    consumed numeric NOT NULL CHECK (consumed >= initial_consumed AND consumed < 'Infinity'::numeric),
    reserved numeric NOT NULL CHECK (reserved >= 0 AND reserved < 'Infinity'::numeric),
    starts_at timestamptz CHECK (isfinite(starts_at)),
    ends_at timestamptz CHECK (isfinite(ends_at)),
    CHECK ((resource_kind IN (0, 1)) = (currency IS NOT NULL)),
    CHECK ((resource_kind = 3) = (quota_window IS NOT NULL)),
    CHECK ((scope IN (1, 2, 3)) = (scope_id IS NOT NULL)),
    CHECK (scope = 3 OR task_project_id IS NULL),
    CHECK ((starts_at IS NULL) = (ends_at IS NULL)),
    CHECK (starts_at < ends_at)
);

CREATE TABLE orchestration.scheduled_jobs (
    job_id uuid PRIMARY KEY CHECK (job_id <> '00000000-0000-0000-0000-000000000000'),
    task_key uuid NOT NULL REFERENCES orchestration.tasks ON DELETE RESTRICT,
    provider_id text COLLATE "C" NOT NULL,
    work_reference text COLLATE "C" NOT NULL,
    work_version text COLLATE "C" NOT NULL,
    format_version smallint NOT NULL CHECK (format_version = 1),
    funding smallint NOT NULL CHECK (funding BETWEEN 1 AND 4),
    resource_bounds jsonb NOT NULL CHECK (jsonb_typeof(resource_bounds) = 'array'),
    requested_eligible_at timestamptz NOT NULL CHECK (isfinite(requested_eligible_at)),
    priority integer NOT NULL CHECK (priority BETWEEN 0 AND 1000),
    maximum_claims integer NOT NULL CHECK (maximum_claims BETWEEN 1 AND 100),
    enqueued_at timestamptz NOT NULL CHECK (isfinite(enqueued_at)),
    eligible_at timestamptz CHECK (isfinite(eligible_at)),
    state smallint NOT NULL CHECK (state BETWEEN 0 AND 7),
    claims integer NOT NULL CHECK (claims BETWEEN 0 AND maximum_claims),
    version bigint NOT NULL CHECK (version > 0),
    lease_owner text COLLATE "C",
    lease_token uuid,
    lease_epoch bigint,
    lease_expires_at timestamptz CHECK (isfinite(lease_expires_at)),
    dispatch_id uuid UNIQUE,
    terminal_confirmed boolean NOT NULL,
    reason smallint NOT NULL CHECK (reason BETWEEN 0 AND 16),
    CHECK ((lease_owner IS NULL) = (lease_token IS NULL)),
    CHECK ((lease_owner IS NULL) = (lease_epoch IS NULL)),
    CHECK ((lease_owner IS NULL) = (lease_expires_at IS NULL)),
    CHECK (lease_epoch IS NULL OR lease_epoch = claims),
    CHECK (dispatch_id IS NULL OR lease_token IS NOT NULL),
    CHECK (state NOT IN (2, 3, 4) OR lease_token IS NOT NULL)
);
CREATE INDEX scheduled_jobs_eligibility ON orchestration.scheduled_jobs (state, eligible_at, priority DESC, enqueued_at, job_id);
CREATE UNIQUE INDEX scheduled_jobs_lease_token ON orchestration.scheduled_jobs (lease_token) WHERE lease_token IS NOT NULL;

CREATE TABLE accounting.resource_reservations (
    job_id uuid NOT NULL REFERENCES orchestration.scheduled_jobs ON DELETE RESTRICT,
    lease_epoch bigint NOT NULL CHECK (lease_epoch > 0),
    account_id uuid NOT NULL REFERENCES accounting.capacity_accounts ON DELETE RESTRICT,
    reserved_amount numeric NOT NULL CHECK (reserved_amount >= 0 AND reserved_amount < 'Infinity'::numeric),
    held_amount numeric NOT NULL CHECK (held_amount >= 0 AND held_amount <= reserved_amount),
    actual_amount numeric CHECK (actual_amount >= 0 AND actual_amount < 'Infinity'::numeric),
    PRIMARY KEY (job_id, lease_epoch, account_id)
);

CREATE TABLE accounting.settlement_events (
    event_id uuid PRIMARY KEY CHECK (event_id <> '00000000-0000-0000-0000-000000000000'),
    job_id uuid NOT NULL REFERENCES orchestration.scheduled_jobs ON DELETE RESTRICT,
    format_version smallint NOT NULL CHECK (format_version = 1),
    terminal_confirmed boolean NOT NULL,
    observations jsonb NOT NULL CHECK (jsonb_typeof(observations) = 'array'),
    evidence_reference text COLLATE "C" NOT NULL,
    recorded_at timestamptz NOT NULL CHECK (isfinite(recorded_at))
);
CREATE INDEX settlement_events_job ON accounting.settlement_events (job_id, recorded_at, event_id);

-- One row serializes cross-account admissions. It contains no provider or platform identity.
CREATE TABLE orchestration.scheduler_state (
    singleton boolean PRIMARY KEY CHECK (singleton),
    format_version smallint NOT NULL CHECK (format_version = 1),
    version bigint NOT NULL CHECK (version > 0),
    last_transition_at timestamptz NOT NULL CHECK (isfinite(last_transition_at))
);
INSERT INTO orchestration.scheduler_state VALUES (true, 1, 1, clock_timestamp());

DO $privileges$
DECLARE runtime_role name; object_name regclass;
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

    FOREACH object_name IN ARRAY ARRAY[
        'accounting.capacity_accounts'::regclass, 'orchestration.scheduled_jobs'::regclass,
        'accounting.resource_reservations'::regclass, 'accounting.settlement_events'::regclass,
        'orchestration.scheduler_state'::regclass
    ] LOOP
        EXECUTE format('REVOKE ALL ON TABLE %s FROM PUBLIC', object_name);
        IF EXISTS (
            SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.oid = object_name AND a.grantee <> c.relowner
        ) THEN RAISE EXCEPTION 'Unexpected scheduler table defaults'; END IF;
        EXECUTE format('GRANT SELECT ON TABLE %s TO %I', object_name, runtime_role);
        IF object_name <> 'orchestration.scheduler_state'::regclass THEN
            EXECUTE format('GRANT INSERT ON TABLE %s TO %I', object_name, runtime_role);
        END IF;
    END LOOP;
    EXECUTE format('GRANT UPDATE (consumed, reserved) ON accounting.capacity_accounts TO %I', runtime_role);
    EXECUTE format('GRANT UPDATE (eligible_at, state, claims, version, lease_owner, lease_token, lease_epoch, lease_expires_at, dispatch_id, terminal_confirmed, reason) ON orchestration.scheduled_jobs TO %I', runtime_role);
    EXECUTE format('GRANT UPDATE (held_amount, actual_amount) ON accounting.resource_reservations TO %I', runtime_role);
    EXECUTE format('GRANT UPDATE (version, last_transition_at) ON orchestration.scheduler_state TO %I', runtime_role);
END;
$privileges$;
