-- Separate privileged lifecycle evidence from ordinary telemetry retention and cursor state.
CREATE TABLE observability.guardrail_exception_events (
    workspace_id uuid NOT NULL,
    request_id uuid NOT NULL,
    actor_id uuid NOT NULL,
    rule_id text NOT NULL CHECK (rule_id ~ '^[a-z][a-z0-9-]{0,79}$'),
    operation_id text NOT NULL CHECK (operation_id ~ '^[a-z][a-z0-9-]{0,79}$'),
    policy_version integer NOT NULL CHECK (policy_version > 0),
    kind smallint NOT NULL CHECK (kind BETWEEN 1 AND 5),
    grant_id uuid NOT NULL,
    binding text NOT NULL CHECK (binding ~ '^[0-9a-f]{64}$'),
    recorded_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    PRIMARY KEY(workspace_id, request_id, kind)
);
CREATE INDEX guardrail_exception_scope
    ON observability.guardrail_exception_events (workspace_id,rule_id,operation_id,kind,expires_at DESC);
DO $privileges$
DECLARE
    runtime_role name := CASE current_database() WHEN 'engineering_orchestrator' THEN 'orchestrator_app' WHEN 'engineering_orchestrator_test' THEN 'orchestrator_test' END;
BEGIN
    EXECUTE format('GRANT SELECT, INSERT ON observability.guardrail_exception_events TO %I', runtime_role);
END;
$privileges$;
