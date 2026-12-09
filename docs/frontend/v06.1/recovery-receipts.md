# Confirmed recovery receipts

Use `GET /api/v1/platform/recovery/receipts` with exactly `workspace`, `job`, `receipt` and `version`. The three identifiers are UUIDs. The version is the original positive pre-settlement case version. The admin portal lookup and `platform recovery-receipt WORKSPACE JOB RECEIPT EXPECTED_VERSION` use the same request. Reading requires a current linked human with `platform:recovery:read`, the activated `installation.recovery.read` grant and current administrative authority for the named workspace.

The exact terminal settlement and registered workspace establish the outcome. The response includes the confirmed receipt, current associated scheduling state and database record time. Absent, uncertain, foreign and withdrawn receipts disclose no record. The delivery journal commits disclosure intent, revalidates exact terminal evidence and current membership under the scheduler boundary, and holds the granted installation and credential epoch through the bounded response handoff.

The read cannot apply a receipt. The existing finance reconciliation command uses its own explicit finance grant and current workspace admin authority and resolves terminal execution evidence at most once per dispatch. Callers can independently inspect that outcome through the exact read after interruption. See [handoff and accounting contracts](backend-contracts.md).

Personal incident summaries still require incident events attributed to the authorized run and individual. Stock incident evaluation retains workspace policies, aggregate measurements, transition state and severity. Its task baseline scopes the comparisons and carries no recipient or exact run attribution. The existing personal unresolved view uses separately attributed run-dispatch evidence.
