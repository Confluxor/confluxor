CREATE SCHEMA orchestration;
CREATE SCHEMA accounting;
CREATE TABLE orchestration.scheduled_jobs (
    job_id uuid, dispatch_id uuid, state integer, reason integer, governed boolean, claims integer,
    terminal_confirmed boolean, lease_expires_at timestamptz, lease_epoch bigint, provider_id text, resource_bounds jsonb
);
CREATE TABLE orchestration.clarification_events (job_id uuid, job_version bigint, payload jsonb);
CREATE TABLE accounting.settlement_events (job_id uuid, terminal_confirmed boolean, observations jsonb);
CREATE TABLE accounting.resource_reservations (
    job_id uuid, lease_epoch bigint, account_id integer, held_amount numeric, reserved_amount numeric, actual_amount numeric
);
CREATE TABLE accounting.capacity_accounts (account_id integer, scope integer, scope_id text, resource_kind integer);

CREATE FUNCTION orchestration.may_handoff(uuid, uuid) RETURNS boolean LANGUAGE sql AS $$
/* production predicate */
$$;
CREATE FUNCTION orchestration.expect(expected boolean, label text) RETURNS text LANGUAGE plpgsql AS $$
BEGIN
    IF orchestration.may_handoff('00000000-0000-0000-0000-000000000001',
                                 '00000000-0000-0000-0000-000000000002') IS DISTINCT FROM expected THEN
        RAISE EXCEPTION 'Unexpected Worker handoff decision: %', label;
    END IF;
    RETURN 'PASS ' || label;
END
$$;

INSERT INTO orchestration.scheduled_jobs VALUES (
    '00000000-0000-0000-0000-000000000001','00000000-0000-0000-0000-000000000002',
    4,10,true,1,false,clock_timestamp()-interval '1 second',1,'fixture','[{"Resource":{"Kind":5},"Amount":1024}]'
);
INSERT INTO orchestration.clarification_events
SELECT job_id, 1, jsonb_build_object('PersonalProviderManagedSubscription', true,
    'ProviderDispatch', jsonb_build_object('Dispatch', dispatch_id))
FROM orchestration.scheduled_jobs;
INSERT INTO accounting.capacity_accounts VALUES (1,0,NULL,9),(2,1,'fixture',9),(3,0,NULL,5),(4,1,'fixture',5);
INSERT INTO accounting.resource_reservations
SELECT job_id, lease_epoch, account_id, amount, amount, NULL
FROM orchestration.scheduled_jobs CROSS JOIN (VALUES (1,1),(2,1),(3,1024),(4,1024)) reservations(account_id,amount);
SELECT orchestration.expect(true, 'expired unknown author with exact original holds');
INSERT INTO accounting.settlement_events SELECT job_id,false,'[{"Resource":{"Kind":11},"Amount":0}]'
FROM orchestration.scheduled_jobs;
SELECT orchestration.expect(true, 'zero allowance bookkeeping is not observed provider usage');

BEGIN;
UPDATE accounting.settlement_events SET observations='[{"Resource":{"Kind":5},"Amount":7}]';
SELECT orchestration.expect(false, 'late observed output blocks Worker handoff');
ROLLBACK;

BEGIN;
INSERT INTO orchestration.clarification_events SELECT job_id,2,payload || '{"RetainsEngineeringOutput":true}'
FROM orchestration.clarification_events;
SELECT orchestration.expect(false, 'latest retained engineering output blocks Worker handoff');
ROLLBACK;

BEGIN;
UPDATE accounting.resource_reservations SET held_amount=1,reserved_amount=1 WHERE account_id=4;
SELECT orchestration.expect(false, 'partial provider output reservation blocks Worker handoff');
ROLLBACK;

BEGIN;
UPDATE accounting.capacity_accounts SET scope_id='other' WHERE account_id=2;
SELECT orchestration.expect(false, 'wrong provider concurrency account blocks Worker handoff');
ROLLBACK;
