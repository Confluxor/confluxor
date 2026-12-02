# Phase 7.4 · Offline verification

Verified on Apple Silicon macOS with .NET SDK 10.0.404 and existing restore assets. The budget cases use fake registrations, synthetic quota and capacity, and the static Codex descriptor. They launch no provider subprocesses. Existing adapter regressions use fixture subprocesses. No live inference, spending, cloud provisioning, package restore or NuGet audit refresh occurred.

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
| Targeted suite after correcting quota duration validation | 0 | 115 passed, 0 failed, 0 skipped. |
| Final solution build | 0 | Six projects built with 0 warnings and 0 errors. |
| Final solution tests and harness output validation | 0 | 115 passed, 0 failed, 0 skipped. Harness output contained 115 distinct pass lines and one summary. All 71 existing cases and 44 budget cases passed. |
| Tracked and index whitespace validation | 0 | Both Git whitespace commands passed. |
| New file whitespace validation | 0 | Wrapper checked each new Phase 7.4 file with `git diff --no-index --check`. Exit 1 with empty diagnostics is expected for a new file. |

The new tests cover grants, funding, prepaid balance, metered spending, all six monetary scopes, currencies, independent usage-credit accounting, quota reserves and exhaustion, reset and freshness semantics, missing and contradictory evidence, duplicate buckets, spend controls, token totals, duration, attempts, local capacity, overflow, precedence and deterministic timestamps. The registry factory invocation count remained zero. Codex remains agent-only and its static metadata supplies no confirmed credit prevention.

This verifies the policy over supplied evidence. Enforcement on direct provider calls, provider-side caps, coordinator integration, atomic reservation and actual-use reconciliation remain outside this phase. [Phase 7.4 implementation](../implementation/07.4-budget-policy.md)
