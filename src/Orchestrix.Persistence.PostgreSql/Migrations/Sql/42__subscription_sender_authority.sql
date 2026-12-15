CREATE TABLE orchestration.subscription_sender_authority (
    login_role name PRIMARY KEY,
    deployment_id uuid NOT NULL,
    workspace_id uuid NOT NULL,
    provider_ref text NOT NULL CHECK (provider_ref COLLATE "C" ~ '^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$'),
    qualification_sha256 text NOT NULL CHECK (qualification_sha256 COLLATE "C" ~ '^[A-Fa-f0-9]{64}$'),
    authority_epoch uuid NOT NULL CHECK (authority_epoch <> '00000000-0000-0000-0000-000000000000'),
    enabled boolean NOT NULL DEFAULT false
);

REVOKE ALL ON orchestration.subscription_sender_authority FROM PUBLIC;

CREATE FUNCTION orchestration.read_subscription_sender_dispatch(
    p_deployment uuid, p_workspace uuid, p_provider text, p_qualification text,
    p_authority_epoch uuid, p_job uuid, p_lease_epoch bigint, p_dispatch uuid,
    p_principal uuid, p_model text, p_task text, p_work_revision text,
    p_reservation_digest text, p_deadline timestamptz
) RETURNS TABLE (database_now timestamptz, evidence jsonb)
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp
AS $sender$
DECLARE
    selected_job record;
    registration jsonb;
    dispatched jsonb;
    binding jsonb;
    current_member jsonb;
    enrollment jsonb;
    allowance jsonb;
    allowance_hold jsonb;
    deployment_ceiling jsonb;
    workspace_policy jsonb;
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
       ) THEN RETURN; END IF;

    -- Use the same singleton as the scheduler. Do not release this lock before
    -- the restricted caller applies its current C# predicates and starts the effect.
    IF (SELECT format_version FROM orchestration.scheduler_state WHERE singleton FOR UPDATE)
        IS DISTINCT FROM 1::smallint THEN RETURN; END IF;
    IF NOT EXISTS (
        SELECT FROM orchestration.subscription_sender_authority a
        WHERE a.login_role=session_user AND a.enabled AND a.deployment_id=p_deployment
          AND a.workspace_id=p_workspace AND a.provider_ref=p_provider
          AND a.qualification_sha256=p_qualification AND a.authority_epoch=p_authority_epoch
        FOR SHARE
    ) THEN RETURN; END IF;

    database_now := clock_timestamp();
    IF p_deadline <= database_now OR p_deadline > database_now + interval '30 seconds' THEN RETURN; END IF;
    SELECT j.*, t.task_id,t.project_id INTO selected_job
    FROM orchestration.scheduled_jobs j JOIN orchestration.tasks t USING (task_key)
    WHERE j.job_id=p_job AND j.lease_epoch=p_lease_epoch AND j.dispatch_id=p_dispatch
      AND j.provider_id=p_provider AND j.work_version=p_work_revision AND t.task_id=p_task
      AND j.format_version=1 AND j.state=3 AND j.funding=1 AND j.governed
      AND j.lease_expires_at >= p_deadline AND j.work_reference NOT LIKE 'v02-stage:%';
    IF NOT FOUND THEN RETURN; END IF;
    SELECT e.payload INTO STRICT registration
    FROM orchestration.clarification_events e WHERE e.job_id=p_job AND e.event_kind=5;
    SELECT e.payload INTO dispatched FROM orchestration.clarification_events e
    WHERE e.job_id=p_job ORDER BY e.job_version DESC LIMIT 1;
    binding := dispatched->'ProviderDispatch';
    IF binding IS NULL OR dispatched->>'Kind' IS DISTINCT FROM '7' OR
       binding IS DISTINCT FROM jsonb_build_object('Workspace',p_workspace,'Principal',p_principal,
           'Job',p_job,'Dispatch',p_dispatch,'LeaseEpoch',p_lease_epoch,'Provider',p_provider,
           'Model',p_model,'Funding',1,'Qualification',p_qualification,'FundingAuthority',NULL,
           'WorkRevision',p_work_revision,'ReservationDigest',p_reservation_digest) OR
       registration #>> '{Inputs,Authority,Requester}' IS DISTINCT FROM p_principal::text OR
       registration #>> '{Inputs,Authority,Scope,Workspace}' IS DISTINCT FROM p_workspace::text OR
       registration #>> '{Inputs,Authority,Scope,Task}' IS DISTINCT FROM p_task OR
       registration #>> '{Inputs,EngineeringIntent}' IS NOT NULL OR
       dispatched #>> '{Inputs,EngineeringIntent}' IS NOT NULL OR
       EXISTS (SELECT FROM orchestration.work_sources s
               WHERE s.payload->'Tasks' @> jsonb_build_array(jsonb_build_object('Id',p_task)))
       THEN RETURN; END IF;

    SELECT jsonb_build_object('Workspace',p_workspace,'Principal',p_principal,'Revision',m.revision,
               'Role',m.member_role,'Status',m.member_status)
      INTO current_member
    FROM orchestration.workspace_membership_events m
    WHERE m.workspace_id=p_workspace AND m.principal_id=p_principal
    ORDER BY m.revision DESC LIMIT 1;
    IF current_member->>'Status' IS DISTINCT FROM '1' THEN RETURN; END IF;
    SELECT e.payload INTO enrollment FROM accounting.member_credit_events e
    WHERE e.payload->>'Workspace'=p_workspace::text AND e.payload->>'Member'=p_principal::text
      AND e.payload#>>'{Command,Change}'='0';
    IF enrollment IS NULL THEN RETURN; END IF;
    SELECT jsonb_build_object('Id',a.account_id,'Scope',a.scope,'ScopeId',a.scope_id,
               'Resource',jsonb_build_object('Kind',a.resource_kind,'Currency',a.currency,'QuotaWindow',a.quota_window),
               'Limit',a.capacity,'InitialConsumed',a.initial_consumed,'StartsAt',a.starts_at,
               'EndsAt',a.ends_at,'TaskProjectId',a.task_project_id),
           jsonb_build_object('JobId',p_job,'Epoch',p_lease_epoch,'AccountId',a.account_id,
               'Reserved',rr.reserved_amount,'Held',rr.held_amount,'Actual',rr.actual_amount)
      INTO allowance, allowance_hold
    FROM accounting.resource_reservations rr JOIN accounting.capacity_accounts a USING (account_id)
    WHERE rr.job_id=p_job AND rr.lease_epoch=p_lease_epoch AND rr.account_id=(enrollment#>>'{Command,Operation}')::uuid;
    IF NOT FOUND THEN RETURN; END IF;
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

    evidence := jsonb_build_object('Authority',jsonb_build_object(
        'Job',jsonb_build_object('Work',jsonb_build_object('Id',p_job,'ProviderId',p_provider,
            'TaskId',p_task,'ProjectId',selected_job.project_id,'WorkReference',selected_job.work_reference,
            'WorkVersion',p_work_revision,'Funding',selected_job.funding,'Resources',selected_job.resource_bounds,
            'EligibleAt',selected_job.requested_eligible_at,'Priority',selected_job.priority,'MaximumClaims',selected_job.maximum_claims),
            'State',selected_job.state,'EnqueuedAt',selected_job.enqueued_at,'EligibleAt',selected_job.eligible_at,
            'Claims',selected_job.claims,'Version',selected_job.version,
            'Lease',jsonb_build_object('JobId',p_job,'WorkerId',selected_job.lease_owner,'Token',selected_job.lease_token,'Epoch',p_lease_epoch),
            'LeaseExpiresAt',selected_job.lease_expires_at,'DispatchId',p_dispatch,'TerminalConfirmed',selected_job.terminal_confirmed,
            'Reason',selected_job.reason,'Governed',selected_job.governed),
        'Registered',registration,'Latest',dispatched,'Parent',NULL,'ParentCheckpoint',NULL,
        'Members',jsonb_build_array(current_member),'TaskSource',NULL,'WorkspaceUsesCredit',true,
        'Enrollment',enrollment,'Allowance',allowance,'AllowanceHold',allowance_hold,'ProviderPolicy',workspace_policy),
        'DeploymentCeiling',deployment_ceiling);
    -- Scope-only audit. Never record prompt, credential, epoch nonce, or evidence payload.
    RAISE LOG 'subscription_sender_authority granted for workspace %, job %, dispatch %', p_workspace,p_job,p_dispatch;
    RETURN NEXT;
EXCEPTION WHEN NO_DATA_FOUND OR TOO_MANY_ROWS THEN
    RETURN;
END
$sender$;

REVOKE ALL ON FUNCTION orchestration.read_subscription_sender_dispatch(
    uuid,uuid,text,text,uuid,uuid,bigint,uuid,uuid,text,text,text,text,timestamptz) FROM PUBLIC;
