# Phase 8.2 · PostgreSQL security verification

## Historical live evidence through Phase 8.2.7

The results below come from the operator's earlier manual setup on Apple Silicon macOS with Homebrew PostgreSQL 17.12. They cover the running cluster on localhost:5432 and the `/tmp` socket. There was no live inference or external spending. No credentials were displayed.

| Scope | Reported result | Checks represented |
| --- | ---: | --- |
| Keychain retrieval | 4 passed | One retrieval for each of `orchestrator_app`, `orchestrator_migrator`, `orchestrator_test` and `orchestrator_test_migrator`. |
| Credential independence | 1 passed | The four credentials were mutually distinct. |
| Authentication transports | 12 passed | Socket, IPv4 loopback and IPv6 loopback login for each of the four roles. |
| Incorrect and missing passwords | 8 passed | An incorrect-password and a missing-password rejection for each of the four roles. |
| Cross-environment connections | 4 passed | Both production logins rejected by the test database, and both test logins rejected by the production database. |
| Runtime restrictions | 6 passed | Each runtime role was denied schema creation, temporary table creation and assumption of its owner role. |
| Migration privileges | 6 passed | Each migrator could assume its own owner role and create a schema transactionally, and was denied assumption of the other owner role. |
| Administrative access | 3 passed | Administrator socket access succeeded, and both loopback TCP transports rejected administrator login. |
| Database cleanliness | 2 passed | Each database had no application tables or persistent probe schema after the transactional probes rolled back. |
| **Total** | **46 passed, 0 failed** | **Earlier manual verification.** |

## Phase 8.2.8 offline evidence

**Date** 2026-12-02
**Environment** Apple Silicon macOS, .NET 10 and Apple Swift command-line tools.
**Result** The script and application checks passed offline. The Swift helper compiled. The reusable scripts have no live PostgreSQL or Keychain verification.

| Command | Exit code | Outcome |
| --- | ---: | --- |
| `python3 -I -B scripts/postgresql/test_offline.py` | 0 | 39 script tests passed, 0 failed, 0 skipped. Includes `bash -n` on the seven operator entry points. |
| `swiftc -module-cache-path <temporary-cache> scripts/postgresql/Keychain.swift -o <temporary-binary>` | 0 | Binary produced. Two deprecation warnings for the legacy Keychain selection and interaction APIs, zero errors. Binary compiled only. |
| `bash scripts/verify.sh` | 0 | Build exit 0 across six projects, zero compiler warnings and errors. Offline test command exit 0, 222 application tests passed, 0 failed, 0 skipped. |
| `git diff --check` and `git diff --cached --quiet` | 0 each | Tracked changes passed whitespace validation and no changes were staged. |

NuGet auditing remained enabled. The build used up-to-date restore state and emitted no NuGet audit warnings. A fresh advisory-feed fetch was unverified. The run emitted the same macOS `CSSM_ModuleLoad` message recorded in Phase 8.1, with a successful build and test run.

The script fixtures cover executable discovery, Homebrew fallback and missing prerequisites, cluster state detection, maintenance authorisation, exact ACL and role change orchestration, HBA rule ordering, validation before reload, backup integrity and confirmed recovery, credential overwrite prevention, partial state and uncertain commit handling, SCRAM derivation with an independent reference vector, secret piping, sanitised reporting, authentication rejection versus timeout classification, SQLSTATE privilege checks, and rollback-only probes. The fixture that exercises the verification plan checks the 46-case scope. The offline test count measures fixture cases separately from that scope.

The live verifier checks roles, HBA shape, ACLs and database baseline as preflight gates. Hardening also probes passwordless administration and the SCRAM challenge on all managed routes. These protections are additional to the 46 historical checks. PostgreSQL catalog queries and authentication reload sequencing were exercised through fixtures and checked against PostgreSQL 17 contracts. Actual SQL execution, reload and recovery, and native Keychain interoperability remain unverified. [PostgreSQL 17 HBA parser view](https://www.postgresql.org/docs/17/view-pg-hba-file-rules.html) · [PostgreSQL 17 libpq options](https://www.postgresql.org/docs/17/libpq-connect.html)

The implementation session used synthetic data and temporary files. There was no actual PostgreSQL connection, authentication file access, host configuration change, credential provisioning, Keychain access, inference dispatch or external spending. [Implementation](../implementation/08.2-database-security.md)
