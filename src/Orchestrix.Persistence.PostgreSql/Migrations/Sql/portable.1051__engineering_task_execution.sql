ALTER TABLE orchestration.engineering_run_intents
    ADD COLUMN supersedes_run uuid REFERENCES orchestration.engineering_run_intents(run_id) ON DELETE RESTRICT;

CREATE TABLE orchestration.engineering_task_heads (
    task_key uuid PRIMARY KEY REFERENCES orchestration.tasks(task_key) ON DELETE RESTRICT,
    workspace_id uuid NOT NULL,
    run_id uuid NOT NULL UNIQUE REFERENCES orchestration.engineering_run_intents(run_id) ON DELETE RESTRICT,
    version bigint NOT NULL CHECK (version > 0)
);

CREATE TABLE orchestration.engineering_run_supersessions (
    predecessor_run uuid PRIMARY KEY REFERENCES orchestration.engineering_run_intents(run_id) ON DELETE RESTRICT,
    successor_run uuid NOT NULL UNIQUE REFERENCES orchestration.engineering_run_intents(run_id) ON DELETE RESTRICT,
    task_key uuid NOT NULL REFERENCES orchestration.tasks(task_key) ON DELETE RESTRICT,
    workspace_id uuid NOT NULL,
    recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    CHECK (predecessor_run <> successor_run)
);

DO $privileges$
DECLARE
    runtime_role name;
BEGIN
    runtime_role := current_setting('orchestrix.runtime_role')::name;
    REVOKE ALL ON orchestration.engineering_task_heads, orchestration.engineering_run_supersessions FROM PUBLIC;
    IF EXISTS (
        SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
        WHERE c.oid IN ('orchestration.engineering_task_heads'::regclass,
                        'orchestration.engineering_run_supersessions'::regclass) AND a.grantee <> c.relowner
    ) THEN RAISE EXCEPTION 'Unexpected engineering execution privileges'; END IF;
    EXECUTE format('GRANT SELECT, INSERT ON orchestration.engineering_task_heads, orchestration.engineering_run_supersessions TO %I', runtime_role);
    EXECUTE format('GRANT UPDATE (run_id, version) ON orchestration.engineering_task_heads TO %I', runtime_role);
END;
$privileges$;
