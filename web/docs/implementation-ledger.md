# Website implementation ledger

## Scope and decisions

- The owner’s isolated checkout began clean on `feature/orchestrix-website`, at `c4088d84b8ce9f28846b138abba3ae5d2a51d727`. The base tree was `4da7a8242be87ccc18da49f749acea277f92aafa`.
- The owner-provided V06 documentation snapshot is attributed to `dcf70bbb828b9ea9cdd0004fffb6576071ab81de`. Reconciled 22 claim groups and 47 references against the supplied snapshot, starting tree and owner brief. Checked CLI examples against the starting source client documentation and entry point. The website workstream exercised no live Orchestrix operation.
- The owner’s V06.1 phase report updated the portal copy to identify implemented Admin and User journeys, the shared session, and the backend and qualification gaps. The website uses only the report and the supplied snapshot.
- Chose Astro with custom CSS, a static navigation index, a small locally bundled progressive enhancement script and native browser controls. Fourteen routes and a real 404 ship in the static output. The V1 single portal uses two labelled conceptual SVG previews independent of the product portal.
- Implemented private preview, pre-release, and explicitly configured public-release builds. Publication-mode integration tests use local synthetic release metadata with no network requests. The reference open-source policy is Apache-2.0. Every repository change is under `web/`.

## Design review

The ImageGen concept boards cover the homepage, docs/installation family, mobile navigation, technical workflow, deployment, and portal previews. They supplied the ivory and forest palette, responsive opening structure, paired-square mark, ruled navigation, green grid diagrams, and dark command wells. The website uses authored SVG diagrams and semantic labels. Copy decisions derive from the product evidence, including the private source CTA, real developer probe, explicit preview labelling, and release-channel statuses. The boards' decorative headings, search control, unsupported install URL and guessed deployment details are absent from the site.

Concept-to-source checks covered the type hierarchy, header and CTA labels, hero/diagram proportions, line and accent palette, docs navigation, installation controls, and the labelled portal frames. Comparison at the rendered desktop and mobile viewports remains blocked pending native browser execution. The mark and identity are proposals for owner approval.

## Current verification

Run `npm run verify` inside `web/` for the checked source. The private-preview build, diagnostics, lint, formatting, locked dependency inventory, audit, unit tests, publication builds, HTTP contract checks and generated output checks ran locally.

| Browser surface     | Observed result                                                                                                                      |
| ------------------- | ------------------------------------------------------------------------------------------------------------------------------------ |
| In-app browser      | `Browser is not available: iab`                                                                                                      |
| Desktop app surface | `Computer Use was not approved to use Google Chrome`                                                                                 |
| Playwright Chromium | Initial browser launch exited with `SIGTRAP` after `MachPortRendezvousServer: Permission denied (1100)` during `bootstrap_check_in`. |
| Playwright Firefox  | `browserType.launch: Failed to launch the browser process.` Browser exited with `SIGABRT`.                                           |
| Playwright WebKit   | `browserType.launch: Target page, context or browser has been closed`. Browser exited with code 134.                                 |

The Playwright browser installation completed. The 103 enumerated tests have no page results in this environment. The 11 screenshot scenarios are enabled, with snapshot updates disabled during ordinary verification. Reference PNG baselines must be created and reviewed on a permitted native host. Automated accessibility and rendering measurements share this browser block. Generate native evidence with the explicit commands in [the README](../README.md).

`npm run verify -- --record-browser-block` records a previously diagnosed browser restriction while running the other gates. It returns exit 1 and never reports blocked checks as passing. Use the ordinary verification command on a permitted host.

## Delivery verification

The final private-preview gate recorded ten passing stages and one blocked browser stage. Astro built 15 HTML pages. Type checking reported no errors or warnings. Eight unit tests and four publication/static HTTP tests passed. The build checked 589 local references and 17 exact outbound link occurrences. The npm audit returned zero advisories at all severities. The registry signature check returned zero invalid or missing signatures for the installed dependency set.

