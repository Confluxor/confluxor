# Phase 7.1 · Offline verification

Verified on Apple Silicon macOS with .NET SDK 10.0.404. Builds used existing restore assets. The harness used fake Codex subprocesses and synthetic fixtures. This phase performed no live inference, infrastructure provisioning, or external spending.

## Commands

```bash
dotnet test tests/Orchestrator.Providers.Codex.Tests/Orchestrator.Providers.Codex.Tests.csproj --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false
dotnet build EngineeringOrchestrator.slnx --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false
dotnet test EngineeringOrchestrator.slnx --no-build --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false
git diff --check
```

| Check | Exit code | Outcome |
| --- | --- | --- |
| Targeted tests before adding the mode guard | 1 | 31 passed. The rejection test detected a fake login invocation. |
| Targeted tests with the mode guard | 0 | 32 passed, 0 failed, 0 skipped. |
| Solution build | 0 | Six projects built, 0 warnings, 0 errors. |
| Solution tests | 0 | 32 passed, 0 failed, 0 skipped. All 29 existing cases passed. |
| Git whitespace validation | 0 | No whitespace errors. |

The three added cases check the capability declaration, the existing request and execution interface with the default mode, and rejection of pure inference and undeclared enum values through both Codex execution entry points. The rejection test checks that neither the fake login nor the fake execution subprocess ran. The connected provider opens its discovery subprocess before receiving an execution request.

Pure inference has no runtime adapter in this phase. Complete external tool isolation and complete tool-event coverage remain unverified. Phase 6 retains the earlier live evidence for Codex discovery and agent execution. [Phase 6 verification](phase-06-discovery.md)
