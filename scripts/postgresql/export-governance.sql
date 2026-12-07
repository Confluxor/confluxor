-- Run under the independent database custodian identity, in a disposable or approved deployment.
-- COPY writes sorted JSON Lines to standard output. No external payload, secret or free-form text.
\set ON_ERROR_STOP on
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL search_path = pg_catalog, pg_temp;
SET LOCAL TIME ZONE 'UTC';
COPY (
    WITH previous_control AS (
        SELECT sequence,
            lag(state) OVER deployment_order AS previous_state,
            lag(governance->>'policyDigest') OVER deployment_order AS previous_policy
        FROM observability.governance_archive
        WHERE kind='control-profile' AND workspace_id='00000000-0000-0000-0000-000000000000' AND governance->>'deployment' IS NOT NULL
        WINDOW deployment_order AS (PARTITION BY governance->>'deployment' ORDER BY sequence)
    )
    SELECT jsonb_build_object('type','operational-decision','workspace',workspace_id,
        'sequence',archive.sequence,'version',schema_version,'kind',kind,'task',task_id,'run',run_id,
        'job',job_id,'leaseEpoch',lease_epoch,'dispatch',dispatch_id,'source',source_id,
        'sourceVersion',source_version,'state',state,'reason',reason,'at',observed_at,
         'governance',CASE WHEN governance IS NOT NULL THEN jsonb_strip_nulls(jsonb_build_object(
            'version',(governance->>'version')::integer,'rule',(governance->>'rule')::integer,
            'outcome',(governance->>'outcome')::integer,'request',(governance->>'request')::uuid,
            'actor',(governance->>'actor')::uuid,'deployment',(governance->>'deployment')::uuid,
            'resource',(governance->>'resource')::integer,'capacityScope',(governance->>'capacityScope')::integer,
            'adapter',(governance->>'adapter')::integer,
            'before',COALESCE((governance->>'before')::integer,previous_control.previous_state),
            'after',(governance->>'after')::integer,'beforeRole',(governance->>'beforeRole')::integer,
            'afterRole',(governance->>'afterRole')::integer,'warningVersion',(governance->>'warningVersion')::integer,
            'acknowledged',(governance->>'acknowledged')::boolean,
            'artifactDigest',CASE WHEN governance->>'artifactDigest' ~ '^[A-Fa-f0-9]{64}$'
                THEN lower(governance->>'artifactDigest') END,
            'previousPolicyDigest',CASE WHEN previous_control.previous_policy ~ '^[A-Fa-f0-9]{64}$'
                THEN lower(previous_control.previous_policy) END,
            'policyDigest',CASE WHEN governance->>'policyDigest' ~ '^[A-Fa-f0-9]{64}$'
                THEN lower(governance->>'policyDigest') END)) END,'reserved',reserved,'held',held,'actual',actual)::text
    FROM observability.governance_archive archive
    LEFT JOIN previous_control ON previous_control.sequence=archive.sequence AND archive.kind='control-profile' AND archive.workspace_id='00000000-0000-0000-0000-000000000000'
    ORDER BY workspace_id,archive.sequence
) TO STDOUT WITH (FORMAT CSV, DELIMITER E'\x1f', QUOTE E'\x1e', ESCAPE E'\x1e');
COPY (
    SELECT jsonb_build_object('type','privileged-exception','workspace',workspace_id,
        'request',request_id,'actor',actor_id,'rule',rule_id,'operation',operation_id,
        'policyVersion',policy_version,'warningVersion',policy_version,
        'acknowledged',CASE WHEN kind IN (2,3) THEN true WHEN kind=1 THEN false END,'kind',kind,'grant',grant_id,'binding',binding,
        'at',recorded_at,'expiresAt',expires_at)::text
    FROM observability.guardrail_exception_events
    ORDER BY workspace_id,recorded_at,request_id,kind
) TO STDOUT WITH (FORMAT CSV, DELIMITER E'\x1f', QUOTE E'\x1e', ESCAPE E'\x1e');
-- The existing claim and receipt tables are authoritative for external effect fencing.
-- Export only validated fields. Repository names, URLs, ticket data and raw payloads stay at source.
COPY (
    SELECT jsonb_build_object('type','draft-effect','digest',lower(intent.digest),'job',intent.job_id,
        'workspace',(intent.payload #>> '{Manifest,Workspace}')::uuid,
        'task',(intent.payload #>> '{Manifest,Task}')::uuid,
        'reviewer',(intent.payload #>> '{Manifest,Reviewer}')::uuid,
        'policyDigest',CASE WHEN (intent.payload #>> '{Manifest,PolicyDigest}') ~ '^[A-Fa-f0-9]{64}$'
            THEN lower(intent.payload #>> '{Manifest,PolicyDigest}') END,
        'candidateDigest',CASE WHEN (intent.payload #>> '{Manifest,DiffDigest}') ~ '^[A-Fa-f0-9]{64}$'
            THEN lower(intent.payload #>> '{Manifest,DiffDigest}') END,
        'approvedAt',(intent.payload ->> 'ApprovedAt')::timestamptz,
        'state',CASE WHEN receipt.digest IS NOT NULL THEN 'receipt-recorded'
                     WHEN claim.digest IS NOT NULL THEN 'effect-unconfirmed' ELSE 'approved' END)::text
    FROM orchestration.draft_publication_intents intent
    LEFT JOIN orchestration.draft_publication_events claim ON claim.digest=intent.digest AND NOT claim.has_receipt
    LEFT JOIN orchestration.draft_publication_events receipt ON receipt.digest=intent.digest AND receipt.has_receipt
    ORDER BY intent.digest
) TO STDOUT WITH (FORMAT CSV, DELIMITER E'\x1f', QUOTE E'\x1e', ESCAPE E'\x1e');
COMMIT;
