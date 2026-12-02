# Phase 7.7.2 · Offline verification

Verified with .NET SDK 10.0.404.

| Command | Exit code | Result |
| --- | ---: | --- |
| `dotnet build tests/Orchestrator.Providers.Codex.Tests/Orchestrator.Providers.Codex.Tests.csproj --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false` | 0 | Four projects built, 0 compiler warnings and 0 errors. One cached NuGet audit warning. |
| `dotnet tests/Orchestrator.Providers.Codex.Tests/bin/Debug/net10.0/Orchestrator.Providers.Codex.Tests.dll --policy-compatibility` | 0 | 13 passed, 0 failed, 0 skipped. |
| `bash scripts/verify.sh` | 0 | Solution build and offline test command each exited 0. Six projects built with 0 compiler warnings and 0 errors. The script confirmed 213 distinct offline passes, 0 failures and 0 skips. |
| `git diff --check` and `git diff --cached --check` | 0 each | Tracked and staged whitespace checks passed. |
| `git diff --no-index --check /dev/null <file>` | 1 per file | Phase 7.7.2 untracked additions and edits differed from an empty file and emitted no whitespace diagnostics. |

The full build reported two `NU1900` warnings because the vulnerability data feed was unreachable. NuGet auditing stayed enabled. Current vulnerability data could not be verified.

## Regression evidence

- Nine separate cases restore one actual Codex preventive declaration or omission at a time in an otherwise compatible synthetic descriptor. Each confirms the exact isolation guarantee and reason for rejection, zero acquisitions and zero dispatch attempts. The other eight controls are confirmed only in the fixture. The request still requires telemetry and retrospective zero observed activity.
- A separate synthetic case marks task network prevention unverified and verifies rejection before acquisition. Exact workspace read access with explicit caller grants is rejected with `PolicyBindingUnsupported` using the production descriptor. Workspace roots without exact paths fail independently for read-only and workspace-write requests.
- The strict smoke composition supplies a recipient, fixed input and a subscription grant. Independently adding task network access, onward disclosure or external effects without caller grants fails with `AccessNotAuthorised`.
- The full suite retains all 200 Phase 7.6 tests, including disabled-provider inactivity, monetary dispatch denial after eligible budget preflight, the production-descriptor strict smoke denial with zero subprocess launches, and direct adapter compatibility through fake processes. [Phase 7.6 baseline](phase-07.6.md)

## Production status

Production coordinated Codex execution remains blocked for the strict smoke case and the proposed bounded engineering agent profile. The strict request is ineligible as a live connectivity test. Fixture evidence covers policy decisions. Runtime containment remains unverified.

No live inference, real provider subprocesses, authentication-file access, AWS calls, host configuration changes, credit redemption or external spending occurred. [Sanitised audit](phase-07.7.1-security-audit.md) · [Policy clarification and remaining limitations](../implementation/07.7.2-policy-clarification.md)
