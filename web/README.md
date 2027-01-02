# Confluxor website

The informational website builds to static HTML, CSS, JavaScript and local artwork with Astro. It operates independently of the Confluxor runtime. The public repository and local configuration guide are available before product release.

[Start here](#start-here) · [Local verification](#local-verification) · [Publication](docs/deployment.md) · [Infrastructure](infra/README.md) · [Owner review](docs/prelaunch-review.md)

## Start here

The website uses the owner-approved [Refined Hybrid assets and tokens](brand/README.md). To run the existing website from `web/`, use Node.js 24 or 26 and npm 11+:

```sh
npm ci --ignore-scripts
npm run dev
```

The default is a non-indexed preview. `npm run build` writes `dist/` and `npm run preview` serves it on loopback. Follow the [local pre-launch review](docs/deployment.md#local-pre-launch-review) to inspect the exact informational mode, countdown and Coming Soon presentation.

## Local verification

For an existing gallery, use the [native visual review workflow](deployment/README.md#native-review) to capture a fresh proposal. For a clean initial gallery on the owner-native reference Mac, run the following once to capture the candidate visual proposals and execute the regression gates:

```sh
npm run review:native
```

This installs locked dependencies and the corresponding Playwright engines, builds both publication states, and creates only missing proposal images in `tests/visual/refined-hybrid-v1-portal/darwin-arm64/`. It freezes the visual clock and compares all scenarios with snapshot updates disabled during the verification pass. Review those images against the qualified originals in `tests/visual/baselines/`. Follow the [exact visual receipt and approval procedure](tests/visual/refined-hybrid-v1-portal/README.md). Owner approval attaches to the exact proposal digest. An automatically captured image has proposal status until reviewed.

For the final exact-candidate gate on the reference Mac use `bash scripts/qualify-native.sh` from `web/`. This validates both website workflows, the historical hashes and the sealed public deployment envelope. It runs the infrastructure inventory with mocked providers, then `npm run verify:native` for the website and content deployment. The gate requires the reviewed proposal images in a clean commit and runs with snapshot updates disabled. It fails on missing or differing images, a missing browser, skips, failures and count mismatches. Darwin Firefox uses an isolated application-data directory. Node diagnostics, lint, formatting, dependency inventory, npm advisories and registry signatures, production builds, publication/static HTTP tests, browser flows, accessibility, rendering budgets and visual comparisons all contribute to the gate. Logs and stage receipts are in `.reports/prelaunch/`. The parent's native receipts stay in `.reports/`.

The offline infrastructure and deployment suites are documented alongside [Terraform](infra/README.md) and the [content deployment controller](deployment/README.md). Authorised live verification is a separate step. The original qualification history is recorded in the [implementation ledger](docs/implementation-ledger.md).

## Source layout

- `src/pages/`, `src/layouts/` and `src/components/` own the site content and rendering.
- `src/content/` contains evidence-backed product descriptions, commands for authorised checkouts and the artifact registry. [Content review](docs/content.md)
- `src/config/` defines the build states, resource availability and single configurable launch timestamp.
- `branding/` holds the private design review. `public/` contains the approved production mark, diagrams, concept illustrations and local scripts.
- `hosting/`, `infra/` and `deployment/` cover headers, persistent resources and routine content releases. The product CI workflows are independent.

The website and original artwork for which the rights holder controls the relevant rights follow the root Confluxor Public License 1.1 and applicable notices. Earlier valid grants and third-party material are unaffected. [Dependency inventory](docs/dependencies.md)
