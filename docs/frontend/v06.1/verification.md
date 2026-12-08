# V06.1 verification and troubleshooting

From `frontend/portal` run `./verify-frontend.sh --profile fast` for pinned restoration, lint, production compiler/build, test coverage and asset budgets. Use `--frontend-revision <full-commit>` to demand a clean exact candidate. The command writes a machine-readable `evidence/acceptance.json`, a local `evidence/index.html`, per-stage diagnostic logs, JUnit XML, and SHA-256 asset evidence. Source coverage is under `coverage/`. Playwright writes trace, screenshot and video artifacts for failures and an HTML journey report. Browser test artifacts use disposable synthetic identities only. The real backend bridge retains no raw token, browser trace or request payload.

| Profile | Scope |
| --- | --- |
| `fast` | Source checks, production build, unit and component assertions, pinned compressed asset budget |
| `isolated` | Environment A, browser and initial reviewed visual gate along with static checks |
| `cross-browser` | Critical Chromium, Firefox, WebKit, and representative mobile journeys with isolated data |
| `accessibility` | Automated serious/critical axe findings and keyboard/reflow tests |
| `security` | Current authority, cross-scope, stale approval, bounded response, redaction and session negatives |
| `visual`, `capture-visual` | Compare reviewed images or write candidate images for review under `evidence/visual-candidates` |
| `performance` | Controlled large backlog, navigation, heap where available, request count and render timing |
| `baseline` | Environment B, exact baseline backend tree, disposable PostgreSQL and real management API via the isolated browser bridge |
| `full`, `integrated` | Full gate composition. Environment C remains blocked on final accepted V06 and reviewed integration. |

Install Playwright 1.65.2 after pinned npm restore with `PLAYWRIGHT_BROWSERS_PATH=<private-writable-path> npm exec -- playwright install chromium firefox webkit`. Preserve that variable for the verifier. A native test should run in an authorized normal terminal on a supported host with no competing workloads for the performance profile. The isolated browser server accepts only loopback synthetic fixture traffic. Its test context uses its disposable fixture TLS trust setting. The Environment B browser is pinned to the exact disposable TLS SPKI and its relay independently verifies the Worker certificate. TLS qualification is a separate integrated lane.

## Acceptance mapping

The [capability inventory](acceptance.json) identifies the current binding and an authored scenario for each implemented baseline capability. The [control inventory](control-inventory.json) lists the application JSX interaction templates by component with associated scenario references. The verifier detects additions, deletions and uncategorized templates. An inventory reference does not establish that each concrete instantiation or refusal has passed. Native execution and per-control, per-role and per-effect reviewed coverage remain required.

## Observed verification boundaries

- The initial compiler exited 2 and the initial component suite exited 1. The source typing and test locator were corrected. Initial threshold misses in the OAuth implementation were covered by issuer and callback tests. The final static results are in the local acceptance receipt.
- Browser provisioning succeeded. Chromium launch failed on `mach_port_rendezvous_mac.cc:159` with `bootstrap_check_in` permission denied (1100). Firefox failed to launch and WebKit closed before page setup. Browser CUA was unavailable for the installed Chrome session. No screenshots or browser acceptance assertions executed. The native alternatives retain all expected gates.
- Environment B entered zero tests. Its protected prerequisite stopped at `sysctl -n kern.sysv.shmmni` with `Operation not permitted`, and the fixture also reported the same restriction during teardown. No PostgreSQL cluster was initialized. Run in an approved native environment with the pinned PostgreSQL 17 binaries and Playwright.
- Static Worker proposal compiled in a disposable copy of the baseline. Local TLS startup with a canonical temporary path failed in `Interop.AppleCrypto.CreateTemporaryKeychain()`. The failed Worker diagnostic never reached HTTP readiness. The additive `static_host_check.py <worker.dll> <dist>` checks hashed assets, CSP, route allowlisting, readiness, queue persistence and API-only fallback when the native prerequisite is available.
- Visual expected images are outstanding. Use `capture-visual`, review the produced images, and adopt the intended baseline images explicitly before comparison. The runner never promotes images from a failed comparison. Axe and browser timing measurements remain pending, and automated scans alone cannot establish WCAG conformance.
- The profile reports must identify dirty source runs separately. Environment C requires a complete native browser, backend, visual and performance receipt for the exact final revision. The current `integrated` profile deliberately reports that gate blocked until the qualifying integration suite is available.
