# Local PostgreSQL security

This document preserves the legacy reference security model. The
[canonical context](../project-context.md) separates its accepted live test scope
from P.2's portable foundations and unverified deployment gates.
[ADR 0020](../adr/0020-cryptographic-agility-and-post-quantum-readiness.md) adds
cryptographic agility without replacing SCRAM, verified TLS, immutable hashes
or the production/test boundary.

The Phase 8.2 reference setup targets a dedicated PostgreSQL 17 cluster on Apple Silicon macOS. The reported manual host runs Homebrew PostgreSQL 17.12 on localhost:5432 with the `/tmp` Unix socket, TLS disabled and SCRAM-SHA-256 password encryption. The repository runbook reproduces the configuration for an explicit maintenance window. [Operator runbook](../../scripts/postgresql/README.md)

| Database | Owning role | Migration login and connection limit | Runtime login and connection limit |
| --- | --- | --- | --- |
| `engineering_orchestrator` | `orchestrator_owner` | `orchestrator_migrator` (3) | `orchestrator_app` (20) |
| `engineering_orchestrator_test` | `orchestrator_test_owner` | `orchestrator_test_migrator` (3) | `orchestrator_test` (10) |

Owners are NOLOGIN. All six roles use NOSUPERUSER, NOCREATEDB, NOCREATEROLE, NOINHERIT, NOREPLICATION and NOBYPASSRLS. Each migrator has one owner membership with `INHERIT FALSE`, `SET TRUE` and `ADMIN FALSE`. Runtime roles have no owner membership. Databases revoke PUBLIC access and grant CONNECT to their migration and runtime logins. PUBLIC privileges on `public` are revoked and runtime has neither database CREATE nor TEMP. Privileges for future application schemas, tables and sequences belong to migrations. PostgreSQL's database owner and cluster superusers retain administrative privileges. [PostgreSQL 17 role membership](https://www.postgresql.org/docs/17/role-membership.html)

