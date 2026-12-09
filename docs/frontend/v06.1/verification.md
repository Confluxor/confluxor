# V06.1 verification and troubleshooting

## Owner-native acceptance

Use a clean checkout of the delivered frontend commit and a normal native terminal on macOS ARM64 or a supported Linux host. Use .NET 10, Node 24 or 26, Python 3.12 or newer, OpenSSL, Git and PostgreSQL 17 with its private cluster utilities on PATH. Select the PostgreSQL tools already installed on the host. On the reference Mac they can be selected with `PATH="/opt/homebrew/opt/postgresql@17/bin:$PATH"` if that directory exists.

From the repository root:

```sh
revision=$(git rev-parse HEAD)
(cd frontend/portal && ./verify-frontend.sh --profile native --frontend-revision "$revision" --install-browsers)
```

Supply the expected delivered revision explicitly when checking custody. Use the command without `--install-browsers` if the pinned binaries are already present. The install flag downloads the tracked Playwright binary versions to the project-local browser path using the restored package. The runner reuses the trusted Chromium checker and supports an explicitly selected `PLAYWRIGHT_BROWSERS_PATH`. It runs a fresh launch and minimal rendering probe for Chromium, Firefox and WebKit. Playwright is shared at version 1.65.2. The reference checker verifies reference Chromium content. Firefox and WebKit use the pinned package's versions and a fresh launch test.

The runner builds production assets, checks the pinned dependency graph and registry signatures, exercises accessibility and responsive behavior, tests grants, measures a controlled browser workload and captures visual candidates. The visual cases cover both modes, personal and team views, configuration, finance, quality and drift, runs, governance, recovery, outage, and desktop and dark mobile routes. Candidate images appear under `frontend/portal/evidence/visual-candidates`. Independently approve and copy the named images into `frontend/portal/tests/visual-baselines/chromium` for comparison. The runner never promotes images itself.

The PostgreSQL prerequisite runs the existing disposable preflight. The baseline tests use PostgreSQL 17 loopback fixtures and a real Worker, and the frontend browser bridge passes through to that Worker with its exact temporary TLS trust anchor. The browser trusts only the bridge's test SPKI in the baseline lane. The isolated UI fixture uses its disposable loopback test certificate for cross-browser rendering. Separately qualify final deployment trust, direct and remote ingress, CSP and OAuth CORS. Identity adapters use disposable signing keys and short-lived tokens, with no real IdP contact. The synthetic draft transport validates exact effects and simulated acknowledgement loss without external writes.

The command runs three actual browser journeys and one independently invoked headless journey when prerequisites are ready. The headless lane starts with portal disabled, verifies CLI and API parity, and exercises the existing installed Worker workflow and recovery predicates. The procedure builds the static Worker patch from a temporary baseline archive, checks the proposal hashes and tests enabled and disabled routes. PostgreSQL fixture cleanup and browser/Worker teardown are automated. An interrupted or failed cleanup remains a failure and its private diagnostics stay local.

| Profile | Scope |
| --- | --- |
| `fast` | Lint, inventory, production build, unit and component suite, coverage by module, asset budgets |
| `cross-browser` | Chromium function and accessibility, Firefox and WebKit critical assertions, representative mobile journeys |
| `security`, `accessibility`, `performance` | Focused negatives, automated axe and keyboard checks, controlled browser timings |
| `visual`, `capture-visual` | Compare reviewed snapshots or capture candidates for independent approval |
| `baseline`, `headless` | Baseline browser journeys or headless journey with real Worker and disposable database |
| `native` | Full automatic native procedure described above |
| `full`, `integrated` | Track the required final integration gate. It remains blocked until an accepted V06 integration tree and full acceptance exist. |

Local receipts include `frontend/portal/evidence/acceptance.json`, JUnit results, asset hashes, per-stage logs, Playwright reports and per-module coverage. Keep fixture traces and screen captures local. A failed or blocked lane never becomes a pass. Automated axe results cover the exercised states and belong alongside independent accessibility review.

## Observed verification boundaries

- The delivered predecessor failed before rendering. Chromium reached macOS Mach rendezvous permission denial (1100), Firefox failed to start and WebKit closed before page setup. The current managed run reused that prerequisite refusal. No rendered assertion or screenshot was accepted. The Browser plugin is unavailable in this session. Playwright discovery ran with pinned frontend dependencies.
- The previous Worker fixture ran zero tests after `sysctl -n kern.sysv.shmmni` was denied. Static native TLS startup stopped at temporary AppleCrypto Keychain creation. The current run did not repeat those restricted operations. The independent Worker proposal compilation is build evidence only.
- The new unit tests initially failed on two fixture assertions. The financial fixture now supplies the actual envelope fields and the unavailable chart assertions check both value and state cells. A frontend type check caught unsupported Testing Library matcher options, which were removed without changing the expected controls. The final aggregate receipt records the post-correction build and tests.
- Track the aggregate 90% line and 85% branch targets separately from enforced transport/auth module thresholds. The revised coverage evidence reports per-module results. Three isolated fault variants crossed the Admin grant, stale approval, and unknown-value boundaries. The existing focused assertions rejected all three.
- [Backend gaps](backend-contracts.md) block first-owner automation and configuration consistency. Cognito, Auth0 and other actual issuers retain their own qualification gates. Final integrated acceptance remains open after native baseline evidence.
