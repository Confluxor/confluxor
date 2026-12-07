-- Run under the independent database custodian identity, in a disposable or approved deployment.
-- COPY writes sorted JSON Lines to standard output. No external payload, secret or free-form text.
\set ON_ERROR_STOP on
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL search_path = pg_catalog, pg_temp;
SET LOCAL TIME ZONE 'UTC';
COPY (
    SELECT jsonb_build_object('type','operational-decision','workspace',workspace_id,
        'sequence',sequence,'version',schema_version,'kind',kind,'task',task_id,'run',run_id,
        'job',job_id,'leaseEpoch',lease_epoch,'dispatch',dispatch_id,'source',source_id,
        'sourceVersion',source_version,'state',state,'reason',reason,'at',observed_at,
        'reserved',reserved,'held',held,'actual',actual)::text
    FROM observability.operational_events
    WHERE kind IN ('security-decision','control-profile','source-authority','membership','member-credit',
        'dispatch-input','reservation','settlement','draft-approval','draft-publication','verification','job')
    ORDER BY workspace_id,sequence
) TO STDOUT WITH (FORMAT CSV, DELIMITER E'\x1f', QUOTE E'\x1e', ESCAPE E'\x1e');
COPY (
    SELECT jsonb_build_object('type','privileged-exception','workspace',workspace_id,
        'request',request_id,'actor',actor_id,'rule',rule_id,'operation',operation_id,
        'policyVersion',policy_version,'kind',kind,'grant',grant_id,'binding',binding,
        'at',recorded_at,'expiresAt',expires_at)::text
    FROM observability.guardrail_exception_events
    ORDER BY workspace_id,recorded_at,request_id,kind
) TO STDOUT WITH (FORMAT CSV, DELIMITER E'\x1f', QUOTE E'\x1e', ESCAPE E'\x1e');
COMMIT;
