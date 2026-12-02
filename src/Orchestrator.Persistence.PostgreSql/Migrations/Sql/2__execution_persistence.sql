DO $guard$
DECLARE
    owner_role name;
    runtime_role name;
BEGIN
    CASE current_database()
        WHEN 'engineering_orchestrator' THEN
            owner_role := 'orchestrator_owner';
            runtime_role := 'orchestrator_app';
        WHEN 'engineering_orchestrator_test' THEN
            owner_role := 'orchestrator_test_owner';
            runtime_role := 'orchestrator_test';
        ELSE RAISE EXCEPTION 'Unsupported application database';
    END CASE;

    IF current_user <> owner_role OR (
        SELECT count(*) FROM pg_namespace n
        WHERE n.nspname IN ('orchestration', 'accounting', 'observability')
          AND pg_get_userbyid(n.nspowner) = owner_role
          AND has_schema_privilege(runtime_role, n.oid, 'USAGE')
          AND NOT has_schema_privilege(runtime_role, n.oid, 'CREATE, USAGE WITH GRANT OPTION')
          AND NOT EXISTS (
              SELECT FROM aclexplode(n.nspacl) a WHERE a.grantee <> n.nspowner
                AND (a.grantee <> to_regrole(runtime_role)::oid OR a.grantor <> n.nspowner
                     OR a.privilege_type <> 'USAGE' OR a.is_grantable))
    ) <> 3 THEN RAISE EXCEPTION 'Unexpected application schema access'; END IF;
END;
$guard$;

CREATE TABLE orchestration.projects (
    project_id text COLLATE "C" PRIMARY KEY CHECK (octet_length(project_id) BETWEEN 1 AND 512),
    registered_at timestamptz NOT NULL CHECK (isfinite(registered_at))
);

CREATE TABLE orchestration.tasks (
    task_key uuid PRIMARY KEY CHECK (task_key <> '00000000-0000-0000-0000-000000000000'),
    project_id text COLLATE "C" REFERENCES orchestration.projects ON DELETE RESTRICT,
    task_id text COLLATE "C" NOT NULL CHECK (octet_length(task_id) BETWEEN 1 AND 512),
    registered_at timestamptz NOT NULL CHECK (isfinite(registered_at)),
    UNIQUE NULLS NOT DISTINCT (task_id, project_id)
);

CREATE TABLE orchestration.executions (
    execution_id uuid PRIMARY KEY CHECK (execution_id <> '00000000-0000-0000-0000-000000000000'),
    task_key uuid NOT NULL REFERENCES orchestration.tasks ON DELETE RESTRICT,
    provider_id text COLLATE "C" NOT NULL CHECK (octet_length(provider_id) BETWEEN 1 AND 512),
    mode smallint NOT NULL CHECK (mode IN (0, 1)),
    created_at timestamptz NOT NULL CHECK (isfinite(created_at)),
    state smallint NOT NULL DEFAULT 0,
    version bigint NOT NULL DEFAULT 1,
    finished_at timestamptz CHECK (isfinite(finished_at) AND finished_at >= created_at),
    CHECK ((state = 0 AND version = 1 AND finished_at IS NULL)
        OR (state = 1 AND version = 2 AND finished_at IS NULL)
        OR (state IN (2, 6) AND version = 3 AND finished_at IS NOT NULL)
        OR (state IN (3, 4, 5) AND version IN (2, 3) AND finished_at IS NOT NULL)),
    UNIQUE (execution_id, provider_id)
);
CREATE INDEX executions_task_history ON orchestration.executions (task_key, created_at DESC, execution_id DESC);

CREATE TABLE orchestration.execution_attempts (
    attempt_id uuid PRIMARY KEY,
    execution_id uuid NOT NULL UNIQUE REFERENCES orchestration.executions ON DELETE RESTRICT,
    started_at timestamptz NOT NULL CHECK (isfinite(started_at)),
    CHECK (attempt_id <> execution_id AND attempt_id <> '00000000-0000-0000-0000-000000000000')
);

CREATE TABLE observability.execution_stages (
    execution_id uuid NOT NULL REFERENCES orchestration.executions ON DELETE RESTRICT,
    sequence bigint NOT NULL CHECK (sequence > 0),
    transition smallint NOT NULL CHECK (transition IN (1, 2)),
    stage smallint NOT NULL CHECK (stage BETWEEN 0 AND 14),
    outcome smallint NOT NULL CHECK (outcome BETWEEN 0 AND 5),
    recorded_at timestamptz NOT NULL CHECK (isfinite(recorded_at)),
    reason smallint CHECK (reason BETWEEN 0 AND 34),
    PRIMARY KEY (execution_id, sequence)
);

-- Fixed, typed policy, budget and provider observations. The version is implicit in this schema.
CREATE TABLE observability.execution_completions (
    execution_id uuid PRIMARY KEY REFERENCES orchestration.executions ON DELETE RESTRICT,
    evidence jsonb NOT NULL CHECK (jsonb_typeof(evidence) = 'object')
);

