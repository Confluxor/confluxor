CREATE INDEX personal_governance_actor_seek ON observability.operational_events
    (workspace_id, task_id, run_id, (governance->>'actor'), ((governance->>'request')::uuid))
    WHERE governance IS NOT NULL AND task_id IS NOT NULL AND run_id IS NOT NULL;
CREATE INDEX personal_governance_request_head ON observability.operational_events
    (workspace_id, task_id, run_id, ((governance->>'request')::uuid), sequence DESC)
    WHERE governance IS NOT NULL AND task_id IS NOT NULL AND run_id IS NOT NULL;
