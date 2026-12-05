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

Fresh fixed-input regression evidence and integration status are recorded below when available. The independent V02 receipt, including its actual build totals and recorded fingerprint, remains a separate historical entry. [V02 operator receipt](v02-regression-foundation.md)

The first aggregate at 985a02a3307618a887b5137f6c1fba1945db6387 completed 21 suites and was interrupted (130) while the exact-approval fixture initialized the ASP.NET host. An isolated copy identified the host-construction call. Enabling the supported .NET polling file watcher made the original fixture pass (0) with config reload enabled. The standard verifier now selects polling on macOS and places NuGet's vulnerability-data HTTP cache under project diagnostics by default. Explicit environment overrides take precedence. The first solution build reported 15 projects, 14 warnings and zero errors, including NU1900 when the user-level cache denied writes. A corrected run must use fresh final source inputs.
