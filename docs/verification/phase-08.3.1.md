# Phase 8.3.1 · Npgsql infrastructure verification

**Date** 2026-12-02
**Environment** Apple Silicon macOS, .NET SDK 10.0.404.
**Result** Offline verified in the subsequent operator run. The original NuGet feed resolution failure is retained below as historical evidence.

## Subsequent operator verification

Npgsql 10.0.4 restored and compiled for .NET 10. Full verification exited 0 with eight solution projects, zero compiler warnings and errors, 222/222 application regression tests and 16/16 persistence tests. The offline PostgreSQL script suite passed 39/39. The dependency vulnerability audit exited 0 and the configured source reported no vulnerable direct or transitive packages. Git whitespace validation exited 0. The 46 historical live security checks remain Phase 8.2 evidence.

An earlier `ConstructionValidatesBeforeBuilding` test attempt assigned the already-valid test runtime username to the test runtime fixture. The operator replaced it with the production runtime username `orchestrator_app` to exercise the intended mismatch. Production implementation and test assertions stayed the same.

## Original commands and results

| Command | Exit code | Outcome |
| --- | ---: | --- |
| `dotnet restore src/Orchestrator.Persistence.PostgreSql --disable-build-servers -m:1 -p:NuGetAudit=true -p:NuGetAuditMode=all` | 1 | `NU1301` resolving `api.nuget.org`. Npgsql 10.0.4 was absent from the global package cache. Zero restore warnings emitted. |
| `dotnet test tests/Orchestrator.Persistence.Tests --disable-build-servers -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=true -p:NuGetAuditMode=all` | 1 | Same restore blocker. The new persistence test executable did not run. Its 16 registered cases comprise 12 configuration and four data-source cases. |
| `dotnet run --project <temporary>/OptionsTests.csproj --disable-build-servers -p:BuildInParallel=false -p:UseSharedCompilation=false -p:NuGetAudit=true -p:NuGetAuditMode=all` | 0 | 12/12 configuration cases passed, 0 failed, 0 skipped. The temporary package-free project compiled the repository's options and configuration test files directly. |
| `dotnet test tests/Orchestrator.Providers.Codex.Tests --disable-build-servers -m:1 -p:UseSharedCompilation=false` | 0 | Four project build outputs and 222/222 existing application tests passed, 0 failed, 0 skipped. Restore was up to date and emitted no warnings. |
| `python3 -I -B scripts/postgresql/test_offline.py` | 0 | 39/39 offline PostgreSQL setup script tests passed, 0 failed, 0 skipped. |
| `bash scripts/verify.sh` | 1 | Build exit 1 before compilation. Zero projects built out of eight registered, zero build warnings and two NuGet restore errors. The script skipped its solution-wide test command. |
| `dotnet sln EngineeringOrchestrator.slnx list` | 0 | Eight registered projects, including the offline persistence harness. |
| `bash -n scripts/verify.sh` | 0 | Shell syntax validated. |
| `git diff --check` and `git diff --cached --quiet` | 0 each | Tracked changes passed whitespace checks and the index matched HEAD. |

The verification script's AWK checks were also exercised with synthetic output. They accepted complete application and persistence summaries with distinct passes and rejected missing suites, duplicate passes and duplicate summaries. A static project-file check confirmed the exact package pin and one-way dependency on Core. The new and previously untracked files updated in this phase passed a separate whitespace check.

## Package and audit evidence

NuGet Gallery lists Npgsql 10.0.4 as stable with native .NET 10 assets and does not mark that version vulnerable. The Npgsql maintainer advisory GHSA-x9vc-6hfv-hg8c lists affected versions through the 8.0 line, outside 10.0.4. This is package-level metadata and advisory evidence. Restore attempted direct and transitive NuGet auditing with auditing enabled and no warning suppressions. The original feed resolution failure prevented that run from auditing the resolved dependency graph. The later operator audit succeeded as recorded above. The macOS `CSSM_ModuleLoad` message appeared in both successful and blocked .NET invocations, separately from the NuGet errors. [NuGet Gallery](https://www.nuget.org/packages/Npgsql/10.0.4) · [Maintainer advisory](https://github.com/npgsql/npgsql/security/advisories/GHSA-x9vc-6hfv-hg8c)

## Scope and remaining checks

The independent configuration cases cover the four configured identities, crossover and administrator rejection, required credentials, port and timeout bounds, pool ordering and role limits, loopback-only plaintext, verified TLS configuration, and redacted validation and string output. The connection source was reviewed against the pinned Npgsql APIs. Its lazy construction, ownership, disposal and pre-cancellation tests passed in the subsequent operator run.

This phase used synthetic credentials. No real database connection, Keychain access, authentication-file access, provisioning, host configuration change, inference or external spending occurred. The 46 manual database security checks are historical Phase 8.2 evidence. The PostgreSQL client path and a fresh installation of the reusable provisioning scripts still need separately authorised live verification. [Phase 8.2 evidence](phase-08.2.md)
