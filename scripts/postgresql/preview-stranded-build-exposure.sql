-- Configure confluxor.preview_workspace on the disposable recovery connection.
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;

WITH scope AS (
    SELECT current_setting('confluxor.preview_workspace')::uuid AS workspace_id
), historical AS (
    SELECT j.job_id, j.dispatch_id, j.version, j.lease_epoch, j.funding,
           r.account_id, a.scope, a.resource_kind, r.reserved_amount, r.held_amount, r.actual_amount,
           r.reservation_class, r.settlement_basis
    FROM scope
    JOIN orchestration.scheduled_jobs j ON j.state=4 AND j.step_key IS NULL
    JOIN accounting.resource_reservations r ON r.job_id=j.job_id AND r.lease_epoch=j.lease_epoch
    JOIN accounting.capacity_accounts a ON a.account_id=r.account_id
    WHERE j.governed AND j.dispatch_id IS NOT NULL AND r.held_amount>0
      AND (starts_with(j.work_reference,'v02-stage:') OR j.work_reference='personal-provider-qualification:v1'
           OR EXISTS (SELECT FROM orchestration.engineering_run_intents i
                       WHERE i.run_id=j.job_id AND i.workspace_id=scope.workspace_id AND i.mode=1))
      AND EXISTS (
          SELECT FROM orchestration.clarification_events c
          WHERE c.job_id=j.job_id AND c.event_kind=5
            AND c.payload #>> '{Inputs,Authority,Scope,Workspace}'=scope.workspace_id::text
      )
), proposed AS (
    SELECT *,
           CASE WHEN funding=1 AND actual_amount IS NULL AND settlement_basis IS NULL
                     AND reservation_class=1 AND resource_kind IN (9,10)
                THEN held_amount ELSE 0 END AS occupancy_release,
           CASE WHEN funding=1 AND actual_amount IS NULL AND settlement_basis IS NULL
                     AND reservation_class=2 AND resource_kind IN (4,5,6) AND held_amount=reserved_amount
                THEN held_amount ELSE 0 END AS assumed_token_exposure
    FROM historical
)
SELECT job_id, dispatch_id, version, lease_epoch, account_id, scope, resource_kind,
       held_amount, actual_amount, occupancy_release, assumed_token_exposure,
       held_amount-occupancy_release-assumed_token_exposure AS retained_hold
FROM proposed ORDER BY job_id, account_id;

COMMIT;
