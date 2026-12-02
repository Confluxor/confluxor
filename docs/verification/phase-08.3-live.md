# Phase 8.3 live verification evidence

## Evidence provenance

The operator reported the following results from 2026-12-02 against PostgreSQL 17.12 with Npgsql 10.0.4. The Phase 8.3.4.9.2 implementation session used offline fixtures and did not connect to PostgreSQL, access Keychain, retrieve real credentials, run migrations or change host configuration. Timings describe individual observed executions and carry no performance benchmark or service-level guarantee.

The baseline total of 551 checks combines five separate suites or checkpoints. It includes 222 application regression tests, 69 persistence and migration offline tests, 39 PostgreSQL script offline tests, 46 historical manual live security assertions and 175 live migration assertions. The 46 security assertions predate the repository verifier's operational mode.

## Operator-reported checkpoints

| Phase | Assertions | Recorded result |
| --- | --- | --- |
| 8.3.4.1 | Baseline inspection | Both databases were initially empty with the correct owners. Authentication had one peer, six SCRAM-SHA-256 and six rejection rules, with zero trust or invalid rules. |
| 8.3.4.1.1 | 69 offline persistence and migration tests | Corrected metadata privilege drift and checked effective runtime history privileges. Added cleanup handling for uncertain advisory lock acquisition and disabled ambient transaction enlistment for migration connections. [Offline evidence](phase-08.3.4.1.1.md) |
| 8.3.4.2 | 8/8 | Live status completed in 163 ms. Infrastructure was `Uninitialised`, with zero applied or committed migrations and one pending migration. |
| 8.3.4.3 | Plan 8/8. Validate 8/8. | Plan and validate each completed in 158 ms. Both database metadata baselines were unchanged and zero migration locks remained. The source-derived advisory lock identifier is `4994295488901693780`. An earlier manual decimal conversion was incorrect. The corrected inspection query passed. |
| 8.3.4.4 | 18/18 | A contending CLI timed out after 10.168 seconds and returned `Timeout` with no uncertain cleanup. The original lock was preserved and then released. Planning recovered in 161 ms. Zero migration locks remained. |
| 8.3.4.5 | 23/23 | A temporary `accounting` schema collision caused migration 1 to fail with `ExecutionFailure`, failed migration ID 1, in 195 ms. Metadata bootstrap committed separately. The earlier creation of `orchestration` rolled back, `observability` was absent, history was empty and default ACLs were unchanged. The collision fixture was removed with `DROP SCHEMA RESTRICT`. No uncertain cleanup or retained migration locks. |
| 8.3.4.6 | 21/21 | Migration 1 committed to test only. The CLI completed in 169 ms, recorded migration execution took 4 ms, and the applied timestamp was `2026-12-02T22:06:08.003866Z`. There was one history record, zero pending migrations and successful independent validation. The three application schemas and the metadata schema were owned by `orchestrator_test_owner`. There were zero application tables, two owner-wide restrictive default ACL entries and zero retained migration locks. |
| 8.3.4.7 | 55/55 | Confirmed correct non-login schema ownership. Runtime had `USAGE` only on the application schemas, with `CREATE` and metadata schema access denied. All eight tested history table privileges and all four tested history column privileges were denied. Actual runtime authentication succeeded. History `SELECT`, `CREATE TABLE` across all five tested schemas and owner assumption were denied. A new function had no `PUBLIC EXECUTE` and a new type had no `PUBLIC USAGE`. Rollback-only probe objects were absent afterward. |
| 8.3.4.8 | 34/34 | A temporary runtime metadata `USAGE` grant caused status, validate, plan and apply to return `UnexpectedInfrastructure`. No migrations committed during drift. Original privileges were restored and validation passed. Repeated apply succeeded in 161 ms with zero newly committed migrations. History, schema ownership and ACLs, default privileges and migration checksum were unchanged. Zero migration locks remained. |
| 8.3.4.9 | Final inspection, unenumerated | Final production integrity inspection exited 0. Production remained unmigrated with the correct database owner, zero application schemas and relations, no migration history and zero default ACL entries. Test held exactly migration 1, three application schemas, one metadata schema, zero application tables and two owner-wide default ACL entries. Metadata isolation and authentication rule counts were preserved. Zero invalid authentication rules and zero retained migration locks across both databases. |

The 175 live migration assertions cover phases 8.3.4.2 through 8.3.4.8 and exclude the unenumerated final integrity inspection. No production migrations were executed.

The operator reported the same selected production metadata fingerprint before and after testing.

```text
d3c35645b15650abf3b59126ab8b2638c963ce85db5eae4ede0790b0f21aca5e
```

The reported production fingerprint covers selected metadata. The new operational verifier uses its own before-and-after comparison for each database. The applied migration is immutable and its file SHA-256 is `da0c64431d4d74e52725837c6ee8401eb4b8330a6087331f3de160789225f3c8`.

## Operational verifier initialisation failure

The operator's first live operational verification attempt stopped before executing any assertions. On PostgreSQL 17.12, administrative SQL exited 0 while libpq emitted `WARNING: password file "/dev/null" is not a plain file`. Strict stderr validation rejected the result. The operator reproduced this in `postgres`, `engineering_orchestrator` and `engineering_orchestrator_test` and confirmed that an empty protected regular file eliminated stderr in all three.

The corrected scripts use one empty mode `0600` regular file in a private mode `0700` directory for each connecting operator command. Administrative `psql` and nested libpq workers receive the same path. The parent keeps the file through subprocess completion and removes it on return or ordinary exceptions. A worker without the protected path fails before connecting. Direct password injection and strict stderr validation still apply. Standalone rollback uses only `pg_ctl` for PostgreSQL operations.

Offline verification of the correction:

- `python3 -I -B scripts/postgresql/test_offline.py` exited 0 with 59 passed, zero failed and zero skipped. Coverage includes file type, permissions, contents, subprocess lifetime, cleanup on success and failure, strict stderr rejection, no user password-file fallback and standalone recovery.
- `bash scripts/verify.sh` exited 0 with NuGet auditing enabled. The build exited 0 for nine projects with zero compiler warnings and errors. The application and persistence harnesses passed 222/222 and 69/69 respectively, with zero failures or skips.
- Migration 1's SHA-256 matched the value recorded above. These offline checks preceded the operator's corrected verifier run.

## Final acceptance

The first operational run stopped before assertions because PostgreSQL 17.12 warned about using `/dev/null` as `PGPASSFILE`. The operator verified the empty regular file correction live. The second run reached all 48 assertions. **15 passed, 33 failed, zero skipped.** Four incorrect-password, four missing-password, three administrator access, two probe absence and two catalog comparison checks passed. All four Swift-backed retrieval assertions and the independence check failed. The other failures depended on retrieved credentials.

The operator previously retrieved all four credentials using the native macOS command and used them to authenticate to PostgreSQL. The Swift helper is the likely compatibility boundary. Its root cause is unconfirmed. Final acceptance is pending the test-only Milestone A command with explicit native retrieval. [Milestone A evidence](milestone-a.md)

- Clean-install provisioning scripts and unattended Keychain access remain live-unverified.
- Same-user process isolation has not been established.
- Lost server acknowledgements and ambiguous commit recovery have offline evidence only.
- Production migration is intentionally deferred. The production fingerprint covers selected metadata.
- Atomic monetary reservations are still planned.
