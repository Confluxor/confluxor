# Test integrity and GitHub governance

> **Public source-development status (27 December 2026):** The canonical repository is [Confluxor/confluxor](https://github.com/Confluxor/confluxor), publicly visible but not an official V1 release. `main` and `dev` are protected integration targets. Use a task-owned branch and a reviewed PR, to the branch approved by the maintainer. Do not push directly to, force-push, delete, bypass required checks, or merge either protected branch without the applicable authority. The old private-V1 directive below applies only to its historical private context; it is not public contribution or protected-test-change authority. The checked-in private profile and strict-governance tooling must be reconciled by the dedicated governance/CI workstream. Do not disable CI, run obsolete private-only branch helpers against the public repository, or claim effective remote enforcement without current evidence. Existing product security, financial, custody and release gates remain binding.

## Active development profile: private V1 autonomous

The owner also authorises [automatic milestone branch cleanup](operating-rules.md#automatic-milestone-branch-lifecycle) for a verified, fully integrated branch created for the current task. Apply the exact-reference lease only to that branch deletion. Historical refs, protected refs, unmerged work, unrelated branches and destructive worktree cleanup remain separately gated.

The repository owner granted **standing authorization on 4 December 2026** for
Orchestrix development through V1, ending immediately before public release.
This is persistent across sessions and agents, not a per-session exception.
`governance/development-profile.json` selects `private-v1-autonomous`.
This section supersedes conflicting repository-development approval and stop-on-test-
failure requirements anywhere in this repository while that profile is active.
Historical instructions and evidence retain their original strict-profile meaning.

Agents may autonomously modify source, architecture, dependencies, project-local
configuration, existing tests/fixtures/registrations and verification infrastructure;
remove technically obsolete fixtures; investigate and repair failures; develop
migrations; operate disposable test databases; update documentation; create branches,
commit, push to the private Orchestrix repository, create PRs and integrate verified
changes into main without rewriting history; and proceed through V1 milestones.
Do not ask for renewed routine development authorization. Preserve meaningful
behavioral coverage, document justified contract changes, report every failure,
correct root causes and rerun affected checks. Never weaken assertions merely to
pass, fabricate evidence, modify historical migration checksums or discard user work.

Product authentication, authorization, workspace/credential isolation, containment,
financial controls, explicit exact-revision publication approval, draft restrictions,
provider/platform independence and runtime auditability remain mandatory.

Approval remains required for material host/system changes, system-wide installs,
sudo/elevated privileges, personal files/unrelated repositories, credentials/SSH
keys/Keychain/account permissions, host security/firewalls, external spending,
additional paid inference, production infrastructure/databases, irreversible loss,
force-push/shared-history rewriting, deleting historical branches/worktrees, public
visibility and public release. Never bypass execution sandboxing. Hosted product
publication and live deployment remain outside this development authorization.

Private repository-development authority does not select a runtime funding policy. Product deployments may choose local or self-hosted inference, commercial APIs, prepaid credits, subscription entitlements or an explicitly funded combination. Independent acceptance requires the controls applicable to that route. This development session authorises no live product inference, buying credits or monetary expenditure.

Use `python3 -I -B governance/development.py check --base <full-trusted-commit> --worktree`
for routine development integrity. It records protected deltas and permits them
under standing authority while preserving hard immutable-file checks. The original
`governance/integrity.py` remains the unchanged **strict diagnostic**, not an active
private-profile approval blocker. No local hook enforces individual approval.
Historically, private V1 required remote verification workflows to remain disabled. This instruction is not applicable to the now-public repository; follow the current public source-development status above.

**Mandatory pre-release gate:** stop at the V1 pre-release boundary, switch the
profile to `strict` in V11 and independently verify local enforcement. Independently verify actual GitHub enforcement in the approved V13-G01 visibility window before distribution. `python3 -I -B governance/development.py release` must reject the private
profile. A successful local receipt check alone is not independent verification
or release authority. Explicit operator public-release approval remains necessary.
See `docs/development/private-v1.md` for the restoration checklist and current evidence.


Existing tests, fixtures, mocks, registration, build metadata and verification
entry points are protected behavioural contracts. Offline regression executes
those contracts. The integrity gate independently compares Git blob IDs and
modes, including absence at old paths and additions at reserved paths. Regression
counts are corroborating evidence and do not authorise test changes.
[ADR 0017](adr/0017-protected-test-integrity.md)

## Team-platform acceptance

CORE plans a shared token validation boundary with Cognito as a configurable
default, Auth0 as an alternative and an in-house extension contract.
Validate signature, issuer, token type, expiry and required client/resource
binding and scopes. Resolve issuer and subject to a verified principal.
Recheck current membership and delegation at answer, resume and publication.
Separate user access tokens from job and vendor credentials. Transport key
establishment and token signatures need independent cryptographic evidence.
Unsupported strict profiles deny. [Crypto decision](adr/0020-cryptographic-agility-and-post-quantum-readiness.md)

For C–I, CORE and T01–T08 the integration reviewer starts with focused
falsifiable cases, then affected suites and established offline regression.
Record actual counts, compare protected assets and immutable migration
checksums separately and verify the final integrated revision. Exercise
restart, idempotency and concurrency against disposable storage. Keep
fixture-based, live and authorised external evidence distinct. Previous
[P closure](verification/milestone-p-closure.md) and [B acceptance](verification/milestone-b.md)
apply to their recorded revisions. Draft PR approval binds repository, base,
candidate and evidence. Publication, merge and release retain separate
authority. [Target validation contract](team-platform/spec.md#validation-and-integration-contract)

## Local verification

```bash
bash scripts/verify-milestone-offline.sh
python3 -I -B tests/independent/governance/test_integrity.py
python3 -I -B governance/architecture.py src/Orchestrix.Core/Orchestrix.Core.csproj
python3 -I -B governance/development.py check --base <trusted-base-commit> --head <proposed-head-commit>
```

Select the exact base from an operator-trusted ref. For the current uncommitted
tree use `--worktree` in place of `--head`. This diagnostic uses Git's trusted-base
line-ending declarations, reads on-disk modes and needs a Git version with
`git check-attr --source`. CI uses committed tree identities. Under the private V1 profile, exit 0 means the delta was evaluated under standing
authority with immutable boundaries preserved. The unchanged strict diagnostic
returns 1 for protected deltas; the profile-aware command returns 1 for a hard
violation or a strict-profile protected delta, and 2 on evaluation failure.

The first adoption used the unchanged local `origin/main` checkpoint
`d8eb6948fd355796bb7a1610d8a8a9286747dbff`. For that adoption only,
`--worktree --initial-audit` accounts for the explicitly requested AGENTS.md
edit and newly added governance files. The trusted CI entry point has no
bootstrap exception. Review the initial installation of the controls on their
own merits before placing them on main.

The protected set includes both .NET test projects and their registered source,
fixtures and fake provider, the standalone PostgreSQL test suite, verification
scripts, solution/projects and SDK, MSBuild and NuGet configuration. Existing
files in the independent suite also become protected once accepted. A new
`tests/independent/<suite>/test_<name>.py` runs in the separate independent-tests
job. Additions in existing test projects, build imports and workflow directories
require exact approval. Application code remains subject to regression and
human review, including the PostgreSQL scripts exercised as subjects of tests.
The Core dependency check looks for direct references and selected concrete
provider or platform APIs. It is a narrow guard against obvious coupling.

## Additive portable suites

The accepted portable tests run via `scripts/check-portable.py tests`
and the approved six-platform candidate job. Additive .NET suites live
under `tools/OrchestrixHost/tests/` as standalone `*Checks.cs` file
applications. Run them with `python3 -I -B scripts/check-portable-p2.py`
or `python` on Windows. Both portable runners compile the entry points
with the conventional SDK project. Declare any new compile inputs and
project references there. New Python checks follow the existing
`tests/independent/<suite>/test_<name>.py` convention.

The original P.2 synthetic exercise found a protection gap for file-based
portable entry points, fixtures and Python runners. The exact integrity and
candidate CI patches in `diagnostics/milestone-p2/protected/` were subsequently
approved and applied. The approved source restoration and runner correction are
also applied; approval is not being requested again. The pre-reconciliation
comparison matched all runner-manifest postimages, and both governance patches
reverse-check successfully.
The [context evidence record](project-context.md#recovery-and-governance-evidence)
distinguishes these read-only comparisons from execution and final Git acceptance.

Existing portable fixtures, runners and verification paths are reserved by the
current checker; conventionally named additive .NET suites retain the reviewed
addition rule and later changes require exact approval. Stored local logs report
regression and governance tests passing. Current [exact approval reconciliation](verification/milestone-p-local-integrity.md)
passes separately from raw historical exit 1. [Candidate hosted execution](verification/milestone-p-closure.md)
passed; remote enforcement remains unverified and its App activation failed before evaluation. The trusted evaluator still reads candidate
trees without executing them; local approval is not a GitHub merge approval.

## Trusted evaluation and exact approval

The [trusted integrity workflow](../.github/workflows/test-integrity.yml)
runs from main after offline CI, on a schedule or by manual dispatch. It
fetches the PR head, main and GitHub's test merge into a temporary bare Git
repository and reads their trees. It never checks out or runs candidate code. A read-only workflow
token obtains Git refs and GitHub PR/review metadata. A dedicated GitHub App
token publishes the integrity check on the test merge SHA after verifying its
parents and matching the protected changes against the proposed head. That is
the commit checked by the regression jobs. A pass without protected changes is
also recorded on the PR head. For an approved protected change, a fresh manual
dispatch opens a [monitored merge window](verification/ci-integrity-cutover.md#protected-merge-window)
of up to 90 seconds. Merge while the monitor is running. A rerun or scheduled
evaluation cannot open a window. The App has no repository write
authority beyond Checks. [GitHub check commit selection](https://docs.github.com/en/pull-requests/how-tos/merge-and-close-pull-requests/troubleshooting-required-status-checks#conflicts-between-head-commit-and-test-merge-commit)

The [offline workflow](../.github/workflows/offline-regression.yml) runs
candidate build, regression, architecture and independent tests on separate
GitHub-hosted jobs with read-only permissions and no secret inputs. Do not
provide repository, organisation or runner credentials to these jobs or use
self-hosted runners for untrusted execution. The trusted job uses neither
candidate artifacts nor caches.

For a protected change, inspect the trusted job summary and the proposed
diff. Copy the complete approval body from that summary, replace the reason,
and submit it as an **Approve** review on that exact commit. The verifier uses
GitHub's review actor and commit metadata, requires a configured human user
ID distinct from the PR author, and compares repository ID, PR number and ID,
base and head SHA, all paths, before/after blob IDs, and modes. The latest
decisive review from that operator must contain the exact scope. A branch
file or ordinary approval supplies no authorisation.

```bash
# Set repo and pr for the reviewed private repository and PR.
head=$(gh api "repos/$repo/pulls/$pr" --jq .head.sha)
gh api --method POST "repos/$repo/pulls/$pr/reviews" \
  -f event=APPROVE -f commit_id="$head" -F body=@approval.txt
gh workflow run test-integrity.yml --repo "$repo" --ref main -f pull_request="$pr"
```

Keep the complete review body private. After a review is withdrawn or
dismissed, dispatch the trusted gate again before considering a merge.
GitHub required checks are commit-scoped. The evaluator rejects a protected
approval when multiple open PRs targeting main share the head SHA. An
operator must confirm the successful check links to the current PR and base,
and rerun after review or base changes. Do not give implementation identities
admin access, ruleset bypass, operator credentials or unattended merge
authority. These controls guard test assets. They do not make arbitrary
application code trustworthy or prove that all program paths are portable.

## Operator activation

GitHub Free is the fixed V1 plan. Prepare and locally verify the configuration in V11. Actual activation is reserved for the separately authorized [V13-G01 window](../milestones/milestone-v13-execution.md#v13-g01---controlled-visibility-and-mandatory-effective-github-enforcement). The operator restricts effective write access before changing visibility, then activates both rulesets and the main-only trusted-integrity environment. Withhold distribution until independent effective verification. If a required capability is unavailable, hold distribution and reconcile the actual visibility and protection state. [GitHub ruleset availability](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-rulesets/about-rulesets) · [GitHub environment limitations](https://docs.github.com/en/actions/reference/workflows-and-actions/deployments-and-environments)

1. Review and land the governance bootstrap on main under operator control.
   Suspend agent merge access during bootstrap. Configure Actions so
   `GITHUB_TOKEN` cannot create or approve PRs and use only GitHub-hosted
   runners for these workflows.
2. Register a private operator-owned GitHub App with repository Checks
   read/write and Metadata read, webhooks disabled, and install it only on
   Orchestrix. Keep the key under operator control. Identify the numeric App
   ID, App client ID, and numeric IDs of the authorised human accounts.
3. Create the `trusted-integrity` environment. Restrict it to the **branch**
   `main` only, with no tags or pull-request refs. Store the App key only
   in this environment. The following commands assume `repo`,
   `app_client_id`, `operator_ids` (comma-separated), and `key_file` are set
   in the operator's shell and `gh` is authenticated as the operator.

```bash
gh api "repos/$repo" --jq .private
```

Require `true` before the separately authorized visibility operation. Perform activation only inside V13-G01 after independently reading back public visibility and the exact candidate on GitHub Free.

```bash
repository_id=$(gh api "repos/$repo" --jq .id)
printf '%s\n' '{"deployment_branch_policy":{"protected_branches":false,"custom_branch_policies":true}}' |
  gh api --method PUT "repos/$repo/environments/trusted-integrity" --input -
gh api --method POST "repos/$repo/environments/trusted-integrity/deployment-branch-policies" \
  -f name=main -f type=branch
gh api "repos/$repo/environments/trusted-integrity/deployment-branch-policies" --jq '.branch_policies[] | [.name,.type]'
gh variable set ORCHESTRIX_REPOSITORY_ID --repo "$repo" --env trusted-integrity --body "$repository_id"
gh variable set ORCHESTRIX_OPERATOR_IDS --repo "$repo" --env trusted-integrity --body "$operator_ids"
gh variable set ORCHESTRIX_INTEGRITY_APP_CLIENT_ID --repo "$repo" --env trusted-integrity --body "$app_client_id"
gh secret set ORCHESTRIX_INTEGRITY_APP_KEY --repo "$repo" --env trusted-integrity < "$key_file"
```

4. Open an additive smoke PR, confirm all four checks run, and obtain their
   publisher IDs. All four checks use GitHub's verified test merge SHA.
   Use `test_pr` for the smoke PR number.

```bash
merge=$(gh api "repos/$repo/pulls/$test_pr" --jq .merge_commit_sha)
gh api "repos/$repo/commits/$merge/check-runs" --jq '.check_runs[] | [.name,.app.slug,.app.id,.conclusion,.external_id,.details_url]'
```

5. After confirming both numeric publisher IDs with the checks above, set
   `integrity_app_id` to the dedicated App and `actions_app_id` to GitHub
   Actions. Provide an operator-writable `ruleset_file` outside the checkout
   for the rendered payload. Use `jq` to bind publishers, review the rendered
   rules and explicitly activate them. The checked-in JSON is a template.

```bash
jq --argjson integrity "$integrity_app_id" --argjson actions "$actions_app_id" '
  .rules[] |= if .type == "required_status_checks" then
    .parameters.required_status_checks[] |=
      . + {integration_id: (if .context == "Orchestrix test integrity" then $integrity else $actions end)}
  else . end
' governance/main-ruleset.json > "$ruleset_file"
jq -e '
  .enforcement == "active" and (.bypass_actors == []) and
  ([.rules[] | select(.type == "required_status_checks") |
      .parameters.required_status_checks[]] | length == 4) and
  all(.rules[] | select(.type == "required_status_checks") |
      .parameters.required_status_checks[]; .integration_id > 0)
' "$ruleset_file" &&
  ruleset_id=$(gh api --method POST "repos/$repo/rulesets" --input "$ruleset_file" --jq .id)
gh api "repos/$repo/rulesets/$ruleset_id"
gh api "repos/$repo/rules/branches/main"
gh pr checks "$test_pr" --repo "$repo" --required
```

6. Restrict updates of main to the named human merge operator. Use a
   separate ruleset so that this operator can merge through a pull request
   while the first ruleset's required checks and reviews still apply.
   Set `merge_operator_id` to the human account and provide a separate
   protected path `access_ruleset_file`.

```bash
jq -n --argjson operator "$merge_operator_id" '
  if $operator <= 0 then error("A human merge operator ID is required") else {
    name: "Orchestrix main update access", target: "branch", enforcement: "active",
    bypass_actors: [{actor_type: "User", actor_id: $operator, bypass_mode: "pull_request"}],
    conditions: {ref_name: {include: ["refs/heads/main"], exclude: []}},
    rules: [{type: "update", parameters: {update_allows_fetch_and_merge: false}}]
  } end
' > "$access_ruleset_file" &&
  access_ruleset_id=$(gh api --method POST "repos/$repo/rulesets" --input "$access_ruleset_file" --jq .id)
gh api "repos/$repo/rulesets/$access_ruleset_id"
gh api "repos/$repo/rules/branches/main"
```

7. Confirm PR-only updates, strict required checks with the expected
   publishers, stale-review dismissal, force-push and deletion restrictions,
   and no bypass for implementation identities. Independently verify an unapproved protected
   change is blocked and exact approval permits that candidate only. Verify
   a fresh head invalidates approval and an ordinary approval is insufficient.
   Use disposable private branches and synthetic test content for enforcement
   tests. Require a current trusted result before any operator-controlled
   merge. Check hosted runner entitlements and usage limits before scheduling
   the smoke PR. Keep public release approval separate.

[GitHub ruleset API](https://docs.github.com/en/rest/repos/rules) ·
[Trusted event semantics](https://docs.github.com/en/actions/reference/security/securely-using-pull_request_target) ·
[Check publishing API](https://docs.github.com/en/rest/checks/runs)

## P publication reconciliation, 3 December 2026

The approved two-stage candidate workflow patch chain, checker patch and runner
postimages match current bytes. Current AGENTS instructions were supplied in full
by the operator. The expanded checker additionally reports four previously
uncommitted portable verification/entry-point files as protected additions. The operator subsequently approved their exact initial admission under patch
`dbdc25265e7651799e9684bcc023f65adfda2d8d11a52de2635c1ced2a5f49c8`.
Current bytes and modes match. The local disposition is recorded separately in
[exact-approval reconciliation](verification/milestone-p-local-integrity.md). [Current gate and review](verification/milestone-p-publication-readiness.md).

The raw audit against `1365ce36cd84a3e68fda39ebe8262ae89ebf3c22` remains exit 1
with ten differences. It is not rebased to HEAD or relabelled PASS. Local exact approvals are reconciled;
recheck the committed candidate identities before publication. Existing approvals
are retained; no checker, assertion, fixture, registration or workflow was edited
in this reconciliation. Local admission does not activate H's remote merge gate.

## H activation review proposal

This proposal is for human review and applies only after explicit activation
approval. Existing template and workflow files retain their current bytes.
Use the commands in [Operator activation](#operator-activation) after
confirming the following additional controls.

1. Review exact governance and build input bytes against trusted main before
   bootstrapping. Pause all candidate merges during setup. Keep App ownership,
   environment administration, release signing, review and implementation
   credentials separate. The human reviewer must be authorised and distinct
   from the author. The human merger needs PR-only access. Verify that the
   plan and ruleset support this access restriction before relying on it.
2. Keep the trusted integrity publisher's key scoped to the main-only
   environment and the App installation scoped to this repository. Candidate
   jobs use read-only tokens, no trusted environments and no App key. The
   trusted job reads candidate Git objects with trusted-main code. It cannot
   source candidate workflows, run candidate tests, or install dependencies
   from the candidate. Require the dedicated App ID for **Orchestrix test
   integrity**. Require the independently confirmed Actions App ID for
   **Orchestrix offline regression**, **Orchestrix Core dependencies** and
   **Orchestrix independent tests** on the GitHub test-merge commit.
3. Actions App identity alone does not identify a workflow. Confirm the
   expected workflow path, event, run attempt and job for each Actions check,
   and treat workflow changes and all test inputs as protected. If plan
   features support binding the trusted workflow to merge, propose that
   additional rule for separate exact review. Hold activation if an
   unrelated workflow can satisfy the approved enforcement design.
4. Require a current trusted run for the exact test merge. Use the published
   exact approval template for protected changes and the authorised human
   review on the exact head. Confirm review state again immediately before
   merge. After a dismissal, new review or a change to the base, head,
   approval scope or merge SHA, hold merge and dispatch the trusted check
   from current main again. Confirm the latest check replaced the old
   disposition. The existing workflow has manual review re-evaluation.
   A prior green check can outlive a review change. Withhold activation
   unless a private rehearsal demonstrates stale/dismissed approval cannot
   permit merge under the approved workflow. If manual controls prove
   insufficient, separately draft and review a trusted review-event
   invalidation or final merge-time authority before activation.
5. In a private test repository or approved private smoke PRs, record
   enforcement for additive tests, exact approved protected changes, denied
   ordinary or stale review, dismissal, base advance, wrong publisher,
   wrong workflow/check provenance, duplicate results, protected workflow
   changes and agent updates to main. Confirm that enforcement denies
   bypass and that a valid human change can merge. Export rule and check
   provenance snapshots privately, with no secrets. Hold the rollout on
   any gap in the smoke matrix.

The [local receipt guard](implementation/milestone-h.md#release-evidence-guard)
helps compare exact tuples. Its result conveys no authority over current
review state or merge eligibility. Any needed policy, workflow or ruleset
change discovered in rehearsal requires separate review and approval.

## Temporary first-version owner sign-off

A sole maintainer may explicitly accept an exact protected change on their own PR during first-version development. The trusted-integrity environment must set `ORCHESTRIX_FIRST_VERSION_SIGNOFF=enabled` and its operator list must contain only the repository owner's numeric ID. Independent operator review remains available under the existing rules.

Review the PR and protected delta, then copy the exact scope SHA-256 from the trusted job summary. From the owner's account dispatch `test-integrity.yml` on `main` with the PR number, `signoff_scope`, and a specific `signoff_reason`. The digest covers the repository, PR identity, base, head, and protected file changes. A changed revision requires a fresh sign-off. The job records the owner's reason. Re-running an old dispatch cannot grant a new sign-off.

At first-version completion delete the environment variable `ORCHESTRIX_FIRST_VERSION_SIGNOFF` and restore the independent operator list. A published non-prerelease GitHub Release also makes this path ineligible. Owner sign-off neither grants merge access nor satisfies separate GitHub branch-review requirements.
