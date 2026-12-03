# Milestone B verification status

**Local acceptance passed; hosted candidate verification pending.** The exact
three-file patch was approved, all preimages verified, applied, and all postimages
and modes verified. Both affected suites and full regression passed. No previously
passing protected test failed. B remains private and unmerged; no C work is authorized.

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

## Remaining acceptance

Publish the locally accepted candidate privately to trigger the existing six-target
workflow, verify its exact checkout/tree, architecture and actual counts, then record
and publish B closure. Any later closure documentation tip needs its own required
hosted checks. No merge, public release, live inference or additional spending is
part of B acceptance. Milestone C must not start.

Detailed logs, commands, hashes and checkpoints remain local under
`diagnostics/b-acceptance-20261203T193355Z/` and the retained
`diagnostics/b-implementation-20261203T174000Z/`. Raw logs are not publication assets.
[Implementation and limits](../implementation/milestone-b.md) ·
[Architecture decision](../adr/0021-atomic-accounting-and-durable-scheduling.md)
