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
