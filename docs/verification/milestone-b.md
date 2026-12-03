# Milestone B verification status

**Accepted within documented B scope; private and unmerged.** Exact protected
approval is applied. Full local regression, retained database acceptance and all six
native hosted targets passed. No protected test failed. Milestone C has not started.

## Exact candidate hosted acceptance

Candidate `d2f004784e7b2ac28ee64bd3fd1893ee73fde3d0`, tree
`50e4bc9a6fbcb1a060bb78846c7b6170493e3709`, passed
[run 47188101684](https://github.com/mmeshref/orchestrix/actions/runs/47188101684)
on [private draft PR #2](https://github.com/mmeshref/orchestrix/pull/2).
Every job checked out test merge `64554d9875ab00fdb2b4660628fefb1b14432452`, whose
parents are main `e6420443430e8880272f952968fd78b0869584ff` and that exact candidate.
Its tree is identical to the candidate tree. The archived logs verify actual runtime
identifiers and architectures, not merely runner labels.

| Native target | Verified RID / architecture | Passed | Failed | Skipped |
| --- | --- | --- | --- | --- |
| macOS ARM64 | `osx-arm64` / `arm64` | 79 | 0 | 0 |
| macOS x64 | `osx-x64` / `x64` | 79 | 0 | 0 |
| Linux x64 | `linux-x64` / `x64` | 78 | 0 | 1 |
| Linux ARM64 | `linux-arm64` / `arm64` | 78 | 0 | 1 |
| Windows x64 | `win-x64` / `x64` | 74 | 0 | 5 |
| Windows ARM64 | `win-arm64` / `arm64` | 74 | 0 | 5 |
| Full reference regression | macOS ARM64 | 392 | 0 | 0 |
| Independent Python suites | Linux x64 | 36 | 0 | 0 |
| Core architecture gate | Linux x64 | Gate passed | — | — |

**Hosted total: 890 passed, zero failed, 12 skipped; all nine jobs passed.** Each
native target passed all 39 new B checks, the 25 baseline checks and its applicable
P.2 checks. Linux skips only the macOS ACL case. Windows skips the five unsupported
mounted-secret filesystem runtime cases while its capability-denial check passes.
These are unchanged P scope boundaries; no new B test was skipped. Configuration
probes passed on every target. The reference build reports nine solution projects;
all 45 build commands report zero compiler warnings/errors. The checkout action's
Node runtime deprecation warning is separate from compiler/test results.

The log archive SHA-256 is
`379ba92bcf58472686e2a6278050edc3880d126cc01b28b61648795712511f3d`.
The sanitized run/job/merge metadata SHA-256 is
`45c6d7845bd508662abaabd1a94f7602caf76b9740e58b967191039fe101e725`.
Raw logs remain local. The first log-parser attempt did not recognize Windows'
quoted `git.exe` path; the corrected parser verified the same immutable archive.
This was not a product or protected-test failure.

The separate trusted-integrity run `47188101765` failed at App-token creation
because `client-id` was empty. It did not evaluate the candidate and is not a PASS.
This is H's previously recorded operator activation gate; local exact approval
reconciliation remains a separate acceptance requirement and passes.

## B criteria mapped to evidence

| Criterion | Implementation and acceptance evidence |
| --- | --- |
| Atomic budgets and resource reservations | `SchedulingTransaction` plus transactional PostgreSQL storage; all matching scopes reserved together; 20 competing database admissions across two pools respect capacity two. |
| Distinct accounting units | Explicit currency, credits, quota windows, tokens, duration, attempts and occupancy; additive unit/funding rejection checks pass on six native targets. |
| Actual-use reconciliation | Append-only numerical evidence, retained unknown holds, final usage counted once and overruns recorded; pure and both-lineage live checks pass. |
| Durable queue, eligibility and deferral | Persisted references, priorities and explicit eligibility; restart/deferral checks pass. Trusted composition supplies current grants; no prompt or credential is persisted. |
| Leases and crash recovery | Unique token/epoch fencing; expired undispatched work requeues within claim limits; dispatch intent never becomes automatic retry authority. |
| Idempotency and uncertainty | Exact replays cannot invoke again or double-count settlement. Both database lineages retain real committed intent when application acknowledgement is lost. |
| Execution integration | Existing coordinator receives only fresh acknowledged intent; real database/synthetic-provider handoff passes. Policy and monetary denials remain intact. |
| Migration/security compatibility | New 3/1003 SQL only; old hashes unchanged; replay, rollback and runtime privilege denials pass on both local lineages. |
| Independence, defaults and cryptographic agility | Core check passes; no new dependency or platform coupling; configurable bounds and original defaults preserved; versioned owned formats and immutable hashes retained, no PQ claim. |
| Governance and publication | Exact approved three-file identities match; historical raw receipts preserved; candidate and closure use the private B branch without merge or C work. |

## Verified predecessor

P closure commit `bda2994d386031d83e3162023910827a366a06e2`, tree
`cb3e990bb5717ebbca1cac717b2dbbdefdb1ff6e`, passed all nine jobs in
[closure run 47163642452](https://github.com/mmeshref/orchestrix/actions/runs/47163642452).
GitHub tested merge `f0b72850bc42fa63dc7c254b92c61e27b671eb94`; its parents and tree
matched main plus that exact closure candidate. There were 656 passes, zero
failures and 12 documented platform skips. The run log archive SHA-256 is
`51a64a4463f185497b0708eabeb9f45dfd664a409c40979177a81fe504ae4ab0`.
[Private draft PR #1](https://github.com/mmeshref/orchestrix/pull/1) is unmerged.

Authenticated billing before the closure push showed $0.51 of $12 included
compute used, $11.49 remaining, and $0 net billable Actions usage. The existing
$0 paid Actions budget remained unchanged. This is a timestamped observation,
not a claim of the current remaining balance. Recheck capacity before B's hosted
run. The trusted integrity App still fails before evaluation; H retains its
previous operator-activation gate. P closure does not claim remote enforcement.

## B checks executed on native macOS ARM64

| Check | Command or entry point | Result |
| --- | --- | --- |
| Full solution build | `dotnet build Orchestrix.slnx --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false` | Exit 0; 9 projects; 0 warnings/errors |
| Core queue/accounting | Additive `MilestoneBChecks.cs` through `PortableEntryPoint.csproj` | Exit 0; 26 passed, 0 failed/skipped |
| Scheduled coordinator handoff | Additive `MilestoneBDispatchChecks.cs` through the same SDK project | Exit 0; 10 passed, 0 failed/skipped |
| Catalog/adapter checks | Default portion of `MilestoneBDatabaseChecks.cs` | Exit 0; 3 passed, 0 failed/skipped |
| Existing persistence contracts | `dotnet tests/Orchestrix.Persistence.Tests/bin/Debug/net10.0/Orchestrix.Persistence.Tests.dll` | Exit 0; 87/87 passed |
| Existing P.2 contracts | `MilestoneP2Checks.cs` through the SDK project | Exit 0; 15 passed, 0 failed/skipped |
| Existing application contracts | `dotnet tests/Orchestrix.Providers.Codex.Tests/bin/Debug/net10.0/Orchestrix.Providers.Codex.Tests.dll` | Exit 0; 231/231 passed |
| Existing database-script contracts | `python3 -I -B scripts/postgresql/test_offline.py` | Exit 0; 74 passed |
| Existing independent suites | Each `tests/independent/*/test_*.py` with `python3 -I -B` | Exit 0; 30 governance + 3 schema + 3 runner-preservation passed |
| Existing portable baseline | `verification/MilestonePChecks.cs` through the SDK project | Exit 0; 25 passed, 0 failed/skipped |
| Core independence | `python3 -I -B governance/architecture.py src/Orchestrix.Core/Orchestrix.Core.csproj` | Exit 0 |
| Isolated PostgreSQL integration | Explicit `MilestoneBDatabaseChecks.dll --fresh-isolated-test <loopback-port>` | Exit 0; 18 live local groups plus the 3 offline checks above |

**Local acceptance: 507 offline + 18 retained local database groups = 525 passed,
zero failures/skips.** The affected 87-test persistence and 15-test P.2 suites passed
first, followed by the full reference regression, portable suites and independent
checks. The unchanged database implementation and additive fixture hashes match
the retained acceptance receipt, so database provisioning was not repeated.

The current run used `bash scripts/verify-milestone-offline.sh`,
`python3 -I -B scripts/check-portable.py tests`,
`python3 -I -B scripts/check-portable-p2.py`, the three independent Python suites,
and the Core architecture checker. All exited 0. Existing counts are 231 application,
87 persistence, 74 scripts, 36 independent, 25 portable baseline and 15 P.2; new B
suites add 26 accounting, 10 dispatch and 3 database-contract checks.

Before candidate publication, authenticated billing showed $0.98 of $12 included
compute used, **$11.02 remaining**, $0 net billable Actions usage and the existing
$0 paid Actions budget blocking additional usage. No settings were changed. The
existing workflow timeout/rate estimate is at most $3.995 per run; two runs fit
that observed allowance. Capacity must be rechecked before a later push.

The additive checks were built with isolated outputs using the existing approved
SDK project, without changing its registration. Four projects built for each
standalone entry point. Initial sandbox restore attempts reported NU1900 network
audit warnings; normal approved network retries completed with zero warnings/errors.
No package or dependency version changed.

New tests first reproduced six candidate defects: expired windows disappearing,
partial usage being finalized early, unresolved zero reservations, inconsistent
terminal snapshots, fractional token capacity, and funding-specific accounts
constraining unrelated funding. Each was corrected and the expanded additive
suite passed. Those were newly authored B tests, not failures of protected tests.
One initial adapter compile failed because a lambda parameter named `_` captured
a discard assignment; it was corrected before the successful builds.

## Database evidence scope

A fresh local PostgreSQL 17 container used loopback-only publication and synthetic,
ephemeral test credentials over private stdin. Both legacy and portable test-only
identities applied all three migrations, validated checksums and replayed without
additional writes. No existing reference, production or external database was used.
The fixture was stopped and automatically removed.

For each lineage nine groups verified fresh migration/replay, queue identity replay,
20 competing admissions across two independent pools with a limit of two, rollback
including an earlier account write, unknown-use holds and idempotent late settlement,
restart/expired-lease fencing, lost application acknowledgement after a real committed
intent, the full scheduling-to-durable-coordinator path with a synthetic provider,
and five runtime privilege denials. Actual external provider dispatch was not used.
The acknowledgement fault is injected after the real storage commit; it does not
claim a newly verified PostgreSQL wire-level COMMIT fault. P's prior migration fault
receipts remain unchanged and separate.

## Git and immutable-input verification

The raw audit against trusted historical base
`1365ce36cd84a3e68fda39ebe8262ae89ebf3c22` remains exit 1. It now lists 12 entries:
the ten unchanged, previously reconciled P entries plus two approved persistence-test
changes. The P.2 suite was absent at that historical base and is an allowed additive
file there. A supplemental comparison against accepted P closure `bda2994` detects
all three B protected changes and also returns raw exit 1. Neither comparison is
called a raw PASS or substituted for the trusted historical baseline.

**Local exact-approval reconciliation exits 0.** All three before/after blobs,
modes and SHA-256 identities match the operator-approved patch
`a322c45e900c3e2468a384e5883804d42e6293ec7ea60c24decf5632029eec2e`.
Forward applicability, application and reverse applicability exited 0. Original
filesystem permissions were preserved. The checker remains
`6bed444174c88c36451f895557ce440666e6e05b`; no baseline or protected control changed.
[Exact identity ledger](milestone-b-integrity.md) preserves approval separately from
application, regression and hosted verification. All four prior SQL resources and
root LICENSE bytes remain unchanged. Earlier raw receipts are preserved in place.

The legacy A live harness now explicitly selects only migrations through 2, preserving
its original checksum-authorized boundary. B's separate disposable-test entry point
does not authorize reference or production migrations.

## Closure publication and stop boundary

The source candidate above is accepted and privately published. This documentation
closure changes no product or protected inputs. Its own required hosted workflow
must also pass before the final B acceptance report. The report and immutable local
closure receipt identify the final tip and run; [PR check history](https://github.com/mmeshref/orchestrix/pull/2/checks)
retains that separate exact-tree result. No source/test suite is silently attributed
to a different tree.

Before this closure push, billing showed $1.51/$12 included compute used,
**$10.49 remaining**, $0 billable Actions usage and the unchanged $0 paid budget.
No live inference, additional spending, production/reference database mutation,
credential change, merge or public release occurred. Stop after B; do not start C.

Known limits remain the single transition lock/full-ledger load, unmeasured
high-volume performance and retention, external database deployments, unattended
operation and actual provider usage. Monetary invocation remains disabled. Local
PostgreSQL acknowledgement injection follows a real commit; it is not a new claim
of PostgreSQL wire-level COMMIT fault acceptance. Provider and OS independence do
not establish acceptance for every optional deployment adapter.

Detailed logs, commands, hashes and checkpoints remain local under
`diagnostics/b-acceptance-20261203T193355Z/` and the retained
`diagnostics/b-implementation-20261203T174000Z/`. Raw logs are not publication assets.
[Implementation and limits](../implementation/milestone-b.md) ·
[Architecture decision](../adr/0021-atomic-accounting-and-durable-scheduling.md)
