# Orchestrix database and credential identifier transition

The source rebrand can keep the current database purposes and protocol
identifiers. A separate operator-approved migration can introduce these
deployment names after test rehearsal.

| Purpose | Current identity | Proposed identity |
| --- | --- | --- |
| Production database | `engineering_orchestrator` | `orchestrix` |
| Test database | `engineering_orchestrator_test` | `orchestrix_test` |
| Production owner, migrator, runtime | `orchestrator_owner`, `orchestrator_migrator`, `orchestrator_app` | `orchestrix_owner`, `orchestrix_migrator`, `orchestrix_app` |
| Test owner, migrator, runtime | `orchestrator_test_owner`, `orchestrator_test_migrator`, `orchestrator_test` | `orchestrix_test_owner`, `orchestrix_test_migrator`, `orchestrix_test` |
| Keychain service prefix | `engineering-orchestrator.postgresql.` | `orchestrix.postgresql.` |
| Managed recovery root | `~/.engineering-orchestrator` | `~/.orchestrix` for new material after compatibility work |

Current account names equal the login roles for all four credential purposes.
Keep their secrets, store ACLs and test/production separation intact. Historical
backup and rollback tools retain their original paths, formats and hashes.
See the [configuration reference](../configuration.md#postgresql) and
[operator runbook](../../scripts/postgresql/README.md).

## Compatibility conditions

Migrations 1 and 2 are immutable and check `current_database()` and exact
owner/runtime roles. Migration 2 also checks `current_user` in its security
validation. A freshly renamed database cannot run pending migrations 1 or 2.
The current .NET migrator, connection validation and operator tooling also
bind purposes to exact legacy identities. Metadata comments beginning with
`engineering-orchestrator:` act as schema-history markers. Keep them and
the applied migration hashes recognised by the migrator after the rename.

Review the PostgreSQL HBA order, role membership and `SET ROLE` behaviour,
object ownership and ACLs, connection limits, login credentials, backup and
monitoring names, DSNs, and both Swift and native credential retrieval
before cutover. PostgreSQL role rename retains a role's identity but role
authentication still needs proof. PostgreSQL clears MD5 password verifiers
on role rename and exact HBA/Keychain account pairs are name-dependent.
The reference profile requires SCRAM. Verify login with an approved
procedure for every affected role. [PostgreSQL role rename](https://www.postgresql.org/docs/17/sql-alterrole.html)

## Proposed procedure

1. **Plan and authorise.** Inventory the legacy identities and purpose-bound
   consumers. Keep the worker and migrations off production. Obtain separate
   operator approvals for test database and host credential changes. Capture
   and verify backups, recovery scripts, migration history, role and privilege
   state and effective authentication rules in protected storage.
2. **Add explicit profiles before cutover.** A future compatibility change
   should select one exact identity map per deployment and use it in the
   pool, migrator, operator tooling, HBA and credential backend. Both maps
   must keep separate limits and credentials for all four purposes. Explicit
   selection, fail-closed validation and a coordinated HBA switch avoid
   silent fallback. Extend tests under separate approvals for changed
   identity expectations.
3. **Rehearse on an authorised test copy.** For a new database that needs
   migrations 1 or 2, use their exact legacy-purpose names and roles through
   a controlled bootstrap before renaming. For a migrated copy, prove the
   catalog and both hashes, and check for pending work before taking the copy
   offline. A future migration can record or verify the new mapping after
   prerequisites are met. It cannot make already-pending immutable SQL
   compatible with renamed identities.
4. **Cut over test first.** Stop clients and drain connections; database
   rename must run from another database. Validate preconditions and reserved
   names. Coordinate the database and role changes, hardened HBA rules,
   configured credentials and connection profiles inside the maintenance
   window. Prepare new Keychain entries for the exact service/account pairs
   and verify create-only behaviour, authentication and ACLs. Keep old entries
   protected for rollback until explicitly retired.
5. **Validate and retain rollback.** Verify role identities, memberships,
   owners, grants, auth and transport restrictions, history hashes, an isolated
   runtime round trip and cross-environment denial. Preserve evidence and
   original recovery tools. If validation fails, halt and reconcile state
   before restoring the original names, configuration or backup. Production
   requires independent approval and rehearsal. Production's recorded
   unmigrated state requires a specific adoption plan before the immutable SQL
   can be used there.

Protected runbooks, backups, lock files, and references outside the checkout
may still use the original naming. Update those under operator control and
retain the checked rollback path. No identity migration was performed as part
of the foundation work.

## Checkout directory

After the coordinated source rename and review of local IDE, service and
automation paths, leave the checkout and run from its parent:

```bash
cd ~/Documents
test -d EngineeringOrchestrator && test ! -e orchestrix && test ! -L orchestrix &&
  mv EngineeringOrchestrator orchestrix
cd orchestrix
git status --short --branch
```

The operator should stop processes or watchers referring to the old checkout
before moving it. The local origin already uses the `orchestrix` repository
slug. The directory move is independent of database and Keychain identities.
