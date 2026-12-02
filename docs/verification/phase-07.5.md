# Phase 7.5 · Offline verification

Verified on Apple Silicon macOS with .NET SDK 10.0.404 and existing restore assets. Coordinator cases use synthetic providers, factory and method invocation evidence, quota snapshots and a controlled clock. They launch no provider subprocesses. Existing adapter tests use fixture subprocesses. No live inference, external spending, cloud provisioning, package restore or audit refresh occurred.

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
| Targeted harness before the final approval and workspace cases | 0 | 172 passed, 0 failed, 0 skipped. |
| Final solution build | 0 | Six projects built with 0 warnings and 0 errors. |
| Final solution tests | 0 | 174 passed, 0 failed, 0 skipped. |
| Harness output validation | 0 | 174 distinct pass lines and one matching summary. All 115 existing and 59 new cases passed. |
| Git whitespace validation | 0 | Tracked, index and new or previously untracked phase files checked. |

Offline tests verify static denials before initialisation, approval and budget precedence, the monetary dispatch prohibition, selective discovery, stale and incomplete quota, reset evidence, fresh final budget decisions, exact constraint binding, preventive checks, one attempt, and no retry or fallback. They verify cancellation at acquisition, health, quota and dispatch, plus coordination and execution deadlines when provider operations or cancellation callbacks remain active. They check registry reuse and shutdown ownership, concurrent request isolation, sanitised evidence, result acceptance and inclusive resource accounting.

Live adapter behaviour, Codex quota observation provenance, runtime filesystem enforcement, hard credit prevention, atomic reservations and bounded registry shutdown remain unverified or outside this phase. [Phase 7.5 implementation](../implementation/07.5-execution-coordinator.md)
