CREATE TABLE observability.incident_policies (
    workspace_id uuid NOT NULL,
    rule_id uuid NOT NULL,
    version integer NOT NULL CHECK (version BETWEEN 1 AND 1024),
    actor_id uuid NOT NULL,
    recorded_at timestamptz NOT NULL,
    policy jsonb NOT NULL CHECK (jsonb_typeof(policy) = 'object' AND octet_length(policy::text) <= 8192),
    PRIMARY KEY (workspace_id, rule_id, version)
);
CREATE TABLE observability.incidents (
    workspace_id uuid NOT NULL,
    rule_id uuid NOT NULL,
    revision bigint NOT NULL CHECK (revision > 0),
    policy_version integer NOT NULL,
    evaluated_at timestamptz NOT NULL,
    opened_at timestamptz,
    state text NOT NULL CHECK (state IN ('Healthy','Open','Escalated','Acknowledged','Recovered')),
    severity smallint NOT NULL CHECK (severity BETWEEN 1 AND 4),
    observed_value numeric,
    samples integer NOT NULL CHECK (samples >= 0),
    drift_state text NOT NULL CHECK (drift_state IN ('StaleBaseline','ChangedModelIdentity','IncomparableCohort','InsufficientEvidence','NormalVariation','ConfirmedDrift','PossibleDrift')),
    PRIMARY KEY (workspace_id, rule_id),
    FOREIGN KEY (workspace_id, rule_id, policy_version) REFERENCES observability.incident_policies
);
CREATE TABLE observability.incident_transitions (
    workspace_id uuid NOT NULL,
    rule_id uuid NOT NULL,
    revision bigint NOT NULL,
    policy_version integer NOT NULL,
    recorded_at timestamptz NOT NULL,
    transition text NOT NULL CHECK (transition IN ('Opened','SeverityChanged','Acknowledged','Escalated','Recovered')),
    severity smallint NOT NULL CHECK (severity BETWEEN 1 AND 4),
    actor_id uuid,
    delivery_attempts smallint NOT NULL DEFAULT 0,
    next_delivery_at timestamptz NOT NULL,
    delivered_at timestamptz,
    delivery_status text NOT NULL DEFAULT 'Pending' CHECK (delivery_status IN ('Pending','Retry','Delivered','Exhausted')),
    PRIMARY KEY (workspace_id,rule_id,revision),
    FOREIGN KEY (workspace_id,rule_id,policy_version) REFERENCES observability.incident_policies
);
CREATE INDEX incident_delivery_due ON observability.incident_transitions(next_delivery_at)
    WHERE delivery_status IN ('Pending','Retry');

CREATE TABLE observability.review_observations (
    workspace_id uuid NOT NULL,
    task_id uuid NOT NULL,
    run_id uuid NOT NULL,
    dispatch_id uuid NOT NULL PRIMARY KEY,
    candidate_digest text NOT NULL CHECK (candidate_digest ~ '^[A-Fa-f0-9]{64}$'),
    disposition text NOT NULL CHECK (disposition IN ('accept','reject','revise','invalid')),
    info smallint NOT NULL CHECK (info BETWEEN 0 AND 8),
    warnings smallint NOT NULL CHECK (warnings BETWEEN 0 AND 8),
    errors smallint NOT NULL CHECK (errors BETWEEN 0 AND 8),
    recorded_at timestamptz NOT NULL,
    CHECK (info + warnings + errors <= 8)
);
CREATE INDEX review_observations_scope ON observability.review_observations(workspace_id,run_id);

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
    REVOKE ALL ON observability.incident_policies, observability.incidents, observability.incident_transitions, observability.review_observations FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid IN ('observability.incident_policies'::regclass,'observability.incidents'::regclass,
            'observability.incident_transitions'::regclass,'observability.review_observations'::regclass) AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected incident table defaults'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON observability.incident_policies, observability.incidents, observability.review_observations TO %I', runtime_role);
    EXECUTE format('GRANT UPDATE (revision, policy_version, evaluated_at, opened_at, state, severity, observed_value, samples, drift_state) ON observability.incidents TO %I', runtime_role);
    EXECUTE format('GRANT SELECT, INSERT, DELETE ON observability.incident_transitions TO %I', runtime_role);
    EXECUTE format('GRANT UPDATE (delivery_attempts, next_delivery_at, delivered_at, delivery_status) ON observability.incident_transitions TO %I', runtime_role);
END;
$privileges$;
