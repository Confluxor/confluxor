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
