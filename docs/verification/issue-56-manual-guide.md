# Issue #56: manual guide, check record

Checks on the reference Mac, 27 December 2026, on the section
[Take one imported GitHub issue to a draft pull request](../deployment/personal-managed-engineering.md#take-one-imported-github-issue-to-a-draft-pull-request).
The base is `dev` commit `e9a9f64589ed1968411a71a01202e28951325d3f`. This is a
documentation change. No product code or test changed.

| Check | Result |
|---|---|
| Portal labels, CLI commands and behaviour compared with the source code | Match |
| Links to other sections and pages | All found |
| `git diff --check` | No errors |

## Not run

- The steps in the installed app. They were checked by reading the code only.
- The build and the test suites.
- Any run with a real issue, a real provider or a real pull request.
