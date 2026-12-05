# V03 local runtime acceptance

The candidate retains the V02.8 inventory of 54 applicable suites and registers one additional TLS protocol suite. The six separately gated categories remain in the inventory. Each suite requires a successful child process and its expected count or terminal success marker. Detailed child logs stay under the checkout's ignored diagnostics directory.

| Layer | Entry point and evidence | Verification boundary |
|---|---|---|
| Stock scheduling and protocol fixtures | Registered Workflows executable. Qualified routes use the stock catalog, real scheduler acquisition, independently dispatched reviews and usage reconciliation. Includes separately signed synthetic native funding instruments. | Deterministic protocol fixtures and transactional in-memory persistence. |
| Real TLS and pinned Git | `tests/independent/engineering/test_qualified_tls.py` uses the stock transport against local TLS endpoints under subscription-only, commercial-only, mixed and local-only grants. | Real network/TLS and Git. In-memory scheduler. Wrong peer and trust-root cases exercise release of sensitive inputs. |
| Installed product | `tests/independent/engineering/test_installed_runtime.py` starts the shipped worker against disposable PostgreSQL, authenticates an API principal and exercises the standalone CLI. Four registered methods cover prior journeys, the new funding profiles and paginated source import/revocation. | Requires native process startup, PostgreSQL shared memory and a private socket. |
| Rendered clients | Two existing Chromium suites check engineer and reporting workflows. The engineer portal exercises the authenticated stage graph. | Requires native Chromium service registration. |
| Native helper | The registered Apple suite inspects and exercises its offline native contract. | No live model invocation. |
| Historical controls | Existing Core architecture, private development integrity and immutable migration gates. | The 20 historical migration files and their hashes remain authoritative. |

## Reproducing the regression

From the task branch, make PostgreSQL 17 available on PATH and run the established browser dependency check and full runner.

```sh
python3 -I -B scripts/browser_tools.py --install
python3 -I -B scripts/verify-v02.py
```

The native acceptance condition is 55 applicable suites passed, zero failed, zero unavailable mandatory suites, zero unexpected skips, a stable input digest and six explicitly excluded external/platform categories. Each installed-worker method and both rendered browser summaries must execute. A setup error counts as a failed suite and supplies zero successful test methods. Each wrapper and its nested checks have separate units. [External qualification and deployment gates](v03-live-acceptance-register.md)

## Earlier full run and corrected contract

At `be53cc11de8e8ef9f782bd9cde913aebc48dfaf1`, input SHA-256 `2c7ca1d8be6a5d7e76a16c68dedf7147e8ee6f78d46f3f6b3161f6d04d84e44c`, the full runner exited 1 with 47 passed, eight failed and six excluded. Five PostgreSQL setups and two Chromium launches failed under sandbox restrictions. The eighth failure was a product compatibility regression in `tests/independent/serialization/test_t05_serialization.py::SerializationCompatibility.test_historical_wire_contracts`. Its child exited 134 when the historical policy-binding method was no longer discoverable. Restoring that method uncovered a second failure in the same suite: absent V03 fields had changed exact bytes of historical clarification checkpoint vector 7.

The implementation restores the internal binding contract, exposes the digest on the submitted plan, and omits new optional checkpoint fields when absent. Existing historical bytes, fixed assertions and test counts are unchanged. Non-default V03 fields still persist. The correction also omits a false work-source conflict marker for earlier records. Two intermediate builds caught an incorrect plan accessor and a remaining V03 fixture reference to the internal method. Replacing those references preserved the expected digest. The historical wrapper then passed all 26 nested checks. The workflow suite now exercises PostgreSQL serialization of real multi-agent checkpoints, route assessments and input receipts independently of server startup.

The focused server test without the runner's writable NuGet cache and polling settings timed out. It passed all 50 HTTP checks using the standard settings. An initial member-credit build without a restore found no assets file in the new checkout. A local audited restore and build passed. No policy or test assertion was weakened.

The focused Workflows child passed with the added round trips. Its enclosing runner rejected the changing documentation digest (exit 1). The complete regression below therefore runs from a clean commit.

## Fixed-input regression receipt

Regression commit `d4ffe78ba91fe6ac488f89e026610fb1f8dd3b22`. Input SHA-256 `0d7ed458196c338d4c6020b1acffcb09f5eb92ae0afd0372cc07e28a50cdc328`. Platform `macOS-27.2.1-arm64-arm-64bit-Mach-O`. Clean at start: True. Stable during execution: True. Runner exit 1.

48 suites passed, 7 failed, 0 were unavailable before launch, and 6 were separately gated.

