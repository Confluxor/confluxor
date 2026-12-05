# V02.8 runtime verification ledger

Use the pinned verification prerequisites and run from a stable checkout.

```sh
python3 -I -B scripts/browser_tools.py --install
python3 -I -B scripts/verify-v02.py
```

The installer reuses an intact matching installation. The verifier discovers it offline. The runner keeps commands, per-child exits, result units, source revision, source fingerprint and exclusions in diagnostics/v02/verification-*/summary.json. Browser checks, wrapper suites, executable scenarios and nested assertions use different units. The following commands isolate the V02.8 paths.

```sh
python3 -I -B scripts/verify-v02.py --only sdk-Workflows
python3 -I -B scripts/verify-v02.py --only native-apple-foundation-models
python3 -I -B scripts/verify-v02.py --only tests-independent-engineering-test_installed_runtime
python3 -I -B scripts/verify-v02.py --only tests-independent-governance-test_browser_tools --only tests-independent-governance-test_milestone_branch
```

| Evidence | What it establishes |
|---|---|
| Source proposal and review fixtures | Real disposable Git inputs through the stock catalog, service, local artifact storage, separate author/review dispatches and accounting, with synthetic provider text and transactional test storage. A failing trusted vector with reviewer acceptance exposes no accepted candidate. A separate first-pass mismatch generates one new author/reviewer pair and a distinct approved diff. |
| Installed runtime | The existing installed-worker fixture now seeds a fresh source task and submits it through the authenticated management service. It supplies no completed candidate. This sandbox denies PostgreSQL 17 initdb's required shmget operation before startup. The operator's V02 installed runtime receipt predates this new case. |
| Apple compilation and availability | Native SDK compiles the optional helper. No model generation. Usage counters, request framing and cancellation through the managed adapter are tested against a synthetic peer. The installed system model returned available with unknown variant. |
| Browser setup | The operator's reference Playwright and Chromium installation passed version and integrity checks. Rendered suites find the browser but Chromium fails macOS Mach service registration before a page is created. No new rendered assertions passed on this host. |
| Branch lifecycle | Disposable repositories and synthetic hosting state exercise remote advancement, local reference transactions, missing integration, unique commits, worktrees, PR dependencies, retries and unrelated reference preservation. Production milestone cleanup requires verified integration. |

Focused development exposed a synthetic task/function identity mismatch in the revision fixture (workflow process exit 134). The scheduler retained uncertain exposure for the failed recipient. The corrected fixture uses the function name from its committed source. A paid Build also initially classified a zero-dollar metered reservation as a local verifier resource and the scheduler rejected the inconsistent request. The parent now reserves local verification capacity and each inference child reserves its own funding. Initial creation of a test certificate attempted an unavailable temporary Keychain operation (134); the corrected fixture uses in-memory cryptographic material. No host settings changed. [Browser setup and discovery history](browser-dependencies.md)

The fixed-input receipt follows below. The independent V02 receipt, including its actual build totals and recorded fingerprint, remains a separate historical entry. [V02 operator receipt](v02-regression-foundation.md)

The first aggregate at 985a02a3307618a887b5137f6c1fba1945db6387 completed 21 suites and was interrupted (130) while the exact-approval fixture initialized the ASP.NET host. An isolated copy identified the host-construction call. Enabling the supported .NET polling file watcher made the original fixture pass (0) with config reload enabled. The standard verifier now selects polling on macOS and places NuGet's vulnerability-data HTTP cache under project diagnostics by default. Explicit environment overrides take precedence. The first solution build reported 15 projects, 14 warnings and zero errors, including NU1900 when the user-level cache denied writes. A corrected run must use fresh final source inputs.

## Fixed-input regression and integration decision

Tested commit `4b0aac898fb7a236902e7735cffadf869d2fdf8c` had a clean working tree and stable input SHA-256 `8c4c9f0fe2ccd6998ef97e96dfe54597ad9259fdf5dcbe46e627545d110bfebe`. The canonical command was `python3 -I -B scripts/verify-v02.py`, with both browser overrides unset. Aggregate exit **1**. Of 54 applicable suites, 47 passed and seven failed. Zero mandatory suites were reported unavailable. Zero unexpected skips were reported. Six additional registered categories required separate authority or infrastructure.

