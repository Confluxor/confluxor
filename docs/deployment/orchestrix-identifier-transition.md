# Orchestrix database and credential identifier transition

Milestone P validates an explicit production and test identity map.
Existing deployments continue to use the `legacy` map and the current
migration lineage. Fresh PostgreSQL 17 installations can use the
`orchestrix` or `custom` map with an explicit `portableV1` lineage.
Connectable configurations without that selection are rejected before
credential lookup. Live rollout requires separate operator authorisation. [ADR 0018](../adr/0018-portable-composition-and-database-lineage.md)

| Purpose | Legacy identity | Fresh portable identity or transition proposal |
| --- | --- | --- |
| Production database | `engineering_orchestrator` | `orchestrix` |
| Test database | `engineering_orchestrator_test` | `orchestrix_test` |
| Production owner, migrator, runtime | `orchestrator_owner`, `orchestrator_migrator`, `orchestrator_app` | `orchestrix_owner`, `orchestrix_migrator`, `orchestrix_app` |
| Test owner, migrator, runtime | `orchestrator_test_owner`, `orchestrator_test_migrator`, `orchestrator_test` | `orchestrix_test_owner`, `orchestrix_test_migrator`, `orchestrix_test` |
| Keychain service prefix | `engineering-orchestrator.postgresql.` | Future proposal `orchestrix.postgresql.` |
| Managed recovery root | `~/.engineering-orchestrator` | `recovery` under the platform Orchestrix data directory or a configured absolute path |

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
`engineering-orchestrator:` act as schema-history markers. Keep them and the applied migration hashes recognised by the legacy
migrator.

Review the PostgreSQL HBA order, role membership and `SET ROLE` behaviour,
object ownership and ACLs, connection limits, login credentials, backup and
monitoring names, DSNs, and both Swift and native credential retrieval
before cutover. PostgreSQL role rename retains a role's identity but role
authentication still needs proof. PostgreSQL clears MD5 password verifiers
on role rename and exact HBA/Keychain account pairs are name-dependent.
The reference profile requires SCRAM. Verify login with an approved
procedure for every affected role. [PostgreSQL role rename](https://www.postgresql.org/docs/17/sql-alterrole.html)

## Migration lineage decision

| Starting state | Compatible route |
| --- | --- |
| Existing migrated legacy deployments | Keep the legacy map and history. Check real database, login and owner, migration IDs, names, order and both hashes. |
| Existing unmigrated legacy deployments | Inspect the original security boundary and backup. Apply only the pending legacy migrations against the original identities after environment-specific authorisation. |
| Fresh installation with legacy names | Provision explicit least-privilege roles and harden SCRAM and transport. Execute the original catalogue in order. |
| Fresh installation with new or custom names | Use a separately reviewed bootstrap and portable migration catalogue. A fresh portable installation records only migrations actually executed from that catalogue. |
| Existing data moving to new or custom names | Rehearse an offline copy. Prefer creating a verified portable target, then transfer data and validate inheritance, ACLs, sequences, integrity and runtime behaviour. Preserve the original database and its history for rollback. |

The portable catalogue uses a distinct lineage identifier and an
immutable, separately hashed baseline. A trusted bootstrap session validates
the configured identity against login, the actual owner and catalogued
roles before executing SQL. New SQL receives the validated mapping in a
transaction-local, typed input. It verifies identity and grants, quotes
identifiers on the server where SQL requires identifiers, and records the
baseline only after execution. Legacy SQL and historical markers remain
byte-identical. Preserve the advisory lock, transaction and checksum
discipline. Cross-lineage startup fails closed. The loader selects separate embedded resources under the existing
embed rule. The legacy API and tests retain the original catalogue.
See [portable PostgreSQL provisioning](portable-postgresql.md) for test
rollout and [P.2 evidence](../verification/milestone-p2.md) for verification scope.

An in-place rename is a separate option only after pending legacy migrations
have executed and the post-rename validator for renamed legacy history has
been implemented and verified. That validator must recognise the real
legacy rows, check their exact hashes, and prove the new catalog identity
and privileges before any future migration. A rename does not create a
fresh portable-lineage history.

## Operator cutover and rollback

1. Inventory the intended map, dependent consumers and existing migration
   history. Obtain authorisation for the target test copy and the exact
   changes to credentials, roles, HBA and migration state. Capture a protected
   backup and verify its restore before the maintenance window.
2. Rehearse on a separate test copy. Provision distinct production and test
   database, owner NOLOGIN, migrator and least-privilege runtime roles.
   Verify connection limits, ownership, membership, SCRAM and the exact
   transport rule. Remote or container network connections require
   certificate and hostname verification.
3. Validate the selected lineage and both legacy hashes where applicable.
   Run a representative runtime round trip, an isolation-denial check and
   a recovery rehearsal. Preserve role-specific credentials and actual
   migration history associated with each source and destination.
4. Before any cutover, stop clients, drain connections and record the
   recovery decision. Keep the original data, identity map, credential
   entries and verified backups available until acceptance. If verification
   fails, stop new writes, reconcile any uncertain transactions, and restore
   the original configuration and data according to the rehearsed procedure.
   Production needs its own authorisation, rehearsal and rollback window.

## Separately authorised live acceptance

The existing legacy macOS acceptance command may run only after explicit
approval for interactive Keychain access, test migration and test fixtures.
It also observes production authentication and selected metadata. Expect
48 operational security assertions and 11 live persistence groups.

```bash
bash scripts/postgresql/verify-milestone.sh --environment test --authorize CONFIRM_TEST_MIGRATION_AND_FIXTURES --credential-backend native
```

For a separately authorised test runtime with legacy names and approved
remote PostgreSQL 17 credentials, replace the example host and CA path.
Use the explicit password prompt. The command validates the route, SCRAM,
TLS and the reported login/database, with a read-only query.

```bash
PGHOST=postgres.example.invalid PGPORT=5432 PGDATABASE=engineering_orchestrator_test \
PGUSER=orchestrator_test PGSSLMODE=verify-full PGREQUIREAUTH=scram-sha-256 \
PGSSLROOTCERT=/operator/approved/postgres-ca.pem PGCONNECT_TIMEOUT=5 \
psql -X -W -v ON_ERROR_STOP=1 \
  -c 'SELECT current_user, current_database(), ssl FROM pg_catalog.pg_stat_ssl WHERE pid = pg_backend_pid();'
```

Require `orchestrator_test`, `engineering_orchestrator_test` and true TLS.
Repeat on the intended architecture with the application pool once an
authorised remote acceptance harness is available. The `psql` check alone
does not exercise Npgsql, migration locks, role isolation or atomic
repository writes. [PostgreSQL libpq connection parameters](https://www.postgresql.org/docs/17/libpq-connect.html)

## Checkout directory

The approved coordinated source rename is present in commit `1365ce3`.
A checkout folder name is an operator choice and does not alter persisted
identities. The following historical move applies only when the old folder
actually exists; do not repeat it for an already renamed checkout. Review local
IDE, service and automation paths, then leave the checkout and run from its parent:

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