Offline test command exit status: 0
Offline test execution confirmed.
.NET build exit 0, 15 projects reported, 4 warnings, 0 errors.

| Suite | Result | Child exit | Declared units or setup disposition |
|---|---|---|---|
| `solution-and-db-scripts` | passed | 0 | Application 231, Persistence 87, Context 6, ManagedTools 8, Routing 10, database scripts 74 (cases) |
| `sdk-Management` | passed | 0 | Management 1 (executable scenarios) |
| `sdk-Observability` | passed | 0 | Observability 5 (cases) |
| `sdk-MemberCredits` | passed | 0 | MemberCredits 1 (executable scenarios) |
| `sdk-WorkSources` | passed | 0 | WorkSources 1 (executable scenarios) |
| `sdk-Workflows` | passed | 0 | Workflows 1 (executable scenarios) |
| `portable-P` | passed | 0 | P 25 (cases) |
| `portable-CoreApiIdentity` | passed | 0 | CoreApiIdentity 1 (executable scenarios) |
| `portable-CoreClarification` | passed | 0 | CoreClarification 1 (executable scenarios) |
| `portable-CoreScheduledExecution` | passed | 0 | CoreScheduledExecution 1 (executable scenarios) |
| `portable-CoreStepInput` | passed | 0 | CoreStepInput 1 (executable scenarios) |
| `portable-MilestoneB` | passed | 0 | MilestoneB 26 (cases) |
| `portable-MilestoneBDatabase` | passed | 0 | MilestoneBDatabase 3 (cases) |
| `portable-MilestoneBDispatch` | passed | 0 | MilestoneBDispatch 10 (cases) |
| `portable-MilestoneC` | passed | 0 | MilestoneC 11 (cases) |
| `portable-MilestoneG` | passed | 0 | MilestoneG 1 (executable scenarios) |
| `portable-MilestoneP2` | passed | 0 | MilestoneP2 15 (cases) |
| `portable-T01Identity` | passed | 0 | T01Identity 1 (executable scenarios) |
| `portable-T01Membership` | passed | 0 | T01Membership 1 (executable scenarios) |
| `portable-T05BuildReview` | passed | 0 | T05BuildReview 10 (cases) |
| `portable-T05DraftPublisher` | passed | 0 | T05DraftPublisher 1, sha1 1, sha256 1 (executable scenarios) |
| `portable-T05ExactApproval` | passed | 0 | T05ExactApproval 1 (executable scenarios) |
| `governance-tests-test_first_version_owner_signoff` | passed | 0 | unittest 1 (unittest cases (includes wrappers)) |
| `tests-independent-clients-test_cli` | passed | 0 | unittest 2 (unittest cases (includes wrappers)) |
| `tests-independent-clients-test_t06_journey` | passed | 0 | unittest 1 (unittest cases (includes wrappers)) |
| `tests-independent-clients-test_t06_server` | passed | 0 | unittest 1 (unittest cases (includes wrappers)) |
| `tests-independent-clients-test_team_portal` | passed | 0 | unittest 2 (unittest cases (includes wrappers)) |
| `tests-independent-engineering-test_installed_runtime` | failed | 1 | process exit 1 |
| `tests-independent-engineering-test_qualified_tls` | passed | 0 | unittest 1 (unittest cases (includes wrappers)) |
| `tests-independent-governance-test_browser_tools` | passed | 0 | unittest 5 (unittest cases (includes wrappers)) |
| `tests-independent-governance-test_development_profile` | passed | 0 | unittest 8 (unittest cases (includes wrappers)) |
| `tests-independent-governance-test_integrity` | passed | 0 | unittest 30 (unittest cases (includes wrappers)) |
| `tests-independent-governance-test_milestone_branch` | passed | 0 | unittest 10 (unittest cases (includes wrappers)) |
| `tests-independent-governance-test_regression_runner` | passed | 0 | unittest 2 (unittest cases (includes wrappers)) |
| `tests-independent-persistence-test_b_postgresql` | failed | 1 | process exit 1 |
| `tests-independent-persistence-test_t05_postgresql` | failed | 1 | process exit 1 |
| `tests-independent-pilot-test_issue_revision` | passed | 0 | unittest 1 (unittest cases (includes wrappers)) |
| `tests-independent-pilot-test_operational_controls` | passed | 0 | unittest 2 (unittest cases (includes wrappers)) |
| `tests-independent-pilot-test_pilot_plan` | passed | 0 | unittest 13 (unittest cases (includes wrappers)) |
| `tests-independent-pilot-test_t07_postgresql` | failed | 1 | process exit 1 |
| `tests-independent-portable-test_runner_source_preservation` | passed | 0 | unittest 3 (unittest cases (includes wrappers)) |
| `tests-independent-portable-test_schema_contract` | passed | 0 | unittest 3 (unittest cases (includes wrappers)) |
| `tests-independent-publication-test_t05_boundaries` | passed | 0 | unittest 1 (unittest cases (includes wrappers)) |
| `tests-independent-release-test_release_evidence` | passed | 0 | unittest 4 (unittest cases (includes wrappers)) |
| `tests-independent-reporting-clients-test_reporting_clients` | passed | 0 | unittest 2 (unittest cases (includes wrappers)) |
| `tests-independent-reporting-core-test_outcomes` | passed | 0 | unittest 1 (unittest cases (includes wrappers)) |
| `tests-independent-reporting-postgres-test_reporting_postgresql` | failed | 1 | process exit 1 |
| `tests-independent-reporting-server-test_reporting_server` | passed | 0 | unittest 1 (unittest cases (includes wrappers)) |
| `tests-independent-serialization-test_t05_serialization` | passed | 0 | unittest 1 (unittest cases (includes wrappers)) |
| `browser-PortalBrowserChecks` | failed | 1 | process exit 1 |
| `browser-ReportingPortalBrowserChecks` | failed | 1 | process exit 1 |
| `native-apple-foundation-models` | passed | 0 | native 3 (cases) |
| `core-dependencies` | passed | 0 | architecture 1 (static gate) |
| `immutable-migrations` | passed | 0 | static gate |
| `development-integrity` | passed | 0 | static gate |
| `strict-codex-live` | excluded | — | Requires preventive capability and separate live-product authority |
| `hosted-draft` | excluded | — | Requires separate hosted-publication authority |
| `production-database` | excluded | — | Requires separate production authority |
| `target-platform-matrix` | excluded | — | Requires each target environment |
| `docker-containment` | excluded | — | Requires explicit isolated daemon, image, config and socket |
| `operational-benchmark` | excluded | — | Requires target-specific paired workload and agreed thresholds |

