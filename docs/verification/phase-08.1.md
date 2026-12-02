# Phase 8.1 · Offline verification

**Date** 2026-12-02
**Baseline** Git checkpoint `4141531` and [Phase 7 final verification](phase-07-final.md).
**Environment** Apple Silicon macOS, .NET SDK 10.0.404.
**Result** Phase 8.1 contracts implemented and verified offline.

## Commands and results

| Command | Exit code | Outcome |
| --- | --- | --- |
| `dotnet run --project tests/Orchestrator.Providers.Codex.Tests --disable-build-servers -p:BuildInParallel=false -p:UseSharedCompilation=false -- --persistence-contracts` | 0 | 9 passed, 0 failed, 0 skipped |
| `bash scripts/verify.sh` | 0 | Build exit 0, 6 projects, 0 compiler warnings and 0 errors. Offline test command exit 0, 222 passed, 0 failed, 0 skipped. |
| `git diff --check` | 0 | Tracked changes passed the whitespace check. |
| `git diff --cached --quiet` | 0 | Index matches HEAD. |

The full suite retained the 213 existing cases and added nine persistence cases. NuGet auditing remained enabled. Restore reported that projects were up to date and emitted no NuGet audit warnings. These runs do not establish a fresh advisory feed fetch. Both build invocations printed a macOS `CSSM_ModuleLoad` message. Their build and test exits were successful and the final build counted zero warnings and errors.

## Scope of evidence

- Focused tests cover stable identity and attempt linkage, known and interrupted outcomes, invalid transitions and stale versions, malformed IDs and quota correlation, unknown versus measured zero, inclusive token accounting and explicit currency, bounded queries with canonical UUID tie-breaking, and exclusion of sensitive fields from the default execution projection.
- The suite uses offline fixtures. No PostgreSQL connection, authentication or role change, host configuration change, live inference, cloud provisioning or external spending occurred.
- Database-enforced idempotency, concurrent writes, transactions, pagination, UTC and numeric type round-tripping, retention and crash recovery remain future implementation and integration-test work.
- Production coordinated Codex inference remains blocked pending verified preventive controls. Monetary dispatch remains disabled pending atomic reservation and reconciliation. Subscription checks remain non-atomic and hard additional-credit prevention remains unverified.
