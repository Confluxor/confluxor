# Phase 8.3.4.1.1 · Migration security preflight verification

The correction is implemented and verified offline. Phase 8.3.4 live migration verification remains pending. Migration 1 and the owner-only bootstrap SQL are unchanged.

| Command | Exit | Result |
| --- | --- | --- |
| `dotnet test tests/Orchestrator.Persistence.Tests --disable-build-servers -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=true -p:NuGetAuditMode=all` before the fix | 1 | 65 of 69 passed. Both SQL predicate guards and both missing lock acknowledgement cases failed as expected. |
| `bash scripts/verify.sh` | 0 | Build exit 0 across nine projects with zero compiler warnings and errors. Test exit 0 with 222 application and 69 persistence and migration passes. |
| `python3 -I -B scripts/postgresql/test_offline.py` | 0 | 39 PostgreSQL script fixture cases passed. |
| `shasum -a 256 src/Orchestrator.Persistence.PostgreSql/Migrations/Sql/1__initial_schemas.sql` | 0 | `da0c64431d4d74e52725837c6ee8401eb4b8330a6087331f3de160789225f3c8` matches the required and embedded checksums. |
| `git diff --check` and `git diff --cached --exit-code` | 0 | Tracked diff passed the whitespace check and the index was empty. A whitespace scan of the touched untracked files also passed. |

Final offline totals were 330 passed, zero failed and zero skipped. NuGet auditing stayed enabled for direct and transitive dependencies. Restore was up to date and emitted no audit warnings. A fresh advisory feed fetch remains unverified. The build process emitted the known macOS `CSSM_ModuleLoad` diagnostic outside the compiler counts.

## Confirmed defects and evidence

- The schema ACL predicate allowed a direct runtime `USAGE` grant. The correction removes that exception, checks effective schema privileges and preserves the existing table and column ACL restrictions. Explicit effective table and column checks also cover privileges that ACL inspection alone can miss, including `MAINTAIN` through an inherited predefined role. The offline SQL assertions check for the predicates. PostgreSQL evaluation of those predicates remains a live check. [PostgreSQL 17 privilege inquiries](https://www.postgresql.org/docs/17/functions-info.html) · [PostgreSQL 17 ACL implementation](https://github.com/postgres/postgres/blob/REL_17_12/src/backend/catalog/aclchk.c)
- A missing acquisition reply previously triggered discard without marking cleanup uncertain. Synthetic timeout and cancellation cases now require both discard and the uncertainty flag, with the original error preserved. Acknowledged contention retains its existing timeout classification. The harness still covers rollback, unlock failure, and uncertain commit.
- Source review of `OpenMigrationConnectionAsync` found separate purpose-bound runtime and migration pools and a callback bound to the actual migration data source. Npgsql 10.0.4 clears idle connectors and invalidates older busy connectors on ordinary pool return. The default ambient enlistment allowed an alternate close and reuse path within the same ambient transaction, so migration sources now opt out. The CLI ordinarily has no ambient transaction. Backend closure and lock release under real driver and server failures remain unverified. [Npgsql 10.0.4 pooling](https://github.com/npgsql/npgsql/blob/v10.0.4/src/Npgsql/PoolingDataSource.cs) · [Npgsql 10.0.4 enlistment](https://github.com/npgsql/npgsql/blob/v10.0.4/src/Npgsql/NpgsqlConnection.cs)

## Pending live verification

The Phase 8.3.4 plan now covers granting and revoking runtime metadata `USAGE` and a history column grant, with rejection during drift and successful validation after cleanup. PostgreSQL 17.12 bootstrap and catalog deparse compatibility, effective privileges and physical session cleanup remain to be checked. The 46 historical database security passes predate this correction. The reported libpq warning for `/dev/null` as `PGPASSFILE` is documented with a protected regular-file procedure for future probes. [Live plan](../implementation/08.3.3-initial-schemas.md#phase-834-live-integration-test-plan) · [Troubleshooting](../troubleshooting.md)

No PostgreSQL connection, migration execution, Keychain lookup, credential retrieval, host configuration change, inference or external spending was performed.