The 95 successful unittest methods include wrappers. Nested checks include 36 standalone CLI checks, 50 management HTTP assertions and 26 fixed-vector serialization checks. The four-profile TLS wrapper completed eight real TLS synthetic dispatches and two rejected trust/identity checks. The installed PostgreSQL suite executed zero of its four methods. The two rendered suites executed zero assertions. The native Apple suite passed three offline checks. The runner detected zero unexpected skips.

Build warnings comprised two NU1510 package-reference warnings and two CA1416 portability warnings in the existing queue and candidate stores. There were zero compiler errors. The immutable migration check covered all 20 historical files.

Each suite command is defined under its exact identifier in `scripts/verify-v02.py`. To reproduce one row, run `python3 -I -B scripts/verify-v02.py --only SUITE-ID`. Application, persistence, routing, portable cases, unittest wrappers and browser assertions have different units. A wrapper may run assertions already covered by another suite.

- `tests-independent-engineering-test_installed_runtime` — PostgreSQL 17 initdb child exited 1 at shared-memory allocation. The database never started.
- `tests-independent-persistence-test_b_postgresql` — PostgreSQL 17 initdb child exited 1 at shared-memory allocation. The database never started.
- `tests-independent-persistence-test_t05_postgresql` — PostgreSQL 17 initdb child exited 1 at shared-memory allocation. The database never started.
- `tests-independent-pilot-test_t07_postgresql` — PostgreSQL 17 initdb child exited 1 at shared-memory allocation. The database never started.
- `tests-independent-reporting-postgres-test_reporting_postgresql` — PostgreSQL 17 initdb child exited 1 at shared-memory allocation. The database never started.
- `browser-PortalBrowserChecks` — Chromium failed to register its Mach service (permission denied, 1100) and exited before rendering. Zero browser assertions executed.
- `browser-ReportingPortalBrowserChecks` — Chromium failed to register its Mach service (permission denied, 1100) and exited before rendering. Zero browser assertions executed.

## Acceptance status by boundary

