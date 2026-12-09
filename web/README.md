# Orchestrix website

Static product website for Orchestrix. Astro produces HTML, CSS and local assets in `dist/`. The site uses a small progressive enhancement script for the theme, installation tabs and code copying. All guides and essential navigation work without JavaScript.

The default build is a private preview. Only share it within the authorised review environment. The public settings are described in [Deployment and publication](docs/deployment.md).

## Local development

Use Node.js 24 or 26 and npm 11 or later. From `web/`:

```sh
npm ci --ignore-scripts
npm run dev
```

`npm run build` generates `dist/`. `npm run preview` serves the static files on the loopback interface with the proposed response headers. The preview process is for verification on the development machine. Static hosts serve the files directly.

## Verification

```sh
npx playwright install chromium firefox webkit
npm run verify
```

`npm run verify:native` installs the pinned npm dependencies and Playwright browsers before running the same gates. It reads the npm registry for advisory and signature checks. On Linux use an environment with the [Playwright system dependencies](https://playwright.dev/docs/browsers#install-system-dependencies) already installed.

`npm run verify` checks the default private-preview build and creates stage logs, a JSON summary and a text summary in `.reports/`. It exits nonzero if any mandatory gate fails or is blocked. The browser suite exercises the generated files with the locally served production CSP. Its JSON, JUnit and HTML reports are also written under `.reports/`.

| Command                    | Checks                                                                    |
| -------------------------- | ------------------------------------------------------------------------- |
| `npm run static`           | Astro and TypeScript diagnostics, ESLint, Prettier and lockfile inventory |
| `npm run audit`            | npm advisory check                                                        |
| `npm run unit`             | Publication settings and artifact validation                              |
| `npm run content`          | Product schemas, asset references, claims and documentation allowlist     |
| `npm run output:check`     | Generated files, references, publication safety and byte budgets          |
| `npm run test:publication` | Real publication-mode builds and static HTTP behaviour                    |
| `npm run test:browsers`    | Chromium, Firefox and WebKit flows                                        |
| `npm run test:a11y`        | Chromium axe scans and keyboard focus tests                               |
| `npm run test:visual`      | Chromium screenshots against reviewed baselines                           |

Only the first explicit baseline command creates missing baselines. Run it on the owner-native reference host after inspecting the private preview. PNGs are grouped by host platform and architecture because font rendering differs. Review each proposed PNG before committing it. For subsequent intentional updates use Playwright’s explicit `--update-snapshots=changed` after examining the diffs. The default verification command treats missing or differing baselines as failures.

```sh
npm ci --ignore-scripts
npx playwright install chromium firefox webkit
npm run build
npm run visual:baseline
npm run verify
```

See the [implementation ledger](docs/implementation-ledger.md) for the browser launch dispositions and the [content maintenance guide](docs/content.md) for how to qualify and update claims.

## Source layout

- `src/pages/` and `src/layouts/` define the static routes and documentation rail.
- `src/content/` holds product descriptions, evidence status, commands, the release artifact registry, the documentation allowlist and screenshot metadata.
- `src/config/publication.mjs` controls availability, URLs and indexing.
- `public/` holds the proposed mark, original diagrams, portal concepts and progressively enhanced controls.
- `tests/` and `scripts/` contain verification and asset generation. `hosting/` holds a header template.

The website source follows the root Orchestrix Apache-2.0 licence and applicable notice. See [Dependency inventory](docs/dependencies.md) before changing the toolchain or redistributing build dependencies.
