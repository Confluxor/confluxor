# V04 runtime acceptance

Private main and the V03 baseline were synchronized at `b1bb6b977c01d270406943bcc572e4f2e56e7531` when the lifecycle helper created `milestone/v04` in a separate disposable checkout. The primary checkout had one local branch and one worktree. The V03 diagnostic checkout remains intact. The initial V04 inventory contained 58 applicable suites, including the 55 retained from V03. The corrective inventory adds a mandatory PostgreSQL verification-infrastructure suite. Integration requires all 59 suites on the clean candidate. All 29 findings remain release-blocking in the matrix. Implementation, deterministic checks, native infrastructure acceptance and real provider or deployment acceptance have independent dispositions.

## Installed scenario

The registered journey publishes the management worker and CLI. It applies the portable migrations to a fresh private PostgreSQL cluster and uses scoped identities. Real worker loops receive answered clarifications, establish leases, create candidates, execute deterministic checks and independently dispatch review. The fixture verifies all four funding configurations against the ledger and checks scoped investigation, cost, role attribution, conditional stages, incident acknowledgement, delivery and restart. A fifth paid author receives a response missing its charge amount. The assertions require a reconciliation job, retained workspace hold, unknown USD and no second dispatch after restart. Existing journeys retain failed, cancelled, clarified and interrupted tasks. All provider recipients are synthetic loopback services.

The paired installed benchmark launches its own disposable worker and databases. It measures resource use, compares scoped pages and receiver event identities, and exercises outage, restart and recovery. Native Chromium exercises the portal with separately labeled fixture datasets. Installed data provenance and rendered UI acceptance are independent gates.

## Initial fixed candidate

`python3 -I -B scripts/verify-v02.py` tested clean revision `63fe4eb17ff0fa5be154d2e61ea906b5987bb1b7` with stable inputs. It exited 1. Of 58 applicable suites, 50 passed and eight failed. Six previously gated categories remained explicitly excluded and zero mandatory suites were marked unavailable. The solution build exited 0, built 15 projects, and reported four warnings and zero errors. Six PostgreSQL fixtures failed at disposable cluster creation. The first failures reported `shmget: Operation not permitted` and later attempts reported `No space left on device` while allocating shared memory. Neither message certifies a storage-capacity problem. Both Chromium launches failed at macOS Mach rendezvous registration with error 1100 before rendering. None of those eight gates received acceptance credit.

Independent checks included the four synthetic TLS funding profiles, authenticated T06 and T08 HTTP servers, client scripts, deployed CLI packaging, controlled quality/cost/latency/routing changes, Core dependency checks, protected assets and immutable migrations. The private development integrity diagnostic recorded authorized changes and zero immutable violations. The SQL-only PostgreSQL 17.5 WebAssembly check additionally passed all 13 migration boundary states, privileges, atomic rollback, late delivery, review, incident, task timing and scoped query scenarios using production SQL. It exercises no native client, server lifecycle, PostgreSQL network authentication or process concurrency. Reproduction is in the [event contract](v04-observability-contracts.md).

During focused development the persistence exact-migration-list assertion detected a stale expected catalog. Its update added the new migrations while preserving historical hashes. Compile failures from incomplete concurrent changes were corrected before the fixed candidate. Trace tests caught a lost implicit parent, corrected by preserving the actual parent context. A health query denied under runtime privileges was replaced by the permitted database statistics view. A direct Kestrel test invocation timed out without the runner's macOS file-watcher settings. The registered run passed. The first RSS probe returned zero from an unsupported peak counter and now polls actual working set. The [performance receipt](v04-performance.md) distinguishes measured overhead from outstanding gates.

## Independent native run on 5 December 2026

The clean native run at `ee0057e9f3002deda1023c6833b6d07fb6b7f4b9` exited 1 with stable inputs. Its receipt is `diagnostics/v02/verification-hiflmdix/summary.json`. Of 58 applicable suites, **57 passed and one failed**, with zero unavailable and six separately gated exclusions. All PostgreSQL persistence suites passed. The installed engineering runtime passed four methods, the engineer and reporting portals passed 23 and 14 rendered checks, and observability and runtime telemetry passed nine and 19 checks. Historical serialization, migration integrity, Core independence and private development integrity passed.