Five PostgreSQL 17.12 suites exited 1 in setup. The sandbox denied `shmget` during `initdb`, before their assertions. Both browser suites resolved the pinned binaries and exited 1 during Chromium's Mach bootstrap registration (1100), before their rendered checks. The V02 independent operator receipt remains valid for the older revision. These V02.8 failures block integration. The milestone branch holds unique commits. Branch retirement requires successful verification and integration.

The aggregate solution build exited 0 with 15 projects, 14 warnings and zero errors. Cached NU1900 messages from the initial user-cache denial remained in the restore metadata. A forced audited restore on the same commit and a focused solution rerun both exited 0. The focused build reported 15 projects, two NU1510 warnings and zero errors. No audit check was disabled. Core dependencies, all 20 historical migration files, and private development integrity passed. The separate private development check against 7f7c785be95c0610d30050a0a61f7f5c8c5c8b7b also exited 0.

```sh
NUGET_HTTP_CACHE_PATH="$PWD/diagnostics/nuget-http" dotnet restore Orchestrix.slnx --force -p:NuGetAudit=true -p:NuGetAuditMode=all --disable-build-servers
python3 -I -B scripts/verify-v02.py --only solution-and-db-scripts
```

The complete private receipts are `diagnostics/v02-8/verification-mnuh8b01/summary.json` and `diagnostics/v02-8/verification-te8dyrmc/summary.json` in the supplied checkout. They list the exact child commands and typed count units. The following inventory preserves each observed unit. Wrapper counts overlap the underlying cases.

| Verification unit | Status | Exit | Observed units or prerequisite |
|---|---|---:|---|
| `solution-and-db-scripts` | passed | 0 | Application 231, Persistence 87, Context 6, ManagedTools 8, Routing 10, database scripts 74 |
| `sdk-Management` | passed | 0 | Management 1 |
| `sdk-Observability` | passed | 0 | Observability 5 |
| `sdk-MemberCredits` | passed | 0 | MemberCredits 1 |
| `sdk-WorkSources` | passed | 0 | WorkSources 1 |
| `sdk-Workflows` | passed | 0 | Workflows 1 |
| `portable-P` | passed | 0 | P 25 |
| `portable-CoreApiIdentity` | passed | 0 | CoreApiIdentity 1 |
| `portable-CoreClarification` | passed | 0 | CoreClarification 1 |
| `portable-CoreScheduledExecution` | passed | 0 | CoreScheduledExecution 1 |
| `portable-CoreStepInput` | passed | 0 | CoreStepInput 1 |
| `portable-MilestoneB` | passed | 0 | MilestoneB 26 |
| `portable-MilestoneBDatabase` | passed | 0 | MilestoneBDatabase 3 |
| `portable-MilestoneBDispatch` | passed | 0 | MilestoneBDispatch 10 |
| `portable-MilestoneC` | passed | 0 | MilestoneC 11 |
| `portable-MilestoneG` | passed | 0 | MilestoneG 1 |
| `portable-MilestoneP2` | passed | 0 | MilestoneP2 15 |
| `portable-T01Identity` | passed | 0 | T01Identity 1 |
| `portable-T01Membership` | passed | 0 | T01Membership 1 |
| `portable-T05BuildReview` | passed | 0 | T05BuildReview 10 |
| `portable-T05DraftPublisher` | passed | 0 | T05DraftPublisher 1, sha1 1, sha256 1 |
| `portable-T05ExactApproval` | passed | 0 | T05ExactApproval 1 |
| `governance-tests-test_first_version_owner_signoff` | passed | 0 | unittest 1 |
| `tests-independent-clients-test_cli` | passed | 0 | unittest 2 |
| `tests-independent-clients-test_t06_journey` | passed | 0 | unittest 1 |
| `tests-independent-clients-test_t06_server` | passed | 0 | unittest 1 |
| `tests-independent-clients-test_team_portal` | passed | 0 | unittest 2 |
| `tests-independent-engineering-test_installed_runtime` | failed | 1 | PostgreSQL shared memory denied, zero test cases |
| `tests-independent-governance-test_browser_tools` | passed | 0 | unittest 5 |
| `tests-independent-governance-test_development_profile` | passed | 0 | unittest 8 |
| `tests-independent-governance-test_integrity` | passed | 0 | unittest 30 |
| `tests-independent-governance-test_milestone_branch` | passed | 0 | unittest 10 |
| `tests-independent-governance-test_regression_runner` | passed | 0 | unittest 2 |
| `tests-independent-persistence-test_b_postgresql` | failed | 1 | PostgreSQL shared memory denied, zero test cases |
| `tests-independent-persistence-test_t05_postgresql` | failed | 1 | PostgreSQL shared memory denied, zero test cases |
| `tests-independent-pilot-test_issue_revision` | passed | 0 | unittest 1 |
| `tests-independent-pilot-test_operational_controls` | passed | 0 | unittest 2 |
| `tests-independent-pilot-test_pilot_plan` | passed | 0 | unittest 13 |
| `tests-independent-pilot-test_t07_postgresql` | failed | 1 | PostgreSQL shared memory denied, zero test cases |
| `tests-independent-portable-test_runner_source_preservation` | passed | 0 | unittest 3 |
| `tests-independent-portable-test_schema_contract` | passed | 0 | unittest 3 |
| `tests-independent-publication-test_t05_boundaries` | passed | 0 | unittest 1 |
| `tests-independent-release-test_release_evidence` | passed | 0 | unittest 4 |
| `tests-independent-reporting-clients-test_reporting_clients` | passed | 0 | unittest 2 |
| `tests-independent-reporting-core-test_outcomes` | passed | 0 | unittest 1 |
| `tests-independent-reporting-postgres-test_reporting_postgresql` | failed | 1 | PostgreSQL shared memory denied, zero test cases |
| `tests-independent-reporting-server-test_reporting_server` | passed | 0 | unittest 1 |
| `tests-independent-serialization-test_t05_serialization` | passed | 0 | unittest 1 |
| `browser-PortalBrowserChecks` | failed | 1 | Mach service registration denied, zero rendered checks |
| `browser-ReportingPortalBrowserChecks` | failed | 1 | Mach service registration denied, zero rendered checks |
| `native-apple-foundation-models` | passed | 0 | native 3 |
| `core-dependencies` | passed | 0 | architecture 1 |
| `immutable-migrations` | passed | 0 | static gate |
| `development-integrity` | passed | 0 | static gate |
| `strict-codex-live` | excluded | — | Requires preventive capability and separate live-product authority |
| `hosted-draft` | excluded | — | Requires separate hosted-publication authority |
| `production-database` | excluded | — | Requires separate production authority |
| `target-platform-matrix` | excluded | — | Requires each target environment |
| `docker-containment` | excluded | — | Requires explicit isolated daemon, image, config and socket |
| `operational-benchmark` | excluded | — | Requires target-specific paired workload and agreed thresholds |

