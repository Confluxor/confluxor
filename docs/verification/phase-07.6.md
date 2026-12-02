# Phase 7.6 · Offline verification

.NET SDK 10.0.404 on the workspace host.

| Command | Exit code | Result |
| --- | ---: | --- |
| `dotnet test tests/Orchestrator.Providers.Codex.Tests/Orchestrator.Providers.Codex.Tests.csproj --disable-build-servers -m:1 -p:UseSharedCompilation=false` | 0 | 200 passed, 0 failed, 0 skipped |
| `bash scripts/verify.sh` | 0 | Solution build exited 0 and built six projects with 0 compiler warnings and 0 errors. The offline test command exited 0 with 200 passed, 0 failed and 0 skipped. The script confirmed distinct test execution. |
| `git diff --check` and `git diff --cached --check` | 0 each | Tracked whitespace checks passed. Per-file `git diff --no-index --check /dev/null <file>` checks for Phase 7.6 untracked files returned 1 for differences and emitted no whitespace diagnostics. |

The solution build reported two `NU1900` warnings while restoring and building the test project because the NuGet vulnerability data feed was unreachable. These are audit warnings. NuGet auditing stayed enabled. Restore also emitted a host `CSSM_ModuleLoad` diagnostic. Live vulnerability-feed validation was unavailable.

## Verified offline

- All 174 baseline cases ran. The 26 new cases cover timed quota replies, cache access and sparse merges, missing and stale evidence, capability and authorisation denials, catalogue and budget ordering, and supported request settings.
- The production descriptor denied the authorised smoke request before the fake executable was launched. Missing command-line authorisation also caused zero subprocess invocations. Health and discovery continued through the fake app-server.
- Successful synthetic execution progressed through one app-server start, health, catalogue, pre-execution quota, subscription login check, one exec invocation and post-execution quota. The fake invocation trace, received stdin and subprocess arguments verified ordering, model, reasoning effort, read-only sandbox, default tier and selected hardening settings. Login and project-rule failures independently blocked inference. The secondary registry factory recorded zero acquisitions.
- Fixture results exercised accepted execution and rejection for a wrong response, observed tools, incomplete coverage, missing token consumption, and unavailable or cached post-execution quota. Output checks covered account-adjacent credit identifiers, session and event data, raw response text and workspace paths.
- Fake processes confirmed caller cancellation, coordinated catalogue timeout and termination after dispatch timeout. The existing offline suite continues to cover provider process, protocol, registry and policy edge cases.

## Live status

No real Codex processes, inference, AWS APIs, authentication files, host configuration changes, reset-credit redemption or external spending were involved. Synthetic preventive capabilities were confined to fixtures. The coordinated production smoke request is ineligible for controlled live verification. It fails static execution policy with `CapabilityIncompatible`, `CapabilityUnknown` and `BlocksFilesystemRead`. Historical Phase 6 production discovery and direct execution evidence remains applicable to those paths. [Phase 6 evidence](phase-06-discovery.md) · [Phase 7.6 implementation](../implementation/07.6-codex-coordinator.md)
