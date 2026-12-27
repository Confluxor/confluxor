# Trusted integrity for main and dev

The publisher must run from protected main, using its existing restricted GitHub App and the main-only trusted-integrity environment. It never checks out candidate code, downloads artifacts, or restores caches from candidate runs. The ordinary offline verification workflow does not receive the publisher credentials.

The trusted workflow evaluates exact open PR snapshots against main or dev. Automatic main and dev evaluation is initiated by completion of the offline verification workflow, provided GitHub supplies a single matching PR and exact head/base identity. This avoids the default public-repository restriction on pull_request_target and does not require enabling that event. Missing or ambiguous metadata is fail-closed; an operator can dispatch the trusted workflow from main with the PR number. Dispatch again after any operator review or dismissal. PRs are evaluated on the exact test merge, with the target-specific check context. The target ref is included in the protected-change approval scope, so existing approvals without it must be renewed.

For an administrator's own protected change, exact self-sign-off after inspecting the trusted scope requires a manual dispatch from main, the same author and actor numeric ID, a live GitHub repository admin permission check, the first attempt, the scope digest, and a reason. A contributor still requires an authorised non-author review. No other person's approval is required for an administrator author; all CI checks remain mandatory. The historical pre-first-release owner sign-off requires an explicitly configured owner numeric ID, the existing single-operator constraint, the manual dispatch from main initiated by that same owner on its first attempt, and the exact scope digest and a reason. It remains disabled unless the existing opt-in variable is explicitly enabled. It is not an admin bypass and cannot sign off after a non-draft non-prerelease release.

## Cutover requirements

1. Run the full required CI on the candidate and obtain exact protected-change approval under the currently installed gate. Do not disable a required check, rewrite historical hashes, or reuse a stale approval. The existing gate cannot authorize a sole operator's own PR after the transfer. The repository owner must explicitly authorize an exact, independently verified bootstrap procedure under the old required rule. No approval or check result may be fabricated.
2. Preserve all historical strict hashes and the V11 approvals. The owner authorised a separate, exact-hash CI restoration replacement set on 27 December 2026. This records authorisation, not independent release evidence. Release qualification and independent release acceptance remain required.
3. After main adopts the checked workflow, dispatch it for a dev PR and verify the real app publishes the separate **Orchestrix dev test integrity** context to the current test merge. Exercise both approval and refusal.
4. Only after the trusted publisher has been demonstrated, configure the dev-specific required context with the same app as its expected source. Retain the existing main-specific integrity check, all nine offline CI contexts, strict base freshness, and the existing review, ownership, CLA and deletion/force-push restrictions. Do not grant an admin bypass of mandatory checks.
5. Verify actual rules on both branches and rerun the open PRs. The temporary CLA freeze is outside this cutover.

## Three verification levels

| Level | Execution | Required for |
| --- | --- | --- |
| 1 | Core dependency analysis and registered governance checks. Trusted integrity and the CLA freeze are separate GitHub controls. | Every PR to dev or main |
| 2 | Solution build, unit tests, PostgreSQL offline scripts, immutable checksums and four independent offline shards | Every PR to dev or main |
| 3 | Four Linux integration shards, six portable hosts, native installer and ingress tests, eight macOS ARM64 qualified journey shards | Every PR to main, scheduled runs at 02:17 UTC on the default branch and manual qualification |

Levels 1 and 2 start concurrently. The main qualification matrix waits for the first two levels before allocating additional Apple Silicon runners. A dev PR runs the regression on Linux. Full verification retains macOS regression. Every registered test file previously in the hosted glob must map to an executable selector or one of the seven named private rebind procedures. Only the latter require private stopped-pilot history. Run these separately against an authorised isolated copy before release, retain their receipts privately and never provide pilot data to a public runner. A green hosted build alone cannot authorise release.

The required GitHub Actions aggregate for main remains **Orchestrix independent tests**. Keep all nine existing checks required there. For dev require **Confluxor dev verification**, **Orchestrix Core dependencies** and **Orchestrix offline regression**, with strict freshness and no CI bypass. Install and verify dev protection before narrowing the shared nine-check rule to main. Keep force-push, deletion, review, CLA and trusted integrity controls in effect. Missing, failed or cancelled jobs block the aggregate. Only dev PRs expect all three level 3 jobs to be skipped. Manual and scheduled runs always enforce full coverage.
