# Phase 8.3.2 · Migration infrastructure verification

**Date** 2026-12-02
**Environment** Apple Silicon macOS, .NET SDK 10.0.404, Npgsql 10.0.4.
**Scope** Offline verification. PostgreSQL 17.12 is the established target from Phase 8.2.

| Command or check | Exit code | Evidence |
| --- | ---: | --- |
| `dotnet test tests/Orchestrator.Persistence.Tests --disable-build-servers -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=true -p:NuGetAuditMode=all` | 0 | 59/59 cases passed, comprising 16 existing persistence tests and 43 new catalog, planning, CLI and orchestration tests. |
| `python3 -I -B scripts/postgresql/test_offline.py` | 0 | 39/39 PostgreSQL provisioning script cases passed using offline fixtures. |
| `bash scripts/verify.sh` | 0 | Nine project build outputs, build exit 0, zero compiler warnings and errors. The test command exited 0 and the script confirmed both harnesses executed. The application harness passed 222/222 cases and the persistence and migration harness passed 59/59. |
| `dotnet package list --project EngineeringOrchestrator.slnx --include-transitive --vulnerable --no-restore` | 0 | All nine projects reported no vulnerable direct or transitive packages from the configured source. The solution build kept NuGet auditing enabled for direct and transitive packages. |
| `dotnet sln EngineeringOrchestrator.slnx list` | 0 | Nine projects registered, including `DatabaseMigrator` and both test projects. |
| `dotnet msbuild <temporary>/Probe.csproj -getItem:EmbeddedResource -nologo` and fixture assertions | 0 | An isolated copy of the persistence project produced the expected resource names for direct and nested synthetic SQL files. The loader tests reject nested migration resources. |
| Built CLI with `apply --environment production --allow-migration` and empty redirected input | 2 | `MissingProductionAuthorisation` before credential input. |
| Built CLI with `status --environment test` and empty redirected input | 3 | `InvalidCredentialInput` before database acquisition. |
| `git diff --check`, `git diff --cached --quiet` and supplemental checks on untracked Phase 8.3.2 files | 0 | No whitespace violations. The index remained unchanged. |

The full verification and separate script fixture suite accounted for 320 test passes, zero failures and zero skips. The focused suite also ran separately to confirm migration behaviour. The catalog tests used synthetic resource bytes and checked that the production catalog starts empty. The runner tests used synthetic sessions and transactions to check authorisation, identity validation, bootstrap, contention, cleanup, execution order, rollback, cancellation and uncertain commit handling. CLI cases used injected readers and execution delegates. The verification used no database connection, Keychain lookup, production credentials, host configuration changes, migration execution, inference or external spending.

The 46 earlier live database security checks remain historical Phase 8.2 evidence. The migration runner's PostgreSQL catalog inspection, DDL and transaction semantics, lock release, role assumption, history ACLs and failure reconciliation require separately authorised integration verification. Phase 8.3.1's successful follow-up and original NuGet failure are recorded in its own evidence. [Phase 8.2 security evidence](phase-08.2.md) · [Phase 8.3.1 verification](phase-08.3.1.md)