The maximum initial compressed byte estimate was 9,843 bytes. Shared CSS and JavaScript were 3,775 and 1,151 gzip bytes respectively. The largest HTML page was 13,923 raw bytes. The seven diagrams range from 1,601 to 2,949 bytes, the two portal concepts are each under 2,750 bytes, and the public-mode social preview is 45,435 bytes. The complete private-preview output was 189,300 raw bytes. The static gzip estimate counts initial HTML, local styles, JavaScript, icon and eager imagery. It is independent of network and browser timings.

## Native acceptance remediation

The owner's run at `f43fb1d37f52e91904993ad8f46a4de212fbb63c` recorded 89 passed, one failed, zero skipped and 25 blocked out of 115 mandatory tests. Chromium passed all 25 functional tests, 17 accessibility checks and 11 comparisons against the owner's candidate PNGs. WebKit passed 24 of 25 functional tests. Firefox exited before its 25 cases. The original receipt, HTML report, trace, failure screenshot and error context were preserved under `.reports/native-f43fb1d-original/`.

The 390×844 WebKit trace shows the native disclosure opened by Enter. Plain Tab skipped its links and focused the page's code block. The test uses macOS WebKit's documented Option+Tab sequence and keeps the original focus assertion. It checks Escape restores focus to Menu, then checks sequential focus on Features, Architecture and Portal and uses Enter to navigate. Chromium, Firefox and WebKit on other host types use Tab. See [Playwright's macOS WebKit keyboard behaviour](https://github.com/microsoft/playwright/issues/5609).

The trace's production document had one same-origin external stylesheet, which loaded with HTTP 200. It contained zero inline style elements or attributes. The CSP console event appeared during failure teardown. The pinned Playwright WebKit screenshot path requests a stylesheet toggle to synchronize animations. Its screenshot preparer inserts a temporary inline `<style>body {}</style>`. The WebKit project now retains trace screencast frames as failure evidence instead of invoking that extra screenshot API. Console and resource error assertions remain active. Chromium visual comparisons and production CSP, HTML, CSS and JavaScript are unaffected.

Playwright 1.65.2 launched pinned Firefox 159 revision 1572 with an explicit auto-generated `-profile`. Firefox exited with code 1 and `Could not find profile folder.` before a page existed. The inherited temporary directory was owner-only and resolved through the macOS `/var` alias. A fresh native verification uses a canonical, owner-private temporary directory for the first Firefox launch. On the same profile error it makes one isolated retry with separate `MOZ_APP_DATA` and `MOZ_LOCAL_APP_DATA` directories. Mozilla documents a [matching macOS 27 application-data failure](https://bugzilla.mozilla.org/show_bug.cgi?id=2060476) and [directory isolation](https://bugzilla.mozilla.org/show_bug.cgi?id=2078511). The reason for this owner's specific Firefox failure remains subject to the two native probe outcomes. Workers use the same successful mode, each in a fresh private directory.

Run `npm run verify:native` from `web/`. The existing native command executes the diagnostic, corrected WebKit flow, 103 browser tests and 16 unit/publication/HTTP tests. The release gate requires all 119 passed with zero failures, skips or blocked cases. Preflight now reports each engine, attempted Firefox modes and aggregate availability. A partial run remains non-passing. Review the existing candidate baselines without replacing them.

## Qualified parent and pre-launch candidate

The owner qualified `6687fd87755467e93aa91f1662fe0e7c5c52df90` on Darwin ARM64 with 119 mandatory passes, zero failures, skips and blocks. Firefox used isolated application data. The original verification summary SHA-256 is `06fd86a843f8e09731374c4c2d8a7345315cc177a335697778abc237069a24be`. The original Playwright JSON SHA-256 is `4295874034bed34ee76a8622264100271bd9643b9371d2dae2b3da8ef46b8bf0`. Original captures and local raw receipts remain intact. The candidate suite checks all eleven [qualified image hashes](../tests/visual/qualified-6687fd8.sha256).

The website candidate retains all original acceptance scenarios. It adds a second local public build, alternate configuration fixtures, timer, brand, artifact and rollback checks, and independent website infrastructure verification. The public-release fixture now also supplies the matching V11 revision and the confirmed apex. Visual cases have separate private-preview and pre-launch proposal paths. [Current evidence and handoff](prelaunch-review.md)
