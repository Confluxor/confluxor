# Project-local browser verification

From the checkout root, permit a one-time dependency installation with:

```sh
python3 -I -B scripts/browser_tools.py --install
```

Run the standard regression with:

```sh
python3 -I -B scripts/verify-v02.py
```

Python 3 and Node.js 20 or newer are required. Installation additionally requires npm, access to the npm registry and the Playwright browser distribution, and enough disk space for the host build. The reference installation occupies about 605 MiB. The bootstrap first validates and reuses a matching installation. When installation is needed it uses the tracked npm lockfile, npm's integrity checks, disabled package lifecycle scripts, and the installed Playwright CLI's `install chromium` command. Its npm cache, dependencies and browser payloads live under ignored `diagnostics/browser-tools/`. No privileged install or OS dependency installer runs. Other product commands do not load these dependencies.

The lock pins Playwright and playwright-core to 1.65.2. Both package trees were compared file-for-file with the npm registry tarballs after checking their lockfile SHA-512 integrity. Each offline probe rechecks the complete installed package file hashes. The pinned package selects Chromium 159.0.8154.6, revision 1255. The probe checks the resolved Chromium executable and reads the headless shell's actual version. On the reference macOS arm64 target it also checks both Chromium payloads against file-content and symlink-target digests taken from the operator's functioning installation. These digests establish continuity with that installation. Binary digests and rendered acceptance on other targets remain unverified.

The runner discovers `diagnostics/browser-tools/node_modules/playwright` and `diagnostics/browser-tools/browsers` independently. Existing explicit absolute `PLAYWRIGHT_MODULE` and `PLAYWRIGHT_BROWSERS_PATH` values take precedence for their respective paths. Invalid overrides fail validation and the bootstrap does not write to them. For an offline diagnostic use `python3 -I -B scripts/browser_tools.py`. A missing tool, a pin mismatch or an absent browser makes its mandatory suite unavailable and fails the regression. A discovered browser that fails during a suite produces a failed suite with its child exit code.

## Troubleshooting and focused evidence

A checkout with the reference dependencies present and both overrides unset reproduced the old discovery failure (runner exit 1). On V02.8 the same layout passed the dependency probe, exit 0. A fresh scratch npm install using the tracked lockfile, seeded with the operator's browser payloads, resolved two packages, audited three including the root, and passed the same probe, exit 0. No browser payload download was needed for that exercise. The five browser dependency regression cases passed. The first concurrent test run occurred before the new branch-lifecycle suite was registered and its nested invocation correctly failed inventory validation. Registration and the focused rerun restored all five results.

On the managed macOS execution sandbox this session, both rendered suites then started with the discovered installation and exited 1. Chromium's Mach bootstrap registration was denied (1100) before page creation. The browser assertions did not execute. The installed version check alone cannot establish launch authority. Run the standard verification in an authorised native environment that permits Chromium to start. Preserve the failing suite and its private child log for diagnosis.
