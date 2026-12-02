# Phase 7.3 · Offline verification

Verified on Apple Silicon macOS with .NET SDK 10.0.404 and existing restore assets. The policy tests used static fake provider registrations, synthetic scopes and the Codex descriptor. They started no subprocess or provider. The existing regression cases continued to use fixture subprocesses. No live inference, external spending or cloud provisioning occurred. Verification did not restore packages or refresh NuGet audit data.

## Commands

```bash
dotnet test tests/Orchestrator.Providers.Codex.Tests/Orchestrator.Providers.Codex.Tests.csproj --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false
dotnet build EngineeringOrchestrator.slnx --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false
dotnet test EngineeringOrchestrator.slnx --no-build --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false
git diff --check
git diff --cached --check
```

| Check | Exit code | Outcome |
| --- | --- | --- |
| Targeted project tests before the explicit workspace root regression case | 0 | 70 passed, 0 failed, 0 skipped. |
| Final solution build | 0 | Six projects built with 0 warnings and 0 errors. |
| Final solution tests | 0 | 71 passed, 0 failed, 0 skipped. All 47 prior cases and all 24 Phase 7.3 cases passed. |
| Git whitespace validation | 0 | Tracked comparisons passed. Separate no-index checks on untracked Phase 7.3 files produced no whitespace diagnostics. |

The policy cases verify default deny, caller grant and task scope separation, access dimension and allowlist checks, workspace bounds and path validation, registered enablement, capability states, approval precedence, telemetry and preventive controls, profile requirements, sanitised deterministic decisions, and no factory invocation.

Verification covers static eligibility. Coordinator-wide enforcement and runtime filesystem containment remain planned. No new live Codex enforcement guarantees were verified. [Phase 7.3 implementation](../implementation/07.3-execution-policy.md)
