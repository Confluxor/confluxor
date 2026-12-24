-- Accept the later revision rounds of a typed Build. Round 1 keeps 'author-revision' and 'review-revision'; round N
-- (2 to 8, BuildStageRole.MaximumRevisionRounds) appends '-N' and has ordinal N. The registered attempt, step key and
-- durable run position must still match that exact ordinal, so the sealed policy decides how many rounds can exist.
-- Everything else is migration 1057 unchanged: the same predicates, refusal reasons, signature and grants.
-- Scope-only audit: never log prompts, credentials, nonces or evidence.
CREATE OR REPLACE FUNCTION orchestration.read_subscription_sender_dispatch(
    p_deployment uuid, p_workspace uuid, p_provider text, p_qualification text,
    p_authority_epoch uuid, p_job uuid, p_lease_epoch bigint, p_dispatch uuid,
    p_principal uuid, p_model text, p_task text, p_work_revision text,
    p_reservation_digest text, p_deadline timestamptz
) RETURNS TABLE (database_now timestamptz, evidence jsonb)
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp
AS $sender$
DECLARE
    selected_job record;
    registered_row record;
    dispatched_row record;
    parent_row record;
    registration jsonb;
    dispatched jsonb;
    binding jsonb;
    current_member jsonb;
    enrollment jsonb;
    allowance jsonb;
    allowance_hold jsonb;
    deployment_ceiling jsonb;
    workspace_policy jsonb;
    requester_membership record;
    members jsonb;
    source jsonb;
    source_row record;
    projection record;
    projected_job jsonb;
    job_evidence jsonb;
    parent_evidence jsonb;
    parent_checkpoint jsonb;
    parent_job uuid;
    parent_checkpoint_id uuid;
    stage_parts text[];
    candidate_intent jsonb;
    intent jsonb;
    baseline jsonb;
    recovery jsonb;
    previous_qualification text;
    execution_seconds integer := 30;
    base_binding jsonb;
    typed_attempt jsonb;
    typed_stage smallint;
    typed_ordinal integer;
    typed_state smallint;