CREATE TABLE accounting.execution_consumption (
    execution_id uuid PRIMARY KEY REFERENCES orchestration.executions ON DELETE RESTRICT,
    attempts smallint CHECK (attempts BETWEEN 0 AND 1),
    duration_ticks bigint CHECK (duration_ticks >= 0),
    local_compute_slots integer CHECK (local_compute_slots >= 0),
    input_tokens bigint CHECK (input_tokens >= 0),
    cached_input_tokens bigint CHECK (cached_input_tokens BETWEEN 0 AND input_tokens),
    cache_write_input_tokens bigint CHECK (cache_write_input_tokens BETWEEN 0 AND input_tokens),
    output_tokens bigint CHECK (output_tokens >= 0),
    reasoning_output_tokens bigint CHECK (reasoning_output_tokens BETWEEN 0 AND output_tokens),
    additional_usage_credits numeric CHECK (additional_usage_credits >= 0 AND additional_usage_credits < 'Infinity'::numeric),
    prepaid_amount numeric CHECK (prepaid_amount >= 0 AND prepaid_amount < 'Infinity'::numeric),
    prepaid_currency text COLLATE "C" CHECK (prepaid_currency ~ '^[A-Z]{3}$'),
    metered_amount numeric CHECK (metered_amount >= 0 AND metered_amount < 'Infinity'::numeric),
    metered_currency text COLLATE "C" CHECK (metered_currency ~ '^[A-Z]{3}$'),
    CHECK ((input_tokens IS NULL AND cached_input_tokens IS NULL AND cache_write_input_tokens IS NULL
            AND output_tokens IS NULL AND reasoning_output_tokens IS NULL)
        OR (input_tokens IS NOT NULL AND cached_input_tokens IS NOT NULL AND output_tokens IS NOT NULL
            AND input_tokens <= 9223372036854775807 - output_tokens)),
    CHECK ((prepaid_amount IS NULL) = (prepaid_currency IS NULL)),
    CHECK ((metered_amount IS NULL) = (metered_currency IS NULL))
);

CREATE TABLE observability.quota_observations (
    observation_id uuid PRIMARY KEY CHECK (observation_id <> '00000000-0000-0000-0000-000000000000'),
    provider_id text COLLATE "C" NOT NULL CHECK (octet_length(provider_id) BETWEEN 1 AND 512),
    recorded_at timestamptz NOT NULL CHECK (isfinite(recorded_at)),
    execution_id uuid,
    stage smallint,
    evidence jsonb NOT NULL CHECK (jsonb_typeof(evidence) = 'object'),
    CHECK ((execution_id IS NULL AND stage IS NULL) OR
           (execution_id IS NOT NULL AND stage IS NOT NULL AND stage IN (7, 14))),
    FOREIGN KEY (execution_id, provider_id) REFERENCES orchestration.executions (execution_id, provider_id)
        ON DELETE RESTRICT
);
CREATE INDEX quota_provider_history ON observability.quota_observations (provider_id, recorded_at DESC, observation_id DESC);
CREATE INDEX quota_execution_reference ON observability.quota_observations (execution_id, provider_id) WHERE execution_id IS NOT NULL;

-- Check companion facts before accepting the version update. The runtime already
-- has SELECT on these relations and the trigger runs with invoker privileges.
CREATE FUNCTION orchestration.guard_execution_transition() RETURNS trigger
LANGUAGE plpgsql SECURITY INVOKER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    attempt_started_at timestamptz;
BEGIN
    IF OLD.state NOT IN (0, 1) OR NEW.state = 0 OR NEW.version <> OLD.version + 1 THEN
        RAISE EXCEPTION 'Invalid execution transition' USING ERRCODE = '23514';
    END IF;

    SELECT started_at INTO attempt_started_at FROM orchestration.execution_attempts
    WHERE execution_id = NEW.execution_id;
    IF NEW.state = 1 THEN
        IF attempt_started_at IS NULL OR attempt_started_at < NEW.created_at THEN
            RAISE EXCEPTION 'Invalid execution attempt' USING ERRCODE = '23514';
        END IF;
    ELSIF (OLD.state = 1) <> (attempt_started_at IS NOT NULL)
        OR NEW.finished_at < attempt_started_at
        OR NOT EXISTS (SELECT FROM observability.execution_completions WHERE execution_id = NEW.execution_id)
        OR NOT EXISTS (SELECT FROM accounting.execution_consumption WHERE execution_id = NEW.execution_id) THEN
        RAISE EXCEPTION 'Incomplete execution settlement' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER guard_execution_transition BEFORE UPDATE ON orchestration.executions
    FOR EACH ROW EXECUTE FUNCTION orchestration.guard_execution_transition();

DO $privileges$
DECLARE
    runtime_role name;
    object_name regclass;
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

    REVOKE ALL ON FUNCTION orchestration.guard_execution_transition() FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(COALESCE(p.proacl, acldefault('f', p.proowner))) a
        WHERE p.oid = 'orchestration.guard_execution_transition()'::regprocedure AND a.grantee <> p.proowner
    ) THEN RAISE EXCEPTION 'Unexpected application function defaults'; END IF;
    FOREACH object_name IN ARRAY ARRAY[
        'orchestration.projects'::regclass, 'orchestration.tasks'::regclass,
        'orchestration.executions'::regclass, 'orchestration.execution_attempts'::regclass,
        'observability.execution_stages'::regclass, 'observability.execution_completions'::regclass,
        'accounting.execution_consumption'::regclass, 'observability.quota_observations'::regclass
    ] LOOP
        EXECUTE format('REVOKE ALL ON TABLE %s FROM PUBLIC', object_name);
        IF EXISTS (
            SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.oid = object_name AND a.grantee <> c.relowner
        ) THEN RAISE EXCEPTION 'Unexpected application table defaults'; END IF;
        IF object_name = 'orchestration.executions'::regclass THEN
            EXECUTE format('GRANT SELECT ON TABLE %s TO %I', object_name, runtime_role);
            EXECUTE format('GRANT INSERT (execution_id, task_key, provider_id, mode, created_at) ON TABLE %s TO %I',
                           object_name, runtime_role);
            EXECUTE format('GRANT UPDATE (state, version, finished_at) ON TABLE %s TO %I',
                           object_name, runtime_role);
        ELSE
            EXECUTE format('GRANT SELECT, INSERT ON TABLE %s TO %I', object_name, runtime_role);
        END IF;
    END LOOP;
END;
$privileges$;
