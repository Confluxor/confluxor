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
