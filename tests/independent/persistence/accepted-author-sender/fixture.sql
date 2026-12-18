CREATE SCHEMA fixture;
CREATE SCHEMA orchestration;
CREATE SCHEMA accounting;
CREATE TABLE orchestration.scheduled_jobs (
    job_id uuid, dispatch_id uuid, task_key uuid, provider_id text, work_version text,
    funding int, governed bool, state int, reason int, terminal_confirmed bool,
    claims int, lease_epoch int, lease_expires_at timestamptz, work_reference text, resource_bounds jsonb
);
CREATE TABLE orchestration.clarification_events (job_id uuid, job_version int, payload jsonb);
CREATE TABLE accounting.settlement_events (job_id uuid, terminal_confirmed bool, observations jsonb);
CREATE TABLE accounting.resource_reservations (
    job_id uuid, lease_epoch int, account_id int, reserved_amount numeric, held_amount numeric, actual_amount numeric
);
CREATE TABLE accounting.capacity_accounts (account_id int, scope int, scope_id text, resource_kind int);
CREATE FUNCTION fixture.id(number int) RETURNS uuid LANGUAGE sql IMMUTABLE
AS $$ SELECT lpad(to_hex(number),32,'0')::uuid $$;
INSERT INTO orchestration.scheduled_jobs VALUES
    (fixture.id(1),fixture.id(2),fixture.id(3),'provider','version',1,true,4,10,false,1,1,
      now()-interval '1 minute',
      'v02-stage:00000000000000000000000000000004:00000000000000000000000000000005:author:prompt',
      '[{"Resource":{"Kind":5},"Amount":1024}]');
INSERT INTO orchestration.clarification_events VALUES
    (fixture.id(1),3,jsonb_build_object('PersonalProviderManagedSubscription',true,'ProviderDispatch',
      jsonb_build_object('Dispatch',fixture.id(2),'Job',fixture.id(1),'Workspace',fixture.id(6),
      'Principal',fixture.id(7),'Provider','provider','Model','model','Qualification','qualification')));
INSERT INTO accounting.capacity_accounts VALUES (1,0,NULL,5),(2,1,'provider',5),(3,0,NULL,9),(4,1,'provider',9);
INSERT INTO accounting.resource_reservations
SELECT fixture.id(1),1,account_id,amount,amount,NULL
FROM (VALUES (1,1024),(2,1024),(3,1),(4,1)) AS bounds(account_id,amount);
CREATE FUNCTION fixture.check_recovery(personal bool, old_dispatch uuid, prompt text)
RETURNS SETOF bool LANGUAGE plpgsql AS $body$
DECLARE
    p_job uuid := fixture.id(8);
    p_dispatch uuid := fixture.id(9);
    p_workspace uuid := fixture.id(6);
    p_principal uuid := fixture.id(7);
    p_provider text := 'provider';
    p_model text := 'model';
    p_work_revision text := 'version';
    p_qualification text := 'qualification';
    parent_job uuid := fixture.id(4);
    database_now timestamptz := clock_timestamp();
    stage_parts text[] := ARRAY['v02-stage','00000000000000000000000000000004',
        '00000000000000000000000000000010','author',prompt];
    selected_job record;
    recovery jsonb;
    dispatched jsonb := jsonb_build_object('PersonalProviderManagedSubscription',personal);
    parent_checkpoint jsonb := jsonb_build_object('Inputs',jsonb_build_object(
        'EngineeringIntent',jsonb_build_object('AuthorRecovery',jsonb_build_object(
            'Job',fixture.id(1),'Dispatch',old_dispatch,'PermitSha256',repeat('a',64))),
        'StageGraph',jsonb_build_object('ProviderManagedSubscriptionCompute',true)));
BEGIN
    SELECT fixture.id(3) AS task_key INTO selected_job;
    /* recovery predicate */
    RETURN NEXT true;
END
$body$;
CREATE FUNCTION fixture.verify(expected bool, label text, personal bool DEFAULT true,
    old_dispatch uuid DEFAULT fixture.id(2), prompt text DEFAULT 'prompt')
RETURNS text LANGUAGE plpgsql AS $body$
BEGIN
    IF EXISTS (SELECT * FROM fixture.check_recovery(personal, old_dispatch, prompt)) IS DISTINCT FROM expected THEN
        RAISE EXCEPTION 'Failed: %', label;
    END IF;
    RETURN 'PASS ' || label;
END
$body$;
SELECT fixture.verify(true,'exact prior unresolved author and full holds');
SELECT fixture.verify(false,'managed dispatch denied',false);
SELECT fixture.verify(false,'incorrect original dispatch denied',true,fixture.id(9));
SELECT fixture.verify(false,'changed author prompt denied',true,fixture.id(2),'other');
BEGIN;
UPDATE accounting.resource_reservations SET held_amount=1023 WHERE account_id=2;
SELECT fixture.verify(false,'reduced provider output hold denied');
ROLLBACK;
BEGIN;
INSERT INTO accounting.settlement_events VALUES (fixture.id(1),true,'[]');
SELECT fixture.verify(false,'terminal evidence denies replacement');
ROLLBACK;
BEGIN;
INSERT INTO accounting.settlement_events VALUES (fixture.id(1),false,'[{"Resource":{"Kind":5},"Amount":42}]');
SELECT fixture.verify(false,'measured prior output denies replacement');
ROLLBACK;
BEGIN;
UPDATE accounting.capacity_accounts SET scope_id='other' WHERE account_id=4;
SELECT fixture.verify(false,'wrong provider concurrency account denied');
ROLLBACK;
