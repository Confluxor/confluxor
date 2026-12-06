CREATE INDEX scheduled_jobs_work_reference ON orchestration.scheduled_jobs USING btree (work_reference COLLATE "C");
CREATE INDEX clarification_fallback_from ON orchestration.clarification_events ((payload #>> '{Inputs,FallbackFrom}'))
    WHERE (payload #>> '{Inputs,FallbackFrom}') IS NOT NULL;
