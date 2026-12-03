# Milestone A verification

Earlier checkpoint. Live acceptance was pending at this point. See [final acceptance](#final-acceptance) below. PostgreSQL 17.12 and migrations 1 and 2 applied on test only are the operator-reported baseline.

## Operator-reported live evidence

The operator resolved Keychain access and reported 48 operational security assertions passed, with zero failures and zero skips. All four credential retrievals, SCRAM authentication checks, cross-environment isolation checks and security privilege checks passed.

| Live persistence group | Operator-reported outcome |
| --- | --- |
| `migration_preflight`, `test_migration`, `migration_checksums` | Passed. Migration 2 applied to test only, and both applied checksums matched. |
| `runtime_privileges`, `fixture_isolation`, `fixture_cleanup` | Passed. |
| `repository_roundtrip` | Failed. The latest operator diagnostic identifies `CreateExecutionAsync`, PostgreSQL SQLSTATE `42804` (`datatype_mismatch`) and `no_uncertain_commit_reported`. |
| `idempotency_and_concurrency`, `atomic_finalisation`, `quota_history`, `transaction_rollback` | Skipped. |

The operator reported six persistence passes, one failure and four skips. The production catalog and migration metadata comparison passed. The run reported successful cleanup and reached no concurrent write checks. [Round-trip operation order](../implementation/08-milestone-a.md#operator-acceptance)

## Execution creation binding correction

The insert used six positional placeholders and supplied five parameters. It omitted the provider ID, so `$4` supplied the `smallint` mode to the `text` provider column, `$5` supplied the `timestamptz` creation time to the `smallint` mode column, and `$6` had no binding for the `timestamptz` creation column. The `$5` mismatch accounts for the reported SQLSTATE from source. [Npgsql positional parameters](https://www.npgsql.org/doc/basic-usage.html#positional-and-named-placeholders) · [PostgreSQL 17 INSERT assignment](https://www.postgresql.org/docs/17/sql-insert.html)

| Source | PostgreSQL type | Use |
| --- | --- | --- |
| `$1` | `uuid` | Execution identity |
| `$2` | `text` | Task lookup and replay check |
| `$3` | nullable `text` | Null-safe project scope lookup and replay check |
| `$4` | `text` | Provider identity |
| `$5` | `smallint` | Execution mode |
| `$6` | `timestamptz` | UTC creation time |
| `tasks.task_key` | `uuid` | Inserted task reference and replay join |

Insert and replay use the same explicit Npgsql bindings. Migration 2 supplies defaults of state `0` as `smallint` and version `1` as `bigint`, with a null `timestamptz` finish time. Replay returns a Boolean match or no row. Creation uses no JSON evidence. The focused check of other repository commands found no additional missing or shifted positional binding. Both migrations retain the pinned hashes below.

The disconnected command tests inspect the actual insert and replay SQL and all six parameter types and values. With the old insert bindings, the new insert test failed, the new replay test passed and the persistence harness exited 1 with 86 of 87 tests passed.

| Command | Exit code | Outcome |
| --- | ---: | --- |
| `dotnet build tests/Orchestrator.Persistence.Tests --disable-build-servers -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=true -p:NuGetAuditMode=all` | 0 | Four projects, zero warnings and errors. |
| `dotnet tests/Orchestrator.Persistence.Tests/bin/Debug/net10.0/Orchestrator.Persistence.Tests.dll` | 0 | All 87 persistence and migration tests passed, including both new regressions. |
| `bash scripts/verify-milestone-offline.sh` | 0 | Build and .NET test commands exited 0. Nine projects built with zero warnings and errors. Application 231, persistence 87 and PostgreSQL scripts 74 passed. Total 392 passed, zero failed and zero skipped. The script confirmed both pinned source hashes and passed working-tree and staged whitespace checks. |

NuGet auditing stayed enabled for direct and transitive dependencies. Restore reported all projects up to date. Fresh advisory retrieval remains unverified.

The correction session used no PostgreSQL connections, Keychain access, live verification, inference or external spending. The operator harness still needs to verify the correction live.

## Earlier session corrections and verification

At `READ COMMITTED`, a matching execution can become visible between a quota append and its reference lookup. The lookup now tests provider mismatch explicitly so a late matching execution preserves `NotFound`. The live quota checks cover missing and mismatched references, conflicts at an occupied observation ID, correlated and uncorrelated JSONB reconstruction, and UUID cursor order.

The original concurrent verification awaited `Task.WhenAll`, whose surfaced exception could conceal another writer's uncertain commit. A synthetic regression verifies uncertainty takes precedence. The fixture cleanup and rollback-injection commits use the same uncertainty classification. The rollback check now requires SQLSTATE `22003` before asserting the absence of settlement writes. The Python verifier and summary reject incomplete acceptance records. Diagnostics and their relay use fixed operation and category values and an allowlisted SQLSTATE. Synthetic tests verify that the relay excludes raw error details and unknown codes.

That earlier session invoked the authorised live harness once. It exited 1 with `Permission denied opening the protected PostgreSQL operator lock.` The failure occurred before database or Keychain access. Security, migration history, all 11 persistence groups, production comparison and fixture cleanup therefore have no fresh live result. This attempt created no fixtures and started no commits. A separate disposable PostgreSQL initialisation for offline SQL reproduction was blocked by sandbox shared-memory permissions. The session did not rerun live checks.

| Command | Exit code | Outcome |
| --- | ---: | --- |
| `dotnet build tests/Orchestrator.Persistence.Tests --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=true -p:NuGetAuditMode=all` | 0 | Four projects, zero warnings and zero errors. |
| `dotnet tests/Orchestrator.Persistence.Tests/bin/Debug/net10.0/Orchestrator.Persistence.Tests.dll` | 0 | 85 focused persistence and migration tests passed. |
| `python3 -I -B scripts/postgresql/test_offline.py MilestoneVerificationTests` | 0 | 15 focused script tests passed. |
| `bash scripts/verify-milestone-offline.sh` | 0 | Build and .NET test commands exited 0. Nine projects, zero compiler warnings and errors. Application 231 passed, persistence 85 passed, scripts 74 passed. Total 390 passed, zero failed and zero skipped. |
| `shasum -a 256 src/Orchestrator.Persistence.PostgreSql/Migrations/Sql/*.sql` | 0 | Both hashes matched the pinned values below. The offline suite also checked the embedded bytes. |
| `git diff --check`, `git diff --cached --check`, `git diff --cached --exit-code` | 0 | Whitespace checks passed and the index had no changes. |

NuGet auditing remained enabled for direct and transitive dependencies. Fresh advisory retrieval was unverified. The session made no test or production database changes, retrieved no credentials, ran no live inference and incurred no external spending. The acceptance command is in the runbook. [Operator acceptance](../../scripts/postgresql/README.md#milestone-a-live-acceptance)

## Earlier consolidated live attempt and independent diagnostics

The operator reported 29 passed and 19 failed security assertions out of 48 in the consolidated verifier. Only the test migrator passed Keychain retrieval. The security gate stopped migration 2 and persistence integration before execution. The production catalog comparison passed.

Subsequent independent diagnostics retrieved all four distinct existing credentials in both inherited and restricted environments and authenticated each one against PostgreSQL. The diagnostic used `/usr/bin/security find-generic-password -a ROLE -s SERVICE -w` with a 20-second subprocess timeout. Each call returned exit zero, empty stderr and 65 stdout bytes consisting of 64 hexadecimal characters and a single LF. The diagnostics made no credential or database modifications. The original intermittent retrieval failure mechanism remains unconfirmed.

## Offline credential correction

The native wrapper uses the operator's argument order and deadline. It preserves the original credential bytes after removing at most one final LF, requires exit zero and empty stderr, and emits fixed failure labels. The two .NET consumers accept the same ASCII hexadecimal contract. The live harness review traced the production path through catalog and migration history queries, effective privilege checks and authentication-only probes. Migration application and fixture writes are bound to test. The operator subsequently verified the wrapper and test migration in the run recorded above.

| Command | Exit code | Outcome |
| --- | ---: | --- |
| `python3 -I -B scripts/postgresql/test_offline.py MilestoneVerificationTests` | 0 | 12 focused tests passed, with zero failures or skips. |
| `bash scripts/verify-milestone-offline.sh` | 0 | Build and .NET test command both exited 0 with nine projects, zero compiler warnings and zero compiler errors. Application 231 passed, persistence and migration 83 passed, PostgreSQL scripts 71 passed. Total 385 passed, zero failed and zero skipped. |
| `shasum -a 256 src/Orchestrator.Persistence.PostgreSql/Migrations/Sql/*.sql` | 0 | Both hashes matched the immutable values below. |
| `git diff --check`, `git diff --cached --check` and `git diff --cached --exit-code` | 0 | Whitespace checks passed and the index was empty of changes. |

NuGet auditing stayed enabled for direct and transitive dependencies. Restore reported all projects up to date and emitted no audit warnings. Fresh advisory feed retrieval was unverified. This correction session performed zero actual Keychain operations, PostgreSQL connections, live migrations or inference requests. It made no credential or host configuration changes and incurred no external spending.

## Original offline verification

The original offline acceptance run exercised the .NET 10.0.404 solution, Npgsql 10.0.4 configuration and repository code, and PostgreSQL operator script fixtures.

| Command | Exit code | Outcome |
| --- | ---: | --- |
| `bash scripts/verify-milestone-offline.sh` | 0 | Ran the commands below, generated a sanitised summary, verified the pinned migration checksum and checked Git whitespace. |
| `bash scripts/verify.sh` | 0 | Build exit 0. Nine projects built with zero compiler warnings and zero compiler errors. Offline test command exit 0. Application 231 passed, persistence and migration 82 passed, both with zero failures or skips. |
| `python3 -I -B scripts/postgresql/test_offline.py` | 0 | 69 passed, zero failed, zero skipped. |
| `git diff --check` and `git diff --cached --check` | 0 | Tracked changes passed whitespace validation. A separate Git whitespace scan covered changed untracked paths. |
| `git diff --cached --exit-code` | 0 | No staged changes. |
| `shasum -a 256 src/Orchestrator.Persistence.PostgreSql/Migrations/Sql/*.sql` | 0 | Both source migration checksums recorded below. |

Total offline results were **382 passed, zero failed and zero skipped**. These include 32 new focused tests. The full run followed internal review of row locking, exact replay, atomic settlement, runtime ACLs, production observation and scoped cleanup. NuGet auditing was enabled for direct and transitive dependencies. Restore used up-to-date artifacts and reported no audit warnings. A fresh advisory feed retrieval was not established. The host emitted a macOS CSSM loader notice outside the compiler counts.

| Embedded SQL | SHA-256 |
| --- | --- |
| `1__initial_schemas.sql` | `da0c64431d4d74e52725837c6ee8401eb4b8330a6087331f3de160789225f3c8` |
| `2__execution_persistence.sql` | `6561a864038f48d92bdb6470eb148b5fc0a48e58314c33e44f4500ab1ca24021` |

## Evidence and acceptance limits

- Application tests use fake providers and an injected synthetic store. They check dispatch gating, duplicate requests, local policy denial, acknowledgements, interruption, accounting and quarantine of private provider output.
- Persistence tests use synthetic connections and model evidence. They check bound parameters, mapping, source purpose, pre-cancellation, redacted diagnostics, the migration catalog and live entry point validation. The operator verified migration 2 and effective runtime privileges on test. Repository concurrency and transaction rollback still require live evidence.
- The script suite uses fake executables, synthetic credentials and administrative fixtures. The operator reported successful native credential retrieval in the consolidated live run.
- The operator previously reported 46 manual security assertions and 175 successful Phase 8.3 live migration assertions. After the corrected password-file handling, the Swift-backed operational verifier passed 15 of 48 checks, with 33 failures and zero skips. The credential retrieval cause is unconfirmed. [Historical evidence](phase-08.3-live.md)
- The original offline run performed zero actual PostgreSQL connections, Keychain retrievals, migrations or inference requests and made no production configuration or host changes. It incurred no external spending.

The live command expects 48 operational security assertions and 11 persistence check groups, plus verified production metadata comparison. Run it only under the documented test authorisation. [Operator acceptance command](../../scripts/postgresql/README.md#milestone-a-live-acceptance)

<!-- milestone-a-final-acceptance -->

## Final acceptance

The subsequent consolidated operator verification passed
all offline and live acceptance gates.

[Final acceptance evidence](milestone-a-final.md).
