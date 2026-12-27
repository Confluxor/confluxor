# Trusted integrity for main and dev

The publisher must run from protected main, using its existing restricted GitHub App and the main-only trusted-integrity environment. It never checks out candidate code, downloads artifacts, or restores caches from candidate runs. The ordinary offline verification workflow does not receive the publisher credentials.

The trusted workflow evaluates exact open PR snapshots against main or dev. Automatic dev evaluation is initiated by completion of the offline verification workflow, provided GitHub supplies a single matching dev PR and exact head/base identity. Missing or ambiguous metadata is fail-closed; an operator can dispatch the trusted workflow from main with the PR number. Dispatch again after any operator review or dismissal. PRs are evaluated on the exact test merge, with the target-specific check context. The target ref is included in the protected-change approval scope, so existing approvals without it must be renewed.

A pre-first-release owner sign-off requires an explicitly configured owner numeric ID, the existing single-operator constraint, the manual dispatch from main initiated by that same owner on its first attempt, and the exact scope digest and a reason. It remains disabled unless the existing opt-in variable is explicitly enabled. It is not an admin bypass and cannot sign off after a non-draft non-prerelease release.

## Cutover requirements

1. Run the full required CI on the candidate and obtain exact protected-change approval under the currently installed gate. Do not disable a required check, rewrite historical hashes, or reuse a stale approval. The existing gate cannot authorize a sole operator's own PR; obtain a genuine authorized independent review or use the established owner-reviewed contributor PR process.
2. Qualify and independently approve the exact replacements of the historical strict baseline files. The preserved baseline is not updated by this candidate.
3. After main adopts the checked workflow, dispatch it for a dev PR and verify the real app publishes the separate **Orchestrix dev test integrity** context to the current test merge. Exercise both approval and refusal.
4. Only after the trusted publisher has been demonstrated, configure the dev-specific required context with the same app as its expected source. Retain the existing main-specific integrity check, all nine offline CI contexts, strict base freshness, and the existing review, ownership, CLA and deletion/force-push restrictions. Do not grant an admin bypass of mandatory checks.
5. Verify actual rules on both branches and rerun the open PRs. The temporary CLA freeze is outside this cutover.
