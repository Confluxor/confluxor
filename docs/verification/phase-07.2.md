# Phase 7.2 · Offline verification

Verified on Apple Silicon macOS with .NET SDK 10.0.404 and existing restore assets. Verification used fake providers, a fixture Codex process and synthetic data. No live Codex executable, inference, external spending or cloud provisioning was involved.

## Commands

```bash
dotnet test tests/Orchestrator.Providers.Codex.Tests/Orchestrator.Providers.Codex.Tests.csproj --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false
dotnet build EngineeringOrchestrator.slnx --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false
dotnet test EngineeringOrchestrator.slnx --no-build --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false
git diff --check
```

The smoke checks invoked the SDK by its absolute path with the built `CodexSmokeTest.dll`. Help and `execute --model fixture --effort medium` used an empty executable search path. The `health` check used a temporary search path containing only a `codex` wrapper that forwarded arguments to the built test executable. No authorised execution command was run.

| Check | Exit code | Outcome |
| --- | --- | --- |
| Targeted suite before Phase 7.2 changes | 0 | 32 passed, 0 failed, 0 skipped. |
| Targeted suite after implementation | 0 | 47 passed, 0 failed, 0 skipped. |
| Solution build | 0 | Six projects built, 0 warnings, 0 errors. |
| Solution tests | 0 | 47 passed, 0 failed, 0 skipped. All 32 existing cases passed. |
| Smoke CLI help | 0 | Printed usage. |
| Smoke CLI execution without authorisation | 2 | Expected rejection. The guard assertion passed. |
| Smoke CLI fixture health | 0 | Acquired Codex through the registry and reported healthy after a fixture catalogue response. |
| Git whitespace validation | 0 | Tracked diff and new Phase 7.2 files passed. |

The 15 added cases cover registration and snapshots, duplicate and unknown identifiers, disabled acquisition, confirmed mode filtering, deferred startup, shared success and failure, explicit retry, caller and shutdown cancellation, late factory completion, ownership and disposal, static Codex discovery and fixture-backed acquisition.

Live behaviour through the registry remains unverified. The verification reused local restore assets and did not restore packages or refresh NuGet audit data. Factory cooperation determines shutdown latency. [Lifecycle and ownership](../implementation/07.2-provider-registry.md#acquisition-and-shutdown)