The next integration gate is a clean full run with working PostgreSQL shared memory and native Chromium launch permissions. General model reasoning, real local inference, direct subscription, delegated execution, commercial/prepaid charging and hosted publication retain independent acceptance requirements. [Live acceptance envelope](v02-8-live-acceptance-plan.md)

## Independent native operator acceptance

On 2026-12-05 the operator independently executed the complete
native regression on macOS ARM64 at exact revision
`3dd8457b44e47366663a51a94e2ee7c153cd01e2`.

The full native invocation completed successfully.

- Applicable suites: 54.
- Passed suites: 54.
- Failed suites: 0.
- Unavailable mandatory suites: 0.
- Separately gated categories: 6.
- Installed engineering runtime: 2 unittest cases passed.
- Portal browser: 20 rendered checks passed.
- Reporting browser: 14 rendered checks passed.
- Browser dependency management: 5 cases passed.
- Milestone branch lifecycle: 10 cases passed.
- Native Apple Foundation Models: 3 checks passed.
- Core dependency checks passed.
- Immutable migration checks passed.
- Development integrity checks passed.
- Private governance validation reported no immutable violations.
- Git whitespace validation passed.
- The final working tree was clean.

Browser setup automatically discovered Playwright 1.65.2
and Chromium 159.0.8154.6, build 1255, without environment
overrides.

The five previously blocked PostgreSQL suites and both
browser suites passed in the native operator environment.
The earlier sandbox failure remains historical evidence.

Private receipt:
`diagnostics/v02/verification-0rg1pv0t/summary.json`.

This closes the local regression integration gate.
It does not establish live model inference, external financial
enforcement, general candidate code execution, hosted
publication or acceptance on other platform targets.
