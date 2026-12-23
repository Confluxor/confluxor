-- Record a stage request that exceeds an enforced input limit as its own durable Build reason.
ALTER TABLE orchestration.engineering_runs
    DROP CONSTRAINT engineering_runs_blocked_reason_check,
    ADD CONSTRAINT engineering_runs_blocked_reason_check CHECK (blocked_reason BETWEEN 1 AND 23);
