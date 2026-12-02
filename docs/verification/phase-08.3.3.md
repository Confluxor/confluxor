# Phase 8.3.3 · Initial PostgreSQL schema verification

- **Date** 2026-12-02
- **Environment** Apple Silicon macOS, .NET SDK 10.0.404, Npgsql 10.0.4. PostgreSQL 17.12 is the established target.
- **Scope** Offline. Migration 1, `1__initial_schemas.sql`, remains unapplied.

| Command or check | Exit code | Evidence |
| --- | ---: | --- |
| `dotnet test tests/Orchestrator.Persistence.Tests --disable-build-servers -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=true -p:NuGetAuditMode=all` | 0 | 66/66 persistence and migration cases passed, preserving the 59 existing test cases and adding seven. The former empty embedded-catalog test now exercises an empty resource set. |
| `python3 -I -B scripts/postgresql/test_offline.py` | 0 | 39/39 existing PostgreSQL script cases passed with offline fixtures. |
| `bash scripts/verify.sh` | 0 | Build and test commands both exited 0. Nine projects built with zero compiler warnings and errors. NuGet auditing remained enabled for direct and transitive dependencies with no audit warnings emitted by the build. The harnesses confirmed 222/222 application and 66/66 persistence and migration passes. |
| `dotnet sln EngineeringOrchestrator.slnx list` | 0 | Nine registered solution projects, matching the build outputs. |
| `shasum -a 256 src/Orchestrator.Persistence.PostgreSql/Migrations/Sql/1__initial_schemas.sql` | 0 | `da0c64431d4d74e52725837c6ee8401eb4b8330a6087331f3de160789225f3c8` matches the digest pinned by the embedded resource test. Git attributes specify LF checkout. |
| `git diff --check`, `git diff --cached --quiet`, and a per-file `git diff --no-index --check` wrapper on untracked Phase 8.3.3 paths | 0 | No whitespace violations. The wrapper accepts the expected new-file exit 1 only with empty diagnostics. The index remained unchanged. |

The full verification and separate script suite accounted for 327 test passes, zero failures and zero skips. The focused persistence run repeats 66 of those cases.

| Boundary | Offline evidence |
| --- | --- |
| Catalog and history | The built assembly exposes the named resource. The test round-trips the exact UTF-8 resource bytes, compares the digest with the independently recorded SHA-256 and verifies the same catalog reaches both CLI environment paths. Planning covers empty and fully applied history and rejects modified checksums and unknown applied IDs. |
| Identity and authorisation | Source review compared the fixed SQL mappings with the Phase 8.2 deployment and runner identity profiles. Offline tests cover the runner's actual profile selection and owner commands, rejection of unsupported/runtime purposes, identity mismatch before locking and both CLI apply gates. PostgreSQL enforcement of the SQL guards remains a live check. |
| Bootstrap, read-only inspection and transaction ownership | Source review followed the read-only transaction setup, owner assumption, separate bootstrap SQL and transactional history insert. Synthetic sessions confirm read-only inspection rolls back and performs no mutations. Migration 1 reaches the SQL and history steps in the same synthetic transaction after the separate bootstrap commit. |
| Failure and locks | Existing synthetic cases cover rollback after SQL or history errors, stopping on uncertain commits and discarding sessions after unacknowledged lock or cleanup failures. The migration uses unconditional schema creation, so a collision is expected to abort the application transaction. PostgreSQL confirmation remains pending. |

No database connection, migration execution, Keychain access, host configuration change, inference or external spending occurred. The 46 historical Phase 8.2 live security checks do not verify migration 1. Phase 8.3.4 will verify PostgreSQL bootstrap, role and privilege enforcement, history, transaction rollback and advisory lock behaviour against the dedicated test database under separate authorisation. [Historical security evidence](phase-08.2.md) · [Live integration test plan](../implementation/08.3.3-initial-schemas.md#phase-834-live-integration-test-plan)