The original six rules used trust for ordinary sessions and physical replication across the Unix socket, IPv4 loopback and IPv6 loopback. The hardened policy uses one socket peer rule for the administrator matching the OS identity, six SCRAM rules for the matching database and login pair across the three transports, three explicit physical replication rejections, and three final default-deny rules. Administrative TCP and cross-environment connections are rejected. PostgreSQL applies the first matching rule. Its on-disk parse view and fresh connection probes provide complementary evidence after reload. [PostgreSQL 17 HBA rules](https://www.postgresql.org/docs/17/auth-pg-hba-conf.html)

| Login | macOS Keychain service |
| --- | --- |
| `orchestrator_app` | `engineering-orchestrator.postgresql.app` |
| `orchestrator_migrator` | `engineering-orchestrator.postgresql.migrator` |
| `orchestrator_test` | `engineering-orchestrator.postgresql.test` |
| `orchestrator_test_migrator` | `engineering-orchestrator.postgresql.test-migrator` |

Each login gets an independent 256-bit random password represented as 64 lowercase hexadecimal characters. The provisioner derives a SCRAM verifier from an independent 128-bit salt and 4096 PBKDF2-HMAC-SHA-256 iterations. It computes the stored key as SHA-256 of the HMAC Client Key and the server key as the HMAC Server Key. PostgreSQL accepts the already-formatted verifier. The native Swift helper stores values in the existing macOS Keychain. Pipes keep passwords out of terminal output, command arguments, shell history, environment variables, plaintext files, Git, LLM prompts and script diagnostics. Verifiers are sensitive and are streamed to PostgreSQL as SQL on standard input with session-local logging and activity safeguards. PostgreSQL keeps its verifier in the authentication catalog and may retain it in protected cluster backups and WAL. [PostgreSQL 17 password authentication](https://www.postgresql.org/docs/17/auth-password.html) · [Apple Keychain lookup](https://developer.apple.com/documentation/security/secitemcopymatching(_:_:))

Local, containerised, remote and managed PostgreSQL are deployment targets. The portable CLI implements explicit connection settings while preserving the environment boundaries below. The Npgsql adapter requires verified certificate and hostname for remote connections, SCRAM authentication and loopback for plaintext. Remote provisioning stays operator-controlled and remote acceptance remains pending. [Database portability](platform-portability.md#postgresql-deployment-boundary)

## Isolation limits

- Peer authentication allows processes under the database administrator's macOS identity to connect as that PostgreSQL administrator.
- A login Keychain provides no complete same-user process isolation. Unattended credential retrieval and script interoperability with existing Keychain ACLs remain unverified.
- TLS is disabled for loopback-only use. Network or remote database deployments need their own transport and identity design.
- Production and test have separate databases, roles and passwords within one cluster. A shared superuser, service account, cluster process, storage and backups remain shared trust and failure boundaries.
- Restoring the original HBA file enables insecure trust authentication.
- Agent runtime containment is outstanding. Atomic monetary reservations remain unimplemented, and production coordinated Codex inference remains blocked.

## Application connection boundary

Phase 8.3.1 validates the exact database and login pair for the declared production or test runtime or migration purpose before creating the pool. Every pool uses a password supplied by its caller for that purpose and allows SCRAM-SHA-256 authentication only. The owner roles and administrator are outside the application connection API. The pool password stays out of connection strings. Platform-specific credential retrieval stays with the caller.

TLS must be explicit. `DisableOnLoopback` accepts only a literal loopback IP or `localhost`, which is converted to `127.0.0.1`. `VerifyFull` requires TLS, server certificate validation and hostname verification. Remote deployment requires a trusted CA and a certificate matching the configured host. The client does not use GSS encryption or an SSL trust bypass.

The default maximum pool sizes are 10 for production runtime, 5 for test runtime and 1 for each migration login. PostgreSQL role limits of 20, 10, 3 and 3 respectively apply across all processes, pools and other sessions for the same login. Each pool is individually capped at its role limit. Deployment still needs to allocate the shared role capacity across replicas and operator activity. [Connection configuration and verification scope](../implementation/08.3.1-npgsql-infrastructure.md)

The legacy map and active names are preserved. The explicit `portableV1`
lineage activates an alternative map for a fresh database. It verifies
actual session and role isolation, a clean target or an expected portable
migration stage, ownership, and exact allowlists for runtime privileges.
The runtime can verify the metadata access boundary through the catalogues.
Only the migrator can inspect the applied rows. [Portable lineage](../adr/0019-fresh-portable-postgresql-lineage.md)

## Migration execution boundary

The legacy migrator checks the connected database, database owner and authenticated login before using a database-local advisory lock. It assumes the environment's fixed owner through `SET LOCAL ROLE` inside each transaction. Bootstrap requires apply authorisation, with an additional grant for production. The environment owner controls `metadata` and `metadata.schema_migrations`. Before trusting history, the inspector checks object signatures, rejects non-owner schema and table grants and any column ACL, and verifies that the corresponding runtime role has no effective schema `USAGE` or `CREATE` and no effective table or column privileges. The operator reported live verification of effective privileges and runtime metadata drift rejection on test. The CLI receives a purpose-specific credential over redirected standard input from trusted external composition. [Migration security and recovery](../implementation/08.3.2-migration-infrastructure.md) · [Live evidence](../verification/phase-08.3-live.md)

Migration sessions use purpose-bound pools with ambient transaction enlistment disabled. When lock or transaction state is uncertain, Npgsql clears the owning migration pool before disposal. A missing lock acknowledgement leaves cleanup unconfirmed even after the discard callback succeeds. [Pool and cleanup details](../implementation/08.3.2-migration-infrastructure.md#phase-83411-preflight-correction)

## Security verification modes

The verifier defaults to `--mode provisioning`, which requires both managed databases to be empty. Use explicit `--mode operational` after application schemas, tables or history exist. Both modes enforce the same exact managed names, owners, database and `public` ACLs, roles, memberships and hardened authentication preflight. Both run bounded libpq authentication and privilege probes using credentials supplied from memory through pipes.

Operational mode checks that the generated schema and relation names are absent after rollback and compares selected before-and-after catalog fingerprints in both databases. The comparison covers identity and selected ownership, structure and ACL metadata, with no application row reads. DatabaseMigrator validates migration history, checksums and migration-specific privileges. The operator reported that the Milestone A native run passed all 48 operational security assertions, the test runtime privilege checks and the production metadata comparison. Final test acceptance also passed all 11 live persistence groups. Production remains unmigrated. [Final Milestone A evidence](../verification/milestone-a-final.md)

## Application schema privileges

Migration 1 verifies the database name, effective role and non-login database owner before creating `orchestration`, `accounting` and `observability` under that owner. It revokes all schema privileges from `PUBLIC` and grants only `USAGE` to the environment's matching runtime role. Existing schemas or unexpected non-owner schema ACLs abort the migration. The Phase 8.2 restrictions on `public` and cross-environment connections still apply. [Initial schemas and mappings](../implementation/08.3.3-initial-schemas.md)

PostgreSQL 17 normally grants `PUBLIC EXECUTE` on new routines and `PUBLIC USAGE` on new types and domains. Migration 1 revokes both defaults for objects subsequently created by the effective owner anywhere in the current database. Schema-specific defaults add to the global defaults, so a schema-specific revoke cannot remove these built-in global grants. Explicit schema-specific grants can still add privileges. These defaults do not change existing objects or defaults for other creating roles or databases. Future migrations must explicitly grant only the required table and sequence privileges, routine execution, and type usage where applicable. [PostgreSQL 17 default privileges](https://www.postgresql.org/docs/17/sql-alterdefaultprivileges.html) · [PostgreSQL 17 privileges](https://www.postgresql.org/docs/17/ddl-priv.html)

## Milestone A object access

Migration 2 checks its effective owner, application schema grants and table defaults. Each environment's existing non-login owner owns the new tables and the execution transition trigger. Each runtime gets `SELECT` and `INSERT` on its own projects, tasks, attempts, lifecycle stages, completions, consumption and quota observations. For executions it gets `SELECT`, `INSERT` on the five immutable identity and creation columns, and `UPDATE` only on state, version and completion time. The invoker trigger enforces one-way, versioned transitions and checks the required attempt or settlement rows. Runtime cannot invoke it directly, own, truncate or delete the records, or update evidence. No default CRUD grants or sequences are added. `PUBLIC` and cross-environment roles retain their restrictions. Runtime privileges isolate environments and protect history from update or deletion. The application remains responsible for which facts it appends.

The repository uses local transactions independent of ambient transactions and suppresses raw connection and SQL errors. The native Keychain backend uses a 20-second lookup deadline, private pipes and exact operator-provisioned service and account pairs. It preserves case in the 64 ASCII hexadecimal bytes and reports fixed failure classifications. The process may prompt under the interactive user's existing access policy. No unattended service access has been established. The live acceptance wrapper performs observational production checks, verifies test runtime privileges and uses the test owner for exact fixture cleanup. Metadata stays owner-only. [Detailed mappings and verification](../implementation/08-milestone-a.md)

## B object access

New migrations 3/1003 add five scheduling/accounting tables. Runtime can read them,
insert accounts/jobs/reservations/events, and update only counters and mutable
lease/job fields. Capacity definitions, work identity/version and settlement evidence
are immutable to runtime; deletion and schema changes are denied. One locked
scheduler row serializes cross-account transitions. The existing portable boundary
checks the correct pre/post-B object and column grant sets. Both lineages passed
local synthetic-credential privilege tests; external deployment acceptance remains
separate. [Decision](../adr/0021-atomic-accounting-and-durable-scheduling.md)

## Portable V05 checkout compatibility

The runtime role validates supported catalog signatures within one read-only repeatable-read transaction per logical checkout. The migrator independently validates the protected migration ledger and its exact schema. Both 1013 and 1014 preserve the prior ownership and runtime privilege contract. [Migration boundaries, evidence and limitations](../verification/v05-runtime-checkouts.md)