| Boundary | Evidence at the implementation candidate |
|---|---|
| Implementation | Qualified worker routes, scoped context, bounded Build graph, managed client views and atomic allowances are implemented. The 36-row matrix retains optional missing adapters, partial integrations, deliberate exclusions and strict delegated denial. |
| Local deterministic verification | The frozen suite ledger above is authoritative. Historical serialization and actual V03 checkpoint round trips are covered. |
| Local infrastructure integration | TLS protocol fixtures and authenticated Kestrel HTTP passed. PostgreSQL startup was denied. |
| Native platform verification | Native Apple offline checks passed. PostgreSQL shared memory and Chromium Mach service registration require an unrestricted native run. |
| Provider qualification | Deterministic assessments use synthetic credentials and funding. Each real recipient still needs independent preventive evidence. |
| Live provider acceptance | Pending. Zero real model calls or funded debits. |
| Live deployment acceptance | Mac mini and EC2 pending V08.1/V08.2. Defect remediation and repeat acceptance belong to V08.3. |
| Public release eligibility | Blocked. The private profile is active and the independent V09 gate remains outstanding. |

The published worker and CLI were also built locally from the corrected fixed-input candidate with `dotnet publish` using isolated artifact directories. Both publishes exited 0. The published CLI advertised `run graph` and exited 0. The published management worker returned exit 1 with its required configuration deliberately absent. These are packaging and startup observations. They do not exercise an installed database-backed task.

The supplied checkout has read-only Git metadata. The authorized task clone is `/private/tmp/orchestrix-v03.G1vTjt`, created at the trusted base and registered with `governance/milestone_branch.py begin`. Retain its ownership receipt for the native gate and eventual lifecycle finish. The original checkout and remote main remain at `5ed58726ea5aa8035847f14259e37fb9186cb174`. Merge and branch retirement require a passing native receipt for the candidate.

For the operator's existing Mac verification dependencies, run the following in the task checkout. The final handoff includes an exact branch-tip check.

```sh
PATH="/opt/homebrew/opt/postgresql@17/bin:$PATH" \
PLAYWRIGHT_MODULE="/Users/mohamedmoshrif/Documents/Orchestrix/diagnostics/browser-tools/node_modules/playwright" \
PLAYWRIGHT_BROWSERS_PATH="/Users/mohamedmoshrif/Documents/Orchestrix/diagnostics/browser-tools/browsers" \
python3 -I -B scripts/verify-v02.py
```

## Workspace funding graph correction

### Independent native acceptance of the previous candidate

The operator ran the complete native regression at `d13717bd26a447edbd55a5ed959bdb3be95ae8f2`. The clean, stable input SHA-256 was `7d3d6ec511474b3a83d1df96ec7860fd6eac7857d9ff0272a380a9e73838904b`. The original receipt remains at `diagnostics/v02/verification-tat1h9kx/summary.json`, with the adjacent `tests-independent-engineering-test_installed_runtime.log`. Of 55 applicable suites, 54 passed and one failed (exit 1). Six additional categories were excluded. Four installed test methods ran. Three passed. The qualified-profile method reported two subtest errors while unpacking a missing workspace resource in its graph assertion. Both workflows had completed. The subscription-only and local-only profiles reported no error. Standalone PostgreSQL suites passed, along with 21 engineer portal and 14 reporting portal browser checks.

### Diagnosis and financial boundary

Before the fix, an added independent graph and ledger check reproduced the error with the same four-profile stock workflow and real loopback TLS fixture. In the metered-only case the graph labeled `author`, `review`, `author-revision` and `review-revision` as metered. The last two had no scheduled job. In the mixed case the extra metered role was `review-revision`. Every executed metered job had one workspace USD reservation of 1, held 0 and actual 0.25, matched to its terminal settlement. The read-only ledger checks ran before the graph predicate. The pre-fix test exited 1 with precisely those two failures.

`ReadGraphAsync` combined the optional job's funding with the fallback value from its planned grant. It returned empty resources for an unused role and labeled it with the grant's funding. This combination made a conditional plan look like chargeable work. The correction derives `funding` from the scheduled job and returns `Unknown` when it has no job. The separate `plannedFunding` field retains the role's authorized funding. The local verification node continues to use its local parent job. An acquired job retains its own funding even if an accounting row is absent. The installed client's original predicate and USD assertion are preserved verbatim.

Provisioning derives the workspace account from the authenticated workspace administrator's immutable operation. Generated Build admission binds each materialized child to its own role, actor, workspace, revision, recipient, funding and maximum. Acquisition matches the exact currency against global, provider and registered workspace accounts, checks the member allowance and reserves all applicable resources atomically. PostgreSQL persists the workspace in the account scope ID and holds under the job, lease epoch and account ID. Settlement writes the immutable evidence and updates held, actual and account totals in the same transaction. Recovery reuses these records. The graph joins those exact reservations and definitions. The CLI returns the authenticated API graph. No allocator, pricing rule, SQL mapping, financial limit, credential, schema or migration changed.

