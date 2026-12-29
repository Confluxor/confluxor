# Issue #45: portal ChatGPT sign-in, first part

Local checks on Linux x86_64, 29 December 2026, on `dev` at
`0d69ded23f22f699a47da30e1e79c9fe9644e8f7` with this change. The guard is
synthetic. No live inference, provider call or real account.

| Check | Result |
| --- | --- |
| `python3 scripts/v1_additive.py v1-provider-sign-in` | 83 passed, 0 failed, 0 skipped |
| `npx vitest run` in `frontend/portal` | 954 passed, 0 failed |
| `npx tsc --noEmit` and `npx eslint .` in `frontend/portal` | exit 0 |
| `node tools/control-inventory.mjs --check` in `frontend/portal` | exit 0 |
| `governance/development.py check` against `dev` | No immutable violations |

The pull request checks do not run the first two suites. At `69d827fb`, before the
last change, both also passed on macOS (77 and 949), the first with a direct
temporary folder.

## Not verified

- The real guard and its native helper, and that sign-out stops the sender and
  the active calls and ends the session at OpenAI.
- The PostgreSQL journal, a full portal session in a browser, this revision on
  macOS, Windows, and the full verification run.
