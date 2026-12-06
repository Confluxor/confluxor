# Private recovery runbooks

Use an authorised private recovery window and retain timestamps, candidate
version, redacted errors, integrity digests and before/after state counts.
Obtain separate approval for live credentials, production actions,
replacement of existing state or rollback to older artifacts.

## Local management queue

1. Pause submissions and stop the supervisor. Confirm that the original
   worker has exited and that no replacement owns the state directory.
2. Preserve a restricted copy of the entire state directory, including
   unpublished temporary files, along with the binary/configuration versions
   and filesystem permissions. Keep the original offline if recovery is
   needed. Temporary files are evidence. They confer no acknowledgement.
3. For normal restart, use the same canonical state path and capacity. For a
   damaged snapshot, select the last validated `tasks-v1.json` from a
   quiesced backup and restore it into a fresh mode 0700 local directory
   owned by the same service identity. Retain the incident copy. If no
   valid snapshot exists, hold admission pending an operator decision.
4. Rehearse startup in an isolated environment and verify readiness and
   known pending/completed IDs. For an ambiguous admission, look up the
   original ID and repeat the same PUT only after validating restored state
   and its cutoff. A stale backup may omit an acknowledged task. Reconcile
   IDs newer than the backup cutoff before resuming, and record any loss.
5. If storage fails again, stop and preserve evidence. Check capacity,
   ownership, free space, the local filesystem and its write/rename behavior.
   Run the synthetic queue fixture before expanding acceptance. A normal
   close/reopen provides limited evidence about crash and power-loss behavior.

## PostgreSQL and uncertain work

1. Stop admission and dispatch. Identify the intended database lineage and
   verify environment, roles, credentials and transport before connecting
   under separately granted authority. Use the existing
   [portable database operations procedure](portable-postgresql.md) and
   [backup/recovery reference](../../scripts/postgresql/README.md).
2. Preserve the database and history for investigation. Restore a
   timestamped backup into an isolated database with separate roles and
   credentials. Verify history, immutable migration hashes, role separation
   and representative state and usage totals. Establish the backup cutoff.
3. Compare each uncertain invocation, lease and reservation with durable
   intent, usage and completion evidence. An expired pre-dispatch fenced
   lease can follow B's recovery rules. Hold ambiguous dispatch for
   reconciliation of the original invocation. A provider timeout or a
   missing acknowledgement does not establish zero usage or grant a retry.
4. Record recovery point, measured recovery time and unresolved operations.
   Rehearse against disposable databases before requesting production
   cutover. Stop if the backup, schema, identity or control cannot be
   established. [B scheduling operations](../implementation/milestone-b.md)

## Release and enforcement recovery

Suspend merge and distribution if checks, rules or attestations drift.
Preserve the current config and trusted evidence privately. Compare the
deployed state to the last approved ruleset and exact source. Revoke affected
publisher credentials only through an authorised operator process. Recheck
the private smoke matrix before resuming. For an artifact rollback use a
previously accepted digest, confirm compatibility with persisted schema and
data, and verify recovery in isolation. Historical migration SQL remains
immutable. Restore or cut over only with an approved recovery point and
operator authority.

## T07 pilot control sequence (offline rehearsal verified)

Only trusted server composition controls workflow stops. They never replace current
membership, exact-revision approval, funding or containment checks. The startup
settings are `ORCHESTRIX_MANAGEMENT_ADMISSION`, `ORCHESTRIX_MANAGEMENT_DISPATCH` and
`ORCHESTRIX_MANAGEMENT_PUBLICATION` (`enabled`/`disabled`), plus the explicit
`ORCHESTRIX_MANAGEMENT_DISABLED_PROVIDERS` list. Live environment changes require a
supervised restart; editing a shell variable does not change an already-running service.

1. To drain, stop new admission while allowing already acknowledged work to finish
   and settle. Track waiting work separately; do not invent missing answers to drain it.
2. To freeze new effects, stop dispatch and publication. Wait for bounded in-flight
   operations to return/cancel and collect durable outcome evidence. A stop cannot
   undo an external effect already started or prove zero provider consumption.
3. Keep pending questions, work/dedup identities, leases, reservations, publication
   claims and receipts. Do not delete a claim or clear a reservation to make the
   dashboard look empty. Record any unreconciled effects before backup.
4. Quiesce writes before a consistent database/artifact backup. Record exact source,
   configuration, migration lineage/checksums, backup cutoff and artifact digests.
   Encrypt real backups using an approved maintained mechanism and separate key
   authority; local plaintext synthetic fixtures do not establish this live control.
5. Restore to an isolated database and private candidate-artifact root, using separate
   credentials and no provider/publication egress. Verify identities, scoped questions,
   decisions, deduplication, ledger totals and candidate hashes before reconnecting.
6. Recheck current membership and source/repository authority after restore. A backup
   cannot reinstate a revoked grant or authorize a duplicate uncertain effect. Keep
   publishing disabled until the original stable key and remote state reconcile.
   In the V05 candidate, an authorized original reviewer can retrieve an existing
   receipt while publication is stopped. Once the operator permits publisher access,
   run `candidate reconcile TASK RUN DIGEST` in the engineer CLI to look up an
   already claimed draft. A missing receipt and no matching PR require continued
   investigation. [Claim recovery](../implementation/milestone-t05.md#claim-exists-but-no-matching-pull-request-is-visible).
7. Roll back binaries only to a reviewed immutable artifact compatible with the
   restored schema. Do not roll back migration checksums or automatically drop new
   schema. If compatibility is unproven, hold the service and investigate.

No production restore, credential change or infrastructure mutation is authorized
by this runbook. The T07 evidence records only executed disposable resources.

### V02 engineering stages

After worker interruption, reopen the same private artifact store, catalog revision, Git objects and database. An acknowledged author or review result has a distinct dispatch ID, durable settlement and immutable response reference. Verify all three before reuse. An intent without an attributable terminal result retains its uncertain exposure and cannot authorize another invocation. Waiting human questions retain their revision across restart and hold no worker. Never recover a missing output by substituting an earlier run's bytes or approve a changed draft under an old digest.

Workspace administrators can inspect uncertain team executions and apply a matching durable coordinator receipt from the portal, CLI or management API. Missing or conflicting evidence keeps the reservation unresolved. [Operator procedure](../verification/v05-recovery.md)
