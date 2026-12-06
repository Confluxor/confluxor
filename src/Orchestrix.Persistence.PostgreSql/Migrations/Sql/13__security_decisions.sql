-- Extend the closed V04 event vocabulary for classified security and recovery decisions.
ALTER TABLE observability.operational_events DROP CONSTRAINT operational_events_kind_check,
    ADD CONSTRAINT operational_events_kind_check CHECK (kind IN
        ('job','clarification','dispatch-input','reservation','settlement','membership','member-credit',
         'verification','control-profile','source-authority','draft-approval','draft-publication','capacity','security-decision')),
    ADD CONSTRAINT operational_security_decision CHECK (kind <> 'security-decision' OR
        (state IS NOT NULL AND state BETWEEN 1 AND 12 AND source_id IS NULL AND source_version IS NULL
         AND (reason IS NULL OR reason BETWEEN 0 AND 16)));

CREATE INDEX work_sources_task_identity ON orchestration.work_sources USING gin ((payload->'Tasks') jsonb_path_ops);
CREATE INDEX member_credit_workspace_principal ON accounting.member_credit_events
    ((payload->>'Workspace'),(payload->>'Member'),(payload->'Command'->>'Change'));
CREATE INDEX resource_reservations_by_account ON accounting.resource_reservations (account_id,job_id);
CREATE INDEX scheduled_jobs_expiring_lease ON orchestration.scheduled_jobs (lease_expires_at) WHERE state IN (2,3);
