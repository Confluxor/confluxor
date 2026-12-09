# Dependency inventory and redistribution

The site pins all 13 direct development dependencies. `npm run lock` validates the lockfile against the manifest and emits `.reports/prelaunch/dependencies.json` with the 472 locked package entries, declared SPDX licences, resolved npm URLs and integrity checksums. The count includes optional platform-specific packages. A clean `npm ci --ignore-scripts` verifies downloaded integrity and lockfile compatibility. `npm run verify` also checks known npm advisories and verifies registry signatures on installed packages.

| Purpose                          | Dependency pins                                                                                                   |
| -------------------------------- | ----------------------------------------------------------------------------------------------------------------- |
| Static compilation               | Astro 7.4.14                                                                                                      |
| Diagnostics                      | Astro Check 0.9.12, TypeScript 6.0.3, Node typings 26.6.11                                                        |
| Source lint and format           | ESLint 10.16.0, Astro ESLint plugin 3.2.3, typescript-eslint 8.75.0, Prettier 3.10.2, Astro Prettier plugin 1.1.2 |
| Content and output checks        | Zod 4.6.7, parse5 8.1.1                                                                                           |
| Browser and accessibility checks | Playwright Test 1.65.2, axe-core Playwright 4.14.1                                                                |

The lock declares MIT, MPL-2.0, ISC, Apache-2.0, LGPL-3.0-or-later, BlueOak-1.0.0, BSD-2-Clause, BSD-3-Clause, CC0-1.0, 0BSD and combined licences for selected image-tool dependencies. The static archive contains authored HTML, CSS, JavaScript and design assets. Build/test libraries, npm packages, optional Sharp binaries and downloaded browsers remain in the toolchain.

The final social-sharing PNG and favicon rasters are generated with the existing locked Sharp dependency and local system fonts. The primary wordmark is original path geometry. The renderer and font files remain in the build environment. Run `node scripts/render-brand.mjs` and `node scripts/draw-assets.mjs` from `web/` to regenerate approved graphics and technical diagrams. Review changes against the [brand usage guide](../brand/README.md).

For a future packaging change that redistributes toolchain packages or browsers, inspect the exact distributed files, accompanying licence notices and upstream source obligations before approving that archive. Preserve the applicable root project licence and attribution in any release distribution.
