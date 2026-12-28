# V06.1 verification and troubleshooting

## V1 portal browser scope

Mandatory portal verification selects Chromium, desktop WebKit and the mobile WebKit profile. The native prerequisite and optional browser-install flag cover Chromium and WebKit. Firefox remains an optional compatibility project. Earlier receipts retain their original coverage and outcomes. [Binding V1 scope](../../audit/v1-qualification-contracts.md#binding-v1-qualification-scope)

## Original frontend handoff

Use a clean checkout of the delivered frontend commit and a normal native terminal on macOS ARM64 or a supported Linux host. Use .NET 10, Node 24 or 26, Python 3.12 or newer, OpenSSL, Git and PostgreSQL 17 with its private cluster utilities on PATH. Select the PostgreSQL tools already installed on the host. On the reference Mac they can be selected with `PATH="/opt/homebrew/opt/postgresql@17/bin:$PATH"` if that directory exists.

From the repository root:

```sh
./frontend/portal/verify-owner-native.sh "$verification_revision" --install-browsers
```

Set `verification_revision` to the exact verification commit in the handoff. The runner requires a clean checkout and validates that the installed asset inputs match the accepted product revision `2e747525b7b4f45e4e1a2d73ad8a4699477485c3`. The Worker baseline is `dcf70bbb828b9ea9cdd0004fffb6576071ab81de`. Use the command without `--install-browsers` if the pinned binaries are already present. The install flag downloads the tracked Playwright binary versions to the project-local browser path using the restored package. The runner reuses the trusted Chromium checker and supports an explicitly selected `PLAYWRIGHT_BROWSERS_PATH`. It runs a fresh launch and minimal rendering probe for Chromium, Firefox and WebKit. Playwright is shared at version 1.65.2. The reference checker verifies reference Chromium content. Firefox and WebKit use the pinned package's versions and a fresh launch test.

The runner builds production assets, checks the pinned dependency graph and registry signatures, exercises accessibility and responsive behavior, tests grants, measures a controlled browser workload and captures visual candidates. The visual cases cover both modes, personal and team views, configuration, finance, quality and drift, runs, governance, recovery, outage, and desktop and dark mobile routes. Candidate images appear under `frontend/portal/evidence/visual-candidates`. Independently approve and copy the named images into `frontend/portal/tests/visual-baselines/chromium` for comparison. The runner never promotes images itself.

The PostgreSQL prerequisite runs the existing disposable preflight. The baseline tests use PostgreSQL 17 loopback fixtures and a real Worker, and the frontend browser bridge passes through to that Worker with its exact temporary TLS trust anchor. The browser trusts only the bridge's test SPKI in the baseline lane. The isolated UI fixture uses its disposable loopback test certificate for cross-browser rendering. Separately qualify final deployment trust, direct and remote ingress, CSP and OAuth CORS. Identity adapters use disposable signing keys and short-lived tokens, with no real IdP contact. The synthetic draft transport validates exact effects and simulated acknowledgement loss without external writes.

On the original frontend handoff the command selects four Worker browser journeys and one independently invoked headless journey when prerequisites are ready. The headless lane starts with portal disabled, verifies CLI and API parity, and exercises the existing installed Worker workflow and recovery predicates. The procedure builds the static Worker patch from a temporary baseline archive, checks the proposal hashes and tests enabled and disabled routes. PostgreSQL fixture cleanup and browser/Worker teardown are automated. The runner uses owned process groups, handles interruption through fixture cleanup, and records forced termination as a failure. Browser launch failures stop the current browser workload and all later browser workloads. The headless and static-hosting checks retain their separate prerequisites. An interrupted or failed cleanup remains a failure and its private diagnostics stay local.

| Profile | Scope |
| --- | --- |
| `fast` | Lint, inventory, production build, unit and component suite, coverage by module, asset budgets |
| Native browser workloads | Chromium UI, WebKit critical assertions, mobile WebKit, security, accessibility, visual capture and comparison, timing |
| Native Worker workloads | Four Worker browser journeys in the original handoff or ten in integrated acceptance, plus one separate headless journey and static-hosting checks |
| `full` | Local source checks and browser discovery, with execution recorded as environmentally blocked |
| `headless` | Independently invoked Worker and CLI with a disposable database, when native PostgreSQL prerequisites are available |
| `integrated` | Final acceptance gate for an independently accepted V06 backend integration tree |

Open `frontend/portal/evidence/index.html` for the consolidated report, `frontend/portal/evidence/acceptance.json` for case counts and asset identities, and `frontend/portal/playwright-report/<lane>/index.html` for rendered results. Playwright writes failure screenshots and traces under `frontend/portal/test-results/<lane>`. Visual candidates go under `frontend/portal/evidence/visual-candidates/chromium`. Keep fixture traces and screen captures local. A failed or blocked lane never becomes a pass. Automated axe results cover the exercised states and belong alongside independent accessibility review.

## Observed verification boundaries

- The delivered predecessor failed before rendering. Chromium reached macOS Mach rendezvous permission denial (1100), Firefox failed to start and WebKit closed before page setup. Managed profiles now only discover browser tests. The previous environmental refusal is retained as historical evidence. No rendered assertion or screenshot was accepted. The Browser plugin is unavailable in this session. Playwright discovery ran with pinned frontend dependencies.
- The previous Worker fixture ran zero tests after `sysctl -n kern.sysv.shmmni` was denied. Static native TLS startup stopped at temporary AppleCrypto Keychain creation. The current run did not repeat those restricted operations. The independent Worker proposal compilation is build evidence only.
- The new unit tests initially failed on two fixture assertions. The financial fixture now supplies the actual envelope fields and the unavailable chart assertions check both value and state cells. A frontend type check caught unsupported Testing Library matcher options, which were removed without changing the expected controls. The final aggregate receipt records the post-correction build and tests.
- Integrated acceptance enforces at least 90% line and 85% branch coverage on each registered critical module. The queue and trust module thresholds cover the dedicated installation permissions and bounded wire projections. Three isolated fault variants crossed the Admin grant, stale approval, and unknown-value boundaries. The existing focused assertions rejected all three.
- The original frontend handoff lacked first-owner automation. The integrated Worker implements personal bootstrap, directory and selected cross-client configuration contracts. Remaining configuration families are recorded in the [backend contract inventory](backend-contracts.md). Cognito, Auth0 and other actual issuers retain their own qualification gates. Final integrated acceptance remains open after native baseline evidence.


## Integrated Worker candidate

The integrated procedure builds the published Worker and CLI from the frozen three-workstream revision. The browser lane retains the original four journeys and adds installation grant activation and withdrawal, first-owner personal workspace provisioning, and managed startup configuration. The approved engineering-generation case exercises a second catalog against the same durable fixture and checks running provider selection after restart and prior selection after rollback. The terminal billing reconciliation and credential-reference custody journeys exercise separate grants and verify durable effects. All ten Worker browser journeys and the separate headless case are pinned in `mandatory-cases.json`. The integrated visual gate additionally requires at least twenty reviewed portal PNGs at the exact browser baseline location.

The managed configuration journey owns a fresh synthetic identity issuer, grant declarations, a PostgreSQL database and its Worker. It stages through the production portal, activates through the CLI, checks version conflict, denied access and exact replay, then restarts the Worker against the same database. It reads the running configuration through the portal, rolls back through the CLI, restarts again and checks the database event count, actors, operations, source versions and admission flags. Its independently invocable selector is `managed` in `frontend/portal/tools/baseline_backend.py`. Full native qualification remains outstanding until these cases enter and pass on the frozen candidate.

The production portal loads the workspace administration and installation
management panels after the corresponding authorized view first renders.
The static production build and all deferred assets count toward the
150,000-byte compressed total limit. The initial document, stylesheet and
entry script retain the 105,000-byte compressed limit.


## V09 scoped portal reads

The V09 portal replaces TanStack Query Core with the narrower read lifecycle
used by the shipped application. Each mounted view owns its decoder,
snapshot and current request. Two views of the same URL may issue separate
bounded GETs. They cannot consume each other's differently decoded response.
Scope revocation hides prior data synchronously. A successful action
cancels all active reads before refreshing them, and an exact refresh
failure leaves the existing delegation recovery receipt intact.
Polling remains bounded with permission-denial, hidden-tab, offline and
unmount stops. A paused initial read can resume when connectivity returns.

The production verifier continues to count every asset with the original
gzip calculation. React, CSP, browser targets, render controls and the
historical dependency inventory are unchanged. The current redistribution
notice describes the smaller dependency graph. Final installed browser
qualification is tracked separately from the deterministic tests.