BEGIN
    IF p_deadline IS NULL OR p_lease_epoch IS NULL OR p_lease_epoch <= 0 OR
       p_reservation_digest IS NULL OR p_reservation_digest COLLATE "C" !~ '^[A-Fa-f0-9]{64}$' OR
       current_setting('role') <> 'none' OR NOT EXISTS (
           SELECT FROM orchestration.subscription_sender_authority a
           JOIN pg_roles r ON r.rolname=a.login_role
           WHERE a.login_role=session_user AND a.enabled AND a.deployment_id=p_deployment
             AND a.workspace_id=p_workspace AND a.provider_ref=p_provider
             AND a.qualification_sha256=p_qualification AND a.authority_epoch=p_authority_epoch
             AND r.rolcanlogin AND NOT (r.rolsuper OR r.rolinherit OR r.rolcreatedb OR
                                      r.rolcreaterole OR r.rolreplication OR r.rolbypassrls)
             AND r.rolconnlimit BETWEEN 1 AND 2
             AND NOT EXISTS (SELECT FROM pg_auth_members m WHERE r.oid IN (m.roleid,m.member))
       ) THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'sender-role'; RETURN; END IF;

    -- Use the same singleton as the scheduler. Do not release this lock before
    -- the restricted caller applies its current C# predicates and starts the effect.
    IF (SELECT format_version FROM orchestration.scheduler_state WHERE singleton FOR UPDATE)
        IS DISTINCT FROM 1::smallint THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'scheduler-format'; RETURN; END IF;
    IF NOT EXISTS (
        SELECT FROM orchestration.subscription_sender_authority a
        WHERE a.login_role=session_user AND a.enabled AND a.deployment_id=p_deployment
          AND a.workspace_id=p_workspace AND a.provider_ref=p_provider
          AND a.qualification_sha256=p_qualification AND a.authority_epoch=p_authority_epoch
        FOR SHARE
    ) THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'sender-authority-row'; RETURN; END IF;

    database_now := clock_timestamp();
    IF (SELECT maintenance_mode FROM orchestration.scheduler_state WHERE singleton) THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'maintenance-mode'; RETURN; END IF;
    IF p_deadline <= database_now THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'deadline-passed'; RETURN; END IF;
    SELECT j.*, t.task_id,t.project_id INTO selected_job
    FROM orchestration.scheduled_jobs j JOIN orchestration.tasks t USING (task_key)
    WHERE j.job_id=p_job AND j.lease_epoch=p_lease_epoch AND j.dispatch_id=p_dispatch
      AND j.provider_id=p_provider AND j.work_version=p_work_revision AND t.task_id=p_task
      AND j.format_version=1 AND j.state=3 AND j.funding=1 AND j.governed
      AND j.lease_expires_at >= p_deadline;
    IF NOT FOUND THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'job-lease-state'; RETURN; END IF;
    SELECT e.event_id,e.job_id,e.job_version,e.event_kind,e.payload INTO STRICT registered_row
    FROM orchestration.clarification_events e WHERE e.job_id=p_job AND e.event_kind=5;
    SELECT e.event_id,e.job_id,e.job_version,e.event_kind,e.payload INTO dispatched_row
    FROM orchestration.clarification_events e WHERE e.job_id=p_job ORDER BY e.job_version DESC LIMIT 1;
    -- Read the real latest row before validation. Do not fall back to an older well-formed event.
    IF NOT FOUND OR dispatched_row.event_kind <> 7 OR
       registered_row.payload->'Id' IS DISTINCT FROM to_jsonb(registered_row.event_id) OR
       registered_row.payload->'JobId' IS DISTINCT FROM to_jsonb(registered_row.job_id) OR
       registered_row.payload->'Version' IS DISTINCT FROM to_jsonb(registered_row.job_version) OR
       registered_row.payload->'Kind' IS DISTINCT FROM to_jsonb(registered_row.event_kind) OR
       dispatched_row.payload->'Id' IS DISTINCT FROM to_jsonb(dispatched_row.event_id) OR
       dispatched_row.payload->'JobId' IS DISTINCT FROM to_jsonb(dispatched_row.job_id) OR
       dispatched_row.payload->'Version' IS DISTINCT FROM to_jsonb(dispatched_row.job_version) OR
       dispatched_row.payload->'Kind' IS DISTINCT FROM to_jsonb(dispatched_row.event_kind)
       THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'dispatch-event'; RETURN; END IF;
    registration := registered_row.payload;
    dispatched := dispatched_row.payload;
    binding := dispatched->'ProviderDispatch';
    base_binding := binding - 'PersonalProviderManagedSubscription'::text;
    IF selected_job.step_key IS NOT NULL THEN
        -- These extension fields are carried by the typed dispatch, not the
        -- enrollment's immutable base tuple. Match each before normalizing.
        IF binding->>'CredentialGeneration' IS DISTINCT FROM selected_job.credential_generation::text OR
           (binding ? 'StableBuildRoute' AND
            (dispatched->'PersonalProviderManagedSubscription' IS DISTINCT FROM 'true'::jsonb OR
             selected_job.credential_generation IS NULL OR
             coalesce(binding->>'StableBuildRoute','') COLLATE "C" !~ '^[a-f0-9]{64}$'))
            THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'typed-binding-extension'; RETURN; END IF;
        base_binding := base_binding - ARRAY['CredentialGeneration','StableBuildRoute']::text[];
    END IF;
    IF dispatched #> '{Inputs,ContextReceipt,SubscriptionBudget}' IS NOT NULL THEN
        IF dispatched->'PersonalProviderManagedSubscription' IS DISTINCT FROM 'true'::jsonb OR
           coalesce(dispatched #>> '{Inputs,ContextReceipt,SubscriptionBudget,ExecutionSeconds}','')
               COLLATE "C" !~ '^[1-9][0-9]{0,2}$' THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'sealed-budget'; RETURN; END IF;
        execution_seconds := (dispatched #>> '{Inputs,ContextReceipt,SubscriptionBudget,ExecutionSeconds}')::integer;
    END IF;
    IF execution_seconds > 900 OR p_deadline > database_now + make_interval(secs => execution_seconds)
        THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'execution-window'; RETURN; END IF;
    IF binding IS NULL OR dispatched->>'Kind' IS DISTINCT FROM '7' OR
       (binding ? 'PersonalProviderManagedSubscription' AND
        (binding->'PersonalProviderManagedSubscription' IS DISTINCT FROM 'true'::jsonb OR
         dispatched->'PersonalProviderManagedSubscription' IS DISTINCT FROM 'true'::jsonb)) OR
       base_binding IS DISTINCT FROM
           jsonb_build_object('Workspace',p_workspace,'Principal',p_principal,
           'Job',p_job,'Dispatch',p_dispatch,'LeaseEpoch',p_lease_epoch,'Provider',p_provider,
           'Model',p_model,'Funding',1,'Qualification',p_qualification,'FundingAuthority',NULL,
            'WorkRevision',p_work_revision,'ReservationDigest',p_reservation_digest) OR
       registration #>> '{Inputs,Authority,Requester}' IS DISTINCT FROM p_principal::text OR
       registration #>> '{Inputs,Authority,Scope,Workspace}' IS DISTINCT FROM p_workspace::text OR
       registration #>> '{Inputs,Authority,Scope,Task}' IS DISTINCT FROM p_task OR
       (dispatched #>> '{Inputs,EngineeringIntent}' IS DISTINCT FROM
        registration #>> '{Inputs,EngineeringIntent}')
       THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,CASE
               WHEN binding IS NULL OR dispatched->>'Kind' IS DISTINCT FROM '7' THEN 'dispatch-binding-missing'
               WHEN registration #>> '{Inputs,Authority,Requester}' IS DISTINCT FROM p_principal::text OR
                    registration #>> '{Inputs,Authority,Scope,Workspace}' IS DISTINCT FROM p_workspace::text OR
                    registration #>> '{Inputs,Authority,Scope,Task}' IS DISTINCT FROM p_task THEN 'registration-scope'
               WHEN dispatched #>> '{Inputs,EngineeringIntent}' IS DISTINCT FROM
                    registration #>> '{Inputs,EngineeringIntent}' THEN 'dispatch-intent'
               ELSE 'dispatch-binding' END; RETURN; END IF;

    SELECT m.revision,m.member_role,m.member_status INTO requester_membership
    FROM orchestration.workspace_membership_events m
    WHERE m.workspace_id=p_workspace AND m.principal_id=p_principal ORDER BY m.revision DESC LIMIT 1;
    IF NOT FOUND OR requester_membership.member_status <> 1 THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'requester-membership'; RETURN; END IF;

    IF selected_job.step_key IS NOT NULL AND selected_job.work_reference NOT LIKE 'v02-stage:%'
        THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'typed-step-reference'; RETURN; END IF;
    IF selected_job.work_reference LIKE 'v02-stage:%' THEN
        stage_parts := string_to_array(selected_job.work_reference, ':');
        IF array_length(stage_parts,1) IS DISTINCT FROM 5 OR
           stage_parts[2] COLLATE "C" !~ '^[A-Fa-f0-9]{32}$' OR
           stage_parts[3] COLLATE "C" !~ '^[A-Fa-f0-9]{32}$' OR
           stage_parts[4] COLLATE "C" !~ '^(author|coauthor|review|(author|review)-revision(-[2-8])?)$' OR
           stage_parts[5] COLLATE "C" !~ '^[A-Fa-f0-9]{64}$' THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'stage-reference'; RETURN; END IF;
        parent_job := stage_parts[2]::uuid;
        parent_checkpoint_id := stage_parts[3]::uuid;
        IF parent_job = p_job THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'stage-parent-self'; RETURN; END IF;
        SELECT e.event_id,e.job_id,e.job_version,e.event_kind,e.payload INTO parent_row
        FROM orchestration.clarification_events e WHERE e.job_id=parent_job ORDER BY e.job_version DESC LIMIT 1;
        IF NOT FOUND OR parent_row.event_id IS DISTINCT FROM parent_checkpoint_id OR
           parent_row.payload->'Id' IS DISTINCT FROM to_jsonb(parent_row.event_id) OR
           parent_row.payload->'JobId' IS DISTINCT FROM to_jsonb(parent_row.job_id) OR
           parent_row.payload->'Version' IS DISTINCT FROM to_jsonb(parent_row.job_version) OR
           parent_row.payload->'Kind' IS DISTINCT FROM to_jsonb(parent_row.event_kind)
           THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'parent-checkpoint'; RETURN; END IF;
        parent_checkpoint := parent_row.payload;
        IF
           parent_checkpoint #>> '{Inputs,Authority,Scope,Workspace}' IS DISTINCT FROM p_workspace::text OR
           parent_checkpoint #>> '{Inputs,Authority,Requester}' IS DISTINCT FROM p_principal::text
           THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'parent-scope'; RETURN; END IF;

        IF selected_job.step_key IS NOT NULL THEN
            typed_attempt := dispatched #> '{Inputs,BuildAttempt}';
            typed_stage := CASE WHEN stage_parts[4]='author' THEN 2 WHEN stage_parts[4]='review' THEN 3
                WHEN starts_with(stage_parts[4],'author-revision') THEN 4
                WHEN starts_with(stage_parts[4],'review-revision') THEN 5 ELSE NULL END;
            typed_ordinal := CASE WHEN typed_stage IN (2,3) THEN 0
                ELSE coalesce(substring(stage_parts[4] FROM '-([2-8])$')::integer,1) END;
            typed_state := CASE typed_stage WHEN 2 THEN 3 WHEN 4 THEN 5 ELSE 4 END;
            IF typed_stage IS NULL OR typed_attempt IS NULL OR
               typed_attempt IS DISTINCT FROM registration #> '{Inputs,BuildAttempt}' OR
               typed_attempt->'Run' IS DISTINCT FROM to_jsonb(parent_job) OR
               typed_attempt->'Stage' IS DISTINCT FROM to_jsonb(typed_stage) OR
               typed_attempt->'Ordinal' IS DISTINCT FROM to_jsonb(typed_ordinal) OR
               typed_attempt->'Number' IS DISTINCT FROM to_jsonb(selected_job.attempt) OR
               typed_attempt->>'InputDigest' IS DISTINCT FROM stage_parts[5] OR
               selected_job.step_key IS DISTINCT FROM concat_ws(':',stage_parts[2],typed_stage,typed_ordinal) OR
               selected_job.dispatched_at IS NULL OR
               binding->>'StableBuildRoute' IS DISTINCT FROM parent_checkpoint #>> '{Inputs,EngineeringIntent,StableRouteVersion}' OR
               NOT EXISTS (
                   SELECT FROM orchestration.engineering_runs r
                   JOIN orchestration.engineering_run_intents i USING (run_id)
                   JOIN orchestration.engineering_task_heads h ON h.workspace_id=i.workspace_id AND h.task_key=selected_job.task_key
                   WHERE r.run_id=parent_job AND h.run_id=parent_job AND i.workspace_id=p_workspace AND
                     r.policy_digest IS NOT NULL AND r.state=typed_state AND r.stage=typed_stage AND r.stage_ordinal=typed_ordinal
               ) OR EXISTS (
                   SELECT FROM orchestration.engineering_revocations e WHERE e.revoked_at<=database_now AND
                     ((e.scope_kind=1 AND e.scope_id='installation') OR
                      (e.scope_kind=2 AND e.scope_id=p_provider) OR
                      (e.scope_kind=3 AND e.scope_id=selected_job.credential_generation::text) OR
                      (e.scope_kind=4 AND e.scope_id=parent_checkpoint #>> '{Inputs,EngineeringIntent,Intent,Project}') OR
                      (e.scope_kind=5 AND e.scope_id=p_principal::text) OR
                      (e.scope_kind=6 AND e.scope_id=parent_job::text))
               ) THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,CASE
                   WHEN typed_stage IS NULL OR typed_attempt IS NULL OR
                        typed_attempt IS DISTINCT FROM registration #> '{Inputs,BuildAttempt}' THEN 'typed-attempt-shape'
                   WHEN typed_attempt->'Run' IS DISTINCT FROM to_jsonb(parent_job) OR
                        typed_attempt->'Stage' IS DISTINCT FROM to_jsonb(typed_stage) OR
                        typed_attempt->'Ordinal' IS DISTINCT FROM to_jsonb(typed_ordinal) THEN 'typed-attempt-stage'
                   WHEN typed_attempt->'Number' IS DISTINCT FROM to_jsonb(selected_job.attempt) THEN 'typed-attempt-number'
                   WHEN typed_attempt->>'InputDigest' IS DISTINCT FROM stage_parts[5] THEN 'typed-attempt-input'
                   WHEN selected_job.step_key IS DISTINCT FROM concat_ws(':',stage_parts[2],typed_stage,typed_ordinal) THEN 'typed-step-key'
                   WHEN selected_job.dispatched_at IS NULL THEN 'typed-dispatch-time'
                   WHEN binding->>'StableBuildRoute' IS DISTINCT FROM parent_checkpoint #>> '{Inputs,EngineeringIntent,StableRouteVersion}'
                        THEN 'stable-build-route'
                   WHEN NOT EXISTS (
                       SELECT FROM orchestration.engineering_runs r
                       JOIN orchestration.engineering_run_intents i USING (run_id)
                       JOIN orchestration.engineering_task_heads h ON h.workspace_id=i.workspace_id AND h.task_key=selected_job.task_key
                       WHERE r.run_id=parent_job AND h.run_id=parent_job AND i.workspace_id=p_workspace AND
                         r.policy_digest IS NOT NULL AND r.state=typed_state AND r.stage=typed_stage AND r.stage_ordinal=typed_ordinal
                   ) THEN 'run-stage'
                   ELSE 'revoked' END; RETURN; END IF;
        ELSIF EXISTS (
            SELECT FROM orchestration.engineering_runs r
            WHERE r.run_id=parent_job AND r.state=11 AND r.blocked_reason=1
        ) THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'run-blocked'; RETURN; END IF;

        -- Only a personal subscription checkpoint can select an earlier attempt.
        -- Verify the exact old effect and its holds under the scheduler lock already held above.
        recovery := parent_checkpoint #> '{Inputs,EngineeringIntent,AuthorRecovery}';
        IF recovery IS NOT NULL THEN
            previous_qualification := coalesce(recovery->>'PreviousQualification',p_qualification);
            IF jsonb_typeof(recovery) IS DISTINCT FROM 'object' OR
               coalesce(recovery->>'PermitSha256','') COLLATE "C" !~ '^[A-Fa-f0-9]{64}$' OR
               (recovery ? 'PreviousQualification' AND (
                   jsonb_typeof(recovery->'PreviousQualification') IS DISTINCT FROM 'string' OR
                   previous_qualification COLLATE "C" !~ '^[A-Fa-f0-9]{64}$' OR previous_qualification=p_qualification)) OR
               recovery->>'Job' IS NULL OR recovery->>'Dispatch' IS NULL OR
               dispatched->'PersonalProviderManagedSubscription' IS DISTINCT FROM 'true'::jsonb OR
               parent_checkpoint #> '{Inputs,StageGraph,ProviderManagedSubscriptionCompute}' IS DISTINCT FROM 'true'::jsonb OR
               NOT EXISTS (
                   SELECT FROM orchestration.scheduled_jobs prior
                   JOIN LATERAL (
                       SELECT e.payload FROM orchestration.clarification_events e
                       WHERE e.job_id=prior.job_id ORDER BY e.job_version DESC LIMIT 1
                   ) old_dispatch ON true
                   WHERE prior.job_id=(recovery->>'Job')::uuid AND prior.job_id<>p_job
                     AND prior.dispatch_id=(recovery->>'Dispatch')::uuid AND prior.dispatch_id<>p_dispatch
                     AND prior.task_key=selected_job.task_key AND prior.provider_id=p_provider
                     AND prior.work_version=p_work_revision AND prior.funding=1 AND prior.governed
                     AND prior.state=4 AND prior.reason=10 AND NOT prior.terminal_confirmed
                     AND prior.claims=1 AND prior.lease_epoch=1 AND prior.lease_expires_at<=database_now
                     AND split_part(prior.work_reference,':',1)='v02-stage'
                     AND split_part(prior.work_reference,':',2)=replace(parent_job::text,'-','')
                     AND split_part(prior.work_reference,':',3)<>stage_parts[3]
                     AND split_part(prior.work_reference,':',4)='author'
                     AND (stage_parts[4]<>'author' OR split_part(prior.work_reference,':',5)=stage_parts[5])
                     AND old_dispatch.payload->'PersonalProviderManagedSubscription'='true'::jsonb
                     AND old_dispatch.payload#>>'{ProviderDispatch,Dispatch}'=prior.dispatch_id::text
                     AND old_dispatch.payload#>>'{ProviderDispatch,Job}'=prior.job_id::text
                     AND old_dispatch.payload#>>'{ProviderDispatch,Workspace}'=p_workspace::text
                     AND old_dispatch.payload#>>'{ProviderDispatch,Principal}'=p_principal::text
                     AND old_dispatch.payload#>>'{ProviderDispatch,Provider}'=p_provider
                     AND old_dispatch.payload#>>'{ProviderDispatch,Model}'=p_model
                     AND old_dispatch.payload#>>'{ProviderDispatch,Qualification}'=previous_qualification
                     AND coalesce(old_dispatch.payload->'RetainsEngineeringOutput','false'::jsonb)='false'::jsonb
                     AND (previous_qualification=p_qualification OR EXISTS (
                         SELECT 1 FROM orchestration.clarification_events original_checkpoint
                         WHERE original_checkpoint.job_id=parent_job
                           AND replace(original_checkpoint.event_id::text,'-','')=split_part(prior.work_reference,':',3)
                           AND original_checkpoint.job_version<parent_row.job_version
                           AND original_checkpoint.payload#>>'{Inputs,EngineeringIntent,RouteVersion}'=previous_qualification))
                     AND NOT EXISTS (
                         SELECT FROM accounting.settlement_events e
                         WHERE e.job_id=prior.job_id AND (e.terminal_confirmed OR EXISTS (
                             SELECT FROM jsonb_array_elements(e.observations) observation
                             WHERE observation->>'Amount' IS NOT NULL AND
                                (observation#>>'{Resource,Kind}' IS DISTINCT FROM '11' OR observation->>'Amount'<>'0')))
                     )
                     AND NOT EXISTS (
                         SELECT FROM accounting.resource_reservations r
                         WHERE r.job_id=prior.job_id AND r.lease_epoch=prior.lease_epoch
                           AND (r.held_amount<>r.reserved_amount OR r.actual_amount IS NOT NULL)
                     )
                     AND 4=(SELECT count(DISTINCT (a.scope,a.resource_kind))
                         FROM accounting.resource_reservations r JOIN accounting.capacity_accounts a USING(account_id)
                         WHERE r.job_id=prior.job_id AND r.lease_epoch=prior.lease_epoch
                           AND (a.scope=0 OR a.scope=1 AND a.scope_id=p_provider)
                           AND (a.resource_kind=9 AND r.held_amount=1 OR a.resource_kind=5 AND r.held_amount=(
                               SELECT (resource->>'Amount')::numeric FROM jsonb_array_elements(prior.resource_bounds) resource
                               WHERE resource#>>'{Resource,Kind}'='5')))
               ) THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'author-recovery'; RETURN; END IF;
        END IF;
    END IF;

    -- Read only the requested source task and its relevant mappings. A foreign/duplicate task
    -- is denied rather than silently falling through as a direct task.
    FOR source_row IN
        SELECT s.workspace_id,s.connection_id,s.container_id,t.task,s.payload
        FROM orchestration.work_sources s CROSS JOIN LATERAL jsonb_array_elements(s.payload->'Tasks') t(task)
        WHERE s.payload->'Tasks' @> jsonb_build_array(jsonb_build_object('Id',p_task))
          AND t.task->>'Id'=p_task LIMIT 2
    LOOP
        IF source IS NOT NULL OR source_row.workspace_id <> p_workspace OR
           source_row.payload#>'{Registration,Key}' IS DISTINCT FROM
               jsonb_build_object('Workspace',p_workspace,'Connection',source_row.connection_id,'Container',source_row.container_id)
           OR source_row.task->'Source' IS DISTINCT FROM source_row.payload#>'{Registration,Key}'
           THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'source-task'; RETURN; END IF;
        source := jsonb_build_object('Registration',source_row.payload->'Registration',
            'Checkpoint',source_row.payload->'Checkpoint','Tasks',jsonb_build_array(source_row.task),
            'Mappings',coalesce((SELECT jsonb_agg(x.mapping) FROM jsonb_array_elements(source_row.payload->'Mappings') x(mapping)
                WHERE (source_row.task#>'{Issue,Assignees}') ? (x.mapping->>'Account')),'[]'::jsonb),
            'History','[]'::jsonb,'MappingVersion',source_row.payload->'MappingVersion',
            'Enabled',coalesce(source_row.payload->'Enabled','true'::jsonb));
    END LOOP;

    SELECT coalesce(jsonb_agg(jsonb_build_object('Workspace',p_workspace,'Principal',member_id,
        'Revision',m.revision,'Role',m.member_role,'Status',m.member_status)),'[]'::jsonb)
      INTO members
    FROM (
        SELECT p_principal AS member_id
        UNION SELECT (x.mapping->>'Principal')::uuid FROM jsonb_array_elements(source->'Mappings') x(mapping)
        UNION SELECT (source#>>'{Tasks,0,Assignment,Owner}')::uuid
        UNION SELECT (source#>>'{Tasks,0,Assignment,Delegate}')::uuid
    ) principals
    CROSS JOIN LATERAL (
        SELECT e.revision,e.member_role,e.member_status FROM orchestration.workspace_membership_events e
        WHERE e.workspace_id=p_workspace AND e.principal_id=principals.member_id ORDER BY e.revision DESC LIMIT 1
    ) m;

    -- Re-read the saved intent, live project membership/profile and immutable source after
    -- taking the same lock as their mutation paths. Do not select or return the saved prompt.
    FOR candidate_intent IN SELECT binding_intent FROM (VALUES
        (registration#>'{Inputs,EngineeringIntent}'),(parent_checkpoint#>'{Inputs,EngineeringIntent}')
    ) bindings(binding_intent) WHERE jsonb_typeof(binding_intent)='object'
    LOOP
        intent := candidate_intent->'Intent';
        baseline := candidate_intent->'Source';
        IF intent->>'Workspace' IS DISTINCT FROM p_workspace::text OR
           intent->>'Principal' IS DISTINCT FROM p_principal::text OR intent->>'Task' IS DISTINCT FROM p_task OR
           intent->>'TaskRevision' IS DISTINCT FROM p_work_revision OR
           baseline->>'Workspace' IS DISTINCT FROM p_workspace::text OR
           baseline->>'Run' IS DISTINCT FROM intent->>'Run' OR
           baseline->>'Repository' IS DISTINCT FROM intent#>>'{Policy,Repository}' OR
           baseline->>'SourcePolicy' IS DISTINCT FROM intent#>>'{Policy,SourcePolicy}' OR
           ((intent->>'Imported')::boolean AND
             (source IS NULL OR source#>'{Registration,Key}' IS DISTINCT FROM intent#>'{Policy,WorkSource}')) OR
           NOT EXISTS (
               SELECT FROM orchestration.engineering_projects p
               WHERE p.workspace_id=p_workspace AND p.project_id=(intent->>'Project')::uuid AND
                  (p.owner_id=p_principal OR (p.visibility=1 AND
                    (requester_membership.member_role=1 OR EXISTS (
                       SELECT FROM (SELECT e.active,e.workspace_revision
                           FROM orchestration.engineering_project_membership_events e
                           WHERE e.workspace_id=p_workspace AND e.project_id=p.project_id AND e.principal_id=p_principal
                           ORDER BY e.revision DESC LIMIT 1) m
                       WHERE m.active AND m.workspace_revision=requester_membership.revision
                    ))))
           ) OR NOT EXISTS (
               SELECT FROM (SELECT c.revision,c.policy_id,c.policy_digest FROM orchestration.engineering_code_profiles c
                            WHERE c.workspace_id=p_workspace AND c.project_id=(intent->>'Project')::uuid
                              AND c.profile_id=(intent->>'Profile')::uuid ORDER BY c.revision DESC LIMIT 1) profile
               WHERE profile.revision=(intent->>'ProfileRevision')::bigint AND
                     profile.policy_id=(intent#>>'{Policy,Binding,Policy}')::uuid AND
                     profile.policy_digest=intent#>>'{Policy,Binding,Revision}'
           ) OR NOT EXISTS (
               SELECT FROM orchestration.engineering_run_intents i
               JOIN orchestration.engineering_source_baselines s ON i.run_id=s.run_id
               WHERE i.workspace_id=p_workspace AND s.workspace_id=p_workspace AND i.principal_id=p_principal
                 AND i.operation_id=(intent->>'Operation')::uuid AND i.project_id=(intent->>'Project')::uuid
                 AND i.profile_id=(intent->>'Profile')::uuid AND i.profile_revision=(intent->>'ProfileRevision')::bigint
                 AND i.task_id::text=p_task AND i.task_revision=p_work_revision AND i.run_id=(intent->>'Run')::uuid
                 AND i.mode=(intent->>'Mode')::smallint AND (i.prompt IS NULL)=(intent->>'Imported')::boolean
                 AND i.repository_id=(intent#>>'{Policy,Repository}')::uuid AND i.source_kind=intent#>>'{Policy,SourceKind}'
                 AND i.source_policy=intent#>>'{Policy,SourcePolicy}' AND i.execution_policy=intent#>>'{Policy,ExecutionPolicy}'
                 AND i.request_digest=intent->>'RequestDigest' AND s.repository_id=(baseline->>'Repository')::uuid
                 AND s.source_policy=baseline->>'SourcePolicy' AND s.artifact_digest=baseline->>'Digest'
           ) THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'engineering-intent'; RETURN; END IF;
    END LOOP;
    SELECT e.payload INTO enrollment FROM accounting.member_credit_events e
    WHERE e.payload->>'Workspace'=p_workspace::text AND e.payload->>'Member'=p_principal::text
      AND e.payload#>>'{Command,Change}'='0';
    IF enrollment IS NULL THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'member-enrollment'; RETURN; END IF;
    SELECT jsonb_build_object('Id',a.account_id,'Scope',a.scope,'ScopeId',a.scope_id,
               'Resource',jsonb_build_object('Kind',a.resource_kind,'Currency',a.currency,'QuotaWindow',a.quota_window),
               'Limit',a.capacity,'InitialConsumed',a.initial_consumed,'StartsAt',a.starts_at,
               'EndsAt',a.ends_at,'TaskProjectId',a.task_project_id),
           jsonb_build_object('JobId',p_job,'Epoch',p_lease_epoch,'AccountId',a.account_id,
               'Reserved',rr.reserved_amount,'Held',rr.held_amount,'Actual',rr.actual_amount)
      INTO allowance, allowance_hold
    FROM accounting.resource_reservations rr JOIN accounting.capacity_accounts a USING (account_id)
    WHERE rr.job_id=p_job AND rr.lease_epoch=p_lease_epoch AND rr.account_id=(enrollment#>>'{Command,Operation}')::uuid;
    IF NOT FOUND THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'member-allowance'; RETURN; END IF;
    SELECT jsonb_build_object('MaximumWords',c.maximum_words,'MaximumSerializedBytes',c.maximum_serialized_bytes)
      INTO deployment_ceiling
    FROM orchestration.subscription_input_ceiling_events c
    WHERE c.deployment_id=p_deployment AND c.provider_ref=p_provider ORDER BY c.revision DESC LIMIT 1;

    -- Project current rows with the same typed fields used by ReadProviderPolicy.
    -- The caller still executes the domain routing and tighten-only predicates.
    SELECT jsonb_build_object('Workspace',p_workspace,'Revision',p.revision,'Operation',p.operation_id,
            'AllowedProviderRefs',p.allowed_providers,'InstallationRevision',p.installation_revision,
            'InheritsProviderEligibility',coalesce(p.inherits_provider_eligibility,false),
            'SubscriptionInputLimitOverrides',coalesce(p.subscription_input_limits->'Overrides','[]'::jsonb),
            'RoutingLimit',CASE WHEN l.model_refs IS NOT NULL THEN
                jsonb_build_object('ModelRevisionRefs',l.model_refs,'MaximumFallbacks',l.maximum_fallbacks,
                                   'FundingClasses',l.funding_classes) ELSE NULL END)
      INTO workspace_policy
    FROM orchestration.workspace_provider_policy_events p
    LEFT JOIN orchestration.workspace_routing_policy_limits l USING (workspace_id,revision)
    WHERE p.workspace_id=p_workspace ORDER BY p.revision DESC LIMIT 1;

    FOR projection IN
        SELECT j.*,t.task_id,t.project_id FROM orchestration.scheduled_jobs j JOIN orchestration.tasks t USING (task_key)
        WHERE j.job_id IN (p_job,parent_job) AND j.format_version=1
    LOOP
        projected_job := jsonb_build_object('Work',jsonb_build_object('Id',projection.job_id,
            'ProviderId',projection.provider_id,'TaskId',projection.task_id,'ProjectId',projection.project_id,
            'WorkReference',projection.work_reference,'WorkVersion',projection.work_version,'Funding',projection.funding,
            'Resources',projection.resource_bounds,'EligibleAt',projection.requested_eligible_at,
            'Priority',projection.priority,'MaximumClaims',projection.maximum_claims),
            'State',projection.state,'EnqueuedAt',projection.enqueued_at,'EligibleAt',projection.eligible_at,
            'Claims',projection.claims,'Version',projection.version,
            'Lease',CASE WHEN projection.lease_owner IS NOT NULL THEN jsonb_build_object('JobId',projection.job_id,
                'WorkerId',projection.lease_owner,'Token',projection.lease_token,'Epoch',projection.lease_epoch) ELSE NULL END,
            'LeaseExpiresAt',projection.lease_expires_at,'DispatchId',projection.dispatch_id,
            'TerminalConfirmed',projection.terminal_confirmed,'Reason',projection.reason,'Governed',projection.governed);
        IF projection.job_id=p_job THEN job_evidence := projected_job;
        ELSE parent_evidence := projected_job; END IF;
    END LOOP;
    IF job_evidence IS NULL OR (parent_job IS NOT NULL AND parent_evidence IS NULL) THEN RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
            p_workspace,p_job,p_dispatch,'projection-evidence'; RETURN; END IF;
    evidence := jsonb_build_object('Authority',jsonb_build_object('Job',job_evidence,
        'Registered',registration,'Latest',dispatched,'Parent',parent_evidence,'ParentCheckpoint',parent_checkpoint,
        'Members',members,'TaskSource',source,'WorkspaceUsesCredit',true,
        'Enrollment',enrollment,'Allowance',allowance,'AllowanceHold',allowance_hold,'ProviderPolicy',workspace_policy),
        'DeploymentCeiling',deployment_ceiling);
    IF recovery IS NOT NULL THEN
        evidence := evidence || jsonb_build_object('VerifiedAuthorRecovery',recovery);
    END IF;
    -- Scope-only audit. Never record prompt, credential, epoch nonce, or evidence payload.
    RAISE LOG 'subscription_sender_authority granted for workspace %, job %, dispatch %', p_workspace,p_job,p_dispatch;
    RETURN NEXT;
EXCEPTION WHEN NO_DATA_FOUND OR TOO_MANY_ROWS OR INVALID_TEXT_REPRESENTATION OR NUMERIC_VALUE_OUT_OF_RANGE THEN
    RAISE LOG 'subscription_sender_authority refused for workspace %, job %, dispatch %: reason=%',
        p_workspace,p_job,p_dispatch,'evidence-' || lower(SQLSTATE);
    RETURN;
END
$sender$;