The failed native fixture destroyed its disposable database during teardown. Its log contains the failing assertion but no SQL row dump. Direct observation of that run's individual rows is unavailable. The corrected installed test independently reads PostgreSQL accounts, reservations, job funding, dispatch authority and settlement observations, checks each paid child, compares workspace/member balance deltas, and rereads the mixed run after worker restart. The deterministic receipt and source trace establish the projection defect. Execution of the new SQL assertions on native PostgreSQL remains an acceptance gate.

### Corrected candidate verification

Implementation and test revision `e03fd02533b373d73ce5af8fd0b35f5acb14ffe8`. Full regression input SHA-256 `ded1b5af90c40d168463d15d4c73fbf11d2c8d2c6fccb3ef5f5547d4b0298fbb`. The full command used PostgreSQL 17 on PATH and the existing pinned browser installation. Summary path `diagnostics/v02/verification-tqp09iii/summary.json`.

| Command or check | Actual result |
|---|---|
| `python3 -I -B -m unittest discover -v -s tests/independent/engineering -p test_qualified_tls.py` | Exit 1 before correction with two misclassified funding profiles. Exit 0 after correction, one unittest covering all four profiles. Eight synthetic provider dispatches, plus two TLS denial checks. |
| `dotnet build tests/Orchestrix.Workflows.Tests --no-restore -m:1 --disable-build-servers` and compiled Workflows executable | Build and executable exited 0. Three new denials covered missing, insufficient and exhausted workspace authority with zero provider acquisitions, invocations, dispatches or reservations. Existing metered/prepaid contention, independent workspaces, unknown-charge reconciliation, duplicate settlement and governed fallback fixtures passed. |
| `dotnet run --project tests/Orchestrix.Persistence.Tests --no-restore` | Exit 0, 87/87 offline cases passed. |
| `python3 -I -B -m unittest discover -v -s tests/independent/serialization -p test_t05_serialization.py` | Exit 0, one wrapper and 26 historical wire checks passed. |
| `python3 -I -B scripts/verify-v02.py --only tests-independent-engineering-test_installed_runtime` | Exit 1. PostgreSQL 17 initdb child exited 1 at System V shared-memory allocation (operation not permitted). Zero installed test methods ran. |
| `python3 -I -B scripts/verify-v02.py` | Exit 1. 48/55 applicable suites passed, 7 setup failures, 0 unavailable before launch, zero unexpected skips, 6 separately excluded. .NET build exit 0, 15 projects reported, 4 warnings, 0 errors. |

Setup failures were `tests-independent-engineering-test_installed_runtime`, `tests-independent-persistence-test_b_postgresql`, `tests-independent-persistence-test_t05_postgresql`, `tests-independent-pilot-test_t07_postgresql`, `tests-independent-reporting-postgres-test_reporting_postgresql`, `browser-PortalBrowserChecks`, `browser-ReportingPortalBrowserChecks`. All five PostgreSQL suite children exited 1 on denied shared memory and both browser suites exited 1 on denied Mach service registration. The 20-file immutable migration gate, Core architecture gate and private development integrity passed. No live product inference, spending or infrastructure changes occurred. The native operator must run the complete 55-suite gate at the private branch tip before integration or branch retirement.

## Independent corrected native acceptance

On 2026-12-05 the operator independently verified the corrected
V03 candidate on native macOS ARM64 at exact revision
`ab48126e27d7691941908f7250aa56c42f073c5a`.

The focused installed-runtime suite passed all four unittest
methods. The subsequent complete native regression also passed.

- Applicable mandatory suites: 55.
- Passed suites: 55.
- Failed suites: 0.
- Unavailable mandatory suites: 0.
- Separately gated categories: 6.
- Installed engineering runtime: 4 unittest methods passed.
- Qualified TLS integration: 1 unittest wrapper passed.
- Engineer portal: 21 rendered checks passed.
- Reporting portal: 14 rendered checks passed.
- Historical serialization compatibility passed.
- Core dependency verification passed.
- Historical migration integrity passed.
- Development integrity passed.
- Private governance validation found no immutable violations.
- Git whitespace validation passed.
- Final working tree was clean.

All four synthetic funding profiles passed, including the
previously failing metered-only and mixed subscription/metered
profiles. The strengthened independent PostgreSQL accounting
assertions passed.

Focused receipt:
`diagnostics/v02/verification-a8snwckf/summary.json`.

Full native receipt:
`diagnostics/v02/verification-_s0e250i/summary.json`.

The previous failed native receipt and sandbox verification
records remain historical evidence.

The local regression integration gate is satisfied. Live provider
qualification, live inference, hosted publication, other target
platforms and real-world deployment acceptance remain outstanding.