The sole failure, `v04-paired-runtime`, returned exit 1 after completing the workload. Its log points to `diagnostics/v04/paired-6zrh1_yw/summary.json`. It and `diagnostics/v04/paired-u68byryv/summary.json` exceeded the original incremental idle CPU limit. Both retained 570/570 measured events and passed the other seven targets. [Measured values and order](v04-performance.md#completed-native-pairs)

In the prior failed setup, PostgreSQL reported `shmget(..., size=56, 03600)` with `No space left on device`. The operator observed 32 allocated System V shared-memory identifiers against SHMMNI 32. Under separate authority the operator removed 30 individually inspected segments, preserved the active Homebrew server and one suspect segment, and confirmed native initialization succeeded. The historical origin of each orphan remains unverified. The native run started and ended with two allocated identifiers, a net change of zero. These are operator observations alongside the regression receipt. [Host diagnosis and remediation](../troubleshooting.md#disposable-postgresql-verification)

## Native verification

Run this command in a native terminal on the reference Mac with the retained candidate checkout, the installed .NET 10 and PostgreSQL 17 tools, and the existing pinned browser cache. The test runner uses disposable databases, generated local identities, local browser sessions and loopback synthetic recipients. It saves a revision-bound summary under `diagnostics/v02/verification-*/summary.json` and writes the benchmark receipt under `diagnostics/v04`.

```sh
cd /private/tmp/orchestrix-v04 && test "$(git branch --show-current)" = milestone/v04 && test -z "$(git status --porcelain)" && test "$(git rev-parse HEAD)" = "$(git rev-parse refs/remotes/origin/milestone/v04)" && PATH="/opt/homebrew/opt/postgresql@17/bin:$PATH" PLAYWRIGHT_MODULE="/Users/mohamedmoshrif/Documents/Orchestrix/diagnostics/browser-tools/node_modules/playwright" PLAYWRIGHT_BROWSERS_PATH="/Users/mohamedmoshrif/Documents/Orchestrix/diagnostics/browser-tools/browsers" python3 -I -B scripts/verify-v02.py
```

Retain the full summary, PostgreSQL preflight receipt, both ordered benchmark pairs and the exact commit. A failed assertion needs diagnosis against that candidate. Proceed to private integration and branch retirement only after the mandatory suite, budget and integrity gates pass. Separately authorized real inference and deployment remain on the [V08 register](v03-live-acceptance-register.md). The repository remains private with its three verification workflows disabled.

## Historical implementation receipt at 402e790

The complete registered runner tested clean implementation revision `402e790313271e1e26858ee162f358eab4ce0a7a`. Its before/after input digest was `20971865394cef847dfc5a0d2605b043158e347f054835db9600f4b5ada187d7`. The command under Native verification ran with the existing pinned browser cache and exited 1. Of 58 applicable suites, **50 passed and eight failed at native setup**. Six categories remained separately gated. Zero mandatory suites were classified unavailable and no unexpected skip was accepted. Local diagnostics are in `diagnostics/v02/verification-ou6pm5va`. The subsequent receipt and matrix update changes only documentation.

| Failed mandatory suite | Exit | Failure before acceptance assertions |
|---|---:|---|
| `tests-independent-engineering-test_installed_runtime` | 1 | PostgreSQL shared memory: No space left on device |
| `tests-independent-persistence-test_b_postgresql` | 1 | PostgreSQL shared memory: No space left on device |
| `tests-independent-persistence-test_t05_postgresql` | 1 | PostgreSQL shared memory: No space left on device |
| `tests-independent-pilot-test_t07_postgresql` | 1 | PostgreSQL shared memory: No space left on device |
| `tests-independent-reporting-postgres-test_reporting_postgresql` | 1 | PostgreSQL shared memory: No space left on device |
| `browser-PortalBrowserChecks` | 1 | Chromium Mach registration denied (1100) |
| `browser-ReportingPortalBrowserChecks` | 1 | Chromium Mach registration denied (1100) |
| `v04-paired-runtime` | 1 | PostgreSQL shared memory: No space left on device |

The solution build exited 0 with 15 projects, four warnings and zero compiler errors. The build reported NU1510 for the existing hosting package and CA1416 at the existing Unix file-mode calls. The solution verification counted 231 application, 89 persistence, six context, eight managed-tool, ten routing and 74 database-script checks. Separate suites passed nine financial/quality/incident checks and 19 runtime telemetry checks. Scoped server coverage included 64 T06 assertions and 67 T08 assertions. The qualified synthetic provider fixture passed all four funding combinations. The loopback OTLP transport rejected a wrong root without delivery and delivered both signals with the authorized root. The [performance receipt](v04-performance.md) lists resource measurements and separate SQL-only latency evidence.

The Core dependency check and historical-migration verification passed. All 20 SQL migration blobs present in the trusted V03 baseline matched byte for byte. The private governance check against the supplied full baseline exited 0 with zero immutable violations. Git whitespace validation passed. Review of changed paths found no raw logs, keys, certificates, database dumps or generated benchmark receipts in the tracked change. For the exact changed-file manifest use `git diff --name-status b1bb6b977c01d270406943bcc572e4f2e56e7531 HEAD` in the candidate checkout.

The candidate is retained for native verification. Main stays at the V03 baseline and milestone retirement remains pending. The six separate gates cover live Codex, hosted draft publication, production database, target platforms, Docker containment and target deployment capacity. They require their own evidence or authority.

## Corrective gate

The registered database unittest runner stops later methods on a fixture prerequisite error and runs registered cleanup. A failed product assertion keeps subsequent methods eligible. The original 58 applicable suite identities are retained. The additional mandatory suite exercises the verification infrastructure without creating a database. The registered paired suite runs both execution orders and records each pair independently. An empty or failed arm, failed teardown, missed target or unexecuted mandatory suite leaves integration blocked.

The focused local runner wrote `diagnostics/v02/verification-dvkuld71/summary.json` on the development tree. Its single preflight identified PostgreSQL 17 and a sandbox denial of Darwin IPC inspection before `initdb`. The installed-runtime and reporting database suites were unavailable. All 14 deterministic fixture cases and seven runner cases passed. The focused runner exited 1 as required. This result tests the mandatory failure disposition. The full native gate must run on the clean committed revision.

The subsequent fixture suite added three passing cases for the manual paired benchmark lifecycle, for 17/17 total. These cover partial setup, an uncertain worker shutdown that aborts the next arm, and preserving a first-pair budget failure while measuring the opposite order. The focused SDK telemetry suite passed 24/24, including the network reader and history compatibility checks. The original numerical acceptance targets are unchanged.

The first corrective run at `e86a8ce1b2efba6071fb7bd76866688c1b6329c2` was interrupted (exit 130) after a final standalone TLS probe cleanup change. Its partial receipt is `diagnostics/v02/verification-pghd_ld0`. Only the subsequent clean candidate run counts toward the final gate. The TLS probe and installed benchmark both register receiver cleanup before later setup can fail.

## Extended native investigation and measurement correction

At `ce776a048c2cc8374c946248102623e9a2ffdcdc`, the independent
native regression receipt
`diagnostics/v02/verification-97hwygwo/summary.json`
recorded 58 passed suites and one failed performance suite.

PostgreSQL preflight passed. All functional, database, browser,
telemetry and integrity suites passed. IPC allocation was
unchanged.

The subsequent four extended native benchmark pairs passed
every original performance target. A separate steady-state
measurement also passed the incremental idle CPU target.

The registered benchmark now uses 60-second idle windows
while preserving the original thresholds, both execution
orders and one-second telemetry sampling.

See the extended investigation in
[v04-performance.md](v04-performance.md).

No performance exception has been granted. Final integration
remains subject to the complete registered regression.

## Extended sustained-throughput investigation

The independent 100-workflow investigation at
`a04aaed8ed7f41ad744091139edc172daa1fbd68`
passed all eight original performance targets in four
paired benchmarks covering both execution orders twice.

The earlier 58/59 registered regression and its throughput
failure remain recorded. The registered workload is increased
to 100 workflows per arm to improve sustained-load coverage.

All original performance thresholds remain unchanged.
No performance exception is granted.

See [performance evidence](v04-performance.md).
Final registered acceptance remains mandatory.


## Final independent native acceptance

The operator independently executed the complete registered
native regression against clean implementation revision
`c80903ea4e4c30c9cb37896f344d09450667bdac` on the reference macOS ARM64 host.

Receipt: `diagnostics/v02/verification-mumugdjp/summary.json`.

All 59 applicable mandatory suites passed, with zero failed
and zero unavailable. Six separately authorized categories
remained excluded. Regression exit code was zero.

PostgreSQL preflight, installed runtime, accounting,
authorization, browser checks, historical migration integrity,
Core independence and development governance passed.

Inputs remained stable and committed. System V IPC allocation
remained unchanged at two identifiers before and after execution.

The registered benchmark retained both execution orders,
100 measured workflows per arm, 60-second idle windows,
two workers, two concurrent clients and one-second sampling.

| Receipt | Order | Off runs/s | On runs/s | Throughput loss (%) | Idle CPU overhead (pp) | Result |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| `paired-pgkqvly8` | Off/on | 1.499385 | 1.614917 | -7.705327 | 0.884576 | Passed |
| `paired-_miznpy5` | On/off | 1.487906 | 1.537885 | -3.359061 | 1.216373 | Passed |

All eight original numerical acceptance criteria passed
independently in each benchmark pair.

The preceding targeted native verification also passed both
benchmark orders on the same implementation revision,
using receipts `paired-hmme_vj2` and `paired-r4k3syyc`.

No performance exception has been granted. Earlier failed
receipts remain historical evidence.

This establishes private local integration eligibility,
not production readiness or target-deployment capacity.

The reservation indexing correction preserves validation
semantics and eliminates repeated reservation collection scans.
Its isolated end-to-end performance contribution has not
been quantified reliably.

Full-ledger retrieval, global scheduling serialization,
repeated reconstruction, historical-state growth and
targeted authority-read efficiency remain architectural
scalability concerns requiring explicit follow-up before
production release.

Live provider qualification, hosted publication, production
database verification, cross-platform acceptance, isolated
Docker containment and target-deployment benchmarks remain
separately gated.

## Administrative closure

Private main integrated the tested implementation at documentation commit `008cf2482a19a285f591667ead21a1d1c29afc4f`. At reconciliation on 6 December, both main checkouts were clean at that revision. Both local inventories and the live remote had no V04 milestone branch. The ownership receipt was absent in both clones, and the registered worktree in each clone was on main. The private remote reported zero open PRs and all three verification workflows manually disabled. The retained V04 task directory and diagnostics remain in place. Administrative reconciliation required no additional acceptance run, branch deletion or checkout synchronization.

Final paired throughput-loss estimates were −7.7053266% off-first and −3.3590607% on-first. This comparison does not establish a causal throughput improvement. See the [historical failures, complete budgets and final receipts](v04-performance.md).
