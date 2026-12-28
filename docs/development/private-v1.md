# Private V1 autonomous development

> **Historical/private-only procedure.** The source repository is now public and uses `main` and `dev`. The instructions below describe an earlier private engineering authorization and its machine-readable profile, not an authorization to disable CI or integrate into protected branches today. The old helpers still expect the former private repository identity. Do not run them against the public repository until the owner-approved governance workstream reconciles them. See [current public contribution guidance](../../CONTRIBUTING.md) and [status](../current-status.md).

Active from the repository owner's standing directive of 4 December 2026 until
the V1 pre-public-release boundary. This supersedes the earlier session-specific
T05 exception. See the authoritative opening sections of AGENTS, operating rules,
governance and canonical project context. No renewed routine approval is required.

## Enforcement and boundaries

`governance/development-profile.json` is repository-development configuration only.
It must never feed product permission, funding, credential, publication or execution
policy. `governance/development.py check` reports all protected Git deltas but permits
routine changes under standing authority. It still rejects evaluation failures,
invalid file modes/symlinks, modifications/deletions of previously embedded SQL
migrations and changes to LICENSE. Regression, semantic review and honest evidence
remain mandatory; authorization is not proof of correctness.

The owner's [mechanical migration inventory authorization](../operating-rules.md#mechanical-migration-inventory)
applies across the remaining private V1 milestones. Exact approved additive
migration identities, counts, ranges and receipt events can be appended
without another approval. Record each delta and independently verify the
inventory and affected behavior. Immutable migrations, historical cutoffs,
existing behavioral predicates and V11 strict restoration retain their scope.

The original `integrity.py`, `github_gate.py`, strict ruleset, both checked-in CI
workflows and release receipt validator remain byte-identical. Their SHA-256 identities
and the baseline commit are preserved in `governance/strict-v1/baseline.json`.
The raw integrity command remains available for strict auditing, but its report of
routine authorized edits is not a private V1 blocker. There are no configured local
approval hooks. Remote rules and checks must be inspected before integration.

Remote state read on activation: Offline verification, Trusted test integrity and
the historical Pre-T05 focused reconciliation workflows were `disabled_manually`.
Keep them disabled; do not dispatch them. The separately listed dynamic Copilot
reviewer was active; it is not acceptance evidence and was not invoked. Private
visibility was verified. No account permissions or credentials were changed.

Typical local checks:

```sh
python3 -I -B governance/development.py check --base FULL_TRUSTED_COMMIT --worktree
bash scripts/verify-milestone-offline.sh
python3 -I -B tests/independent/governance/test_development_profile.py
```

The retained safety boundaries in AGENTS apply to all commands. Use disposable
isolated test databases, never reinterpret production access as development scope.
Before a push, inspect remote private visibility and disabled verification workflow
state. Do not force-push, rewrite history, delete historical branches/worktrees or
perform hosted product publication. Integrate only after local gates pass.

### Product funding and development authority

Private V1 development can implement and verify local, commercial, prepaid or subscription routes offline. A funded deployment must prove its selected financial ceiling, allowance, reservation and settlement policy before dispatch. Enabling local-only or commercial-only profiles does not require subscription authentication. The owner's subscription-first reference configuration retains its stricter entitlement-only limits. Live product use, credit consumption and spending are separately authorised actions.

## Milestone branch commands

Follow the [complete branch lifecycle](../operating-rules.md#automatic-milestone-branch-lifecycle). From the repository root, start a newly authorised milestone with its unique name and full trusted starting commit.

```sh
python3 -I -B governance/milestone_branch.py begin milestone/NAME FULL_BASE
```

The helper verifies the active private profile, origin, GitHub repository and CI state, absence of the branch on both sides, clean synchronized main and creation authority. It stores a local creation receipt in the Git common directory. A missing receipt on a later task supplies no standing deletion authority. The command reports the initial branch and worktree inventory. Record the full open PR inventory at baseline. The checks require Git and authenticated read access through `gh` to repository, branch, workflow and PR metadata. Safe local deletion requires Git with configurable reference-transaction hooks (`git hook list`).

On the first remote push, use the same task name and starting commit from the clean milestone checkout.

```sh
python3 -I -B governance/milestone_branch.py publish milestone/NAME FULL_BASE
```

Publication here creates a private **development branch**. Git must acknowledge creating a new ref under an exact absence lease. An already present or concurrently created ref, even at the same commit, supplies no ownership. The creation receipt records the first published tip. Later private development updates use normal fast-forward pushes after checking visibility and workflow state. If the initial acknowledgment is lost, preserve the branch for ownership reconciliation.

Record the verified milestone commit before integration. Preserve it when moving to main, integrate without rewriting history, push main after the workflow/visibility check, and run the following command from clean synchronized main.

```sh
python3 -I -B governance/milestone_branch.py finish milestone/NAME FULL_BASE INSPECTED_TIP
```

The command checks ancestry and unique commits, registered worktree occupancy, existing branch protection, PR head/base dependencies, private visibility and disabled verification workflows. It compares the two tips, deletes the remote branch using an exact deletion lease and runs `git branch -d` with an additional expected-tip check while the local ref is locked. It prunes remote-tracking heads, verifies synchronized main, and prints the resulting inventory. Supply the same inspected tip on recovery from partial deletion. Inspect any ref mismatch before proceeding. No other branch or worktree is removed. Keep ignored diagnostics in their owner-controlled location. The helper covers the private repository with no fork network. If forks appear, cross-repository PR dependency evidence is required before cleanup. GitHub has no transaction spanning PR creation and Git push, so maintain exclusive task-branch ownership during the final observation/deletion interval.

The disposable acceptance command exercises real local refs, bare remote, post-inspection races and worktrees with synthetic GitHub metadata.

```sh
python3 -I -B tests/independent/governance/test_milestone_branch.py
```

V02.8 focused verification on the native macOS development host used Git 2.56.1. The command completed 10 unittest cases (exit 0, zero failures or skips). The synthetic remote advanced a ref between inspection and deletion. The bare server rejected the stale lease. A concurrent local update after preflight caused the prepared-transaction hook to reject deletion and leave the updated local ref intact. An independent run of the eight existing development-profile cases exited 0. These tests include clean, dirty, locked, detached and tracking worktrees, ignored evidence, an active bisect, unrelated branch preservation, unavailable host metadata and a same-tip competing branch creation. Actual milestone integration and cleanup require their own live Git receipts.

## Temporary Issue 50 private campaign

The owner reactivated this development profile on 19 December 2026 for the
existing private checkpoint. The campaign covers development, protected test
corrections, test registration, private integration and upgrades of the
existing isolated pilot within its authorized scope. Preserve regression
coverage, historical evidence, production isolation, spending limits and
unresolved operation accounting.

Confluxor authors, independently reviews, verifies, commits and publishes the
Issue 50 draft after exact publication approval. Live inference and spending
retain their separate authorization. No Bedrock activation or additional
purchases are in scope. After Issue 50, address the remaining Release-Blockers.

After the Release-Blockers are resolved, restore the preserved strict profile
and enforcement. Run comprehensive cumulative verification, audit governance
and all protected changes, obtain independent review, and use both enrolled
signers for mandatory release signing. Preserve the adopted trust anchors and
signing identities. Public release requires all strict release checks and
explicit release authority.

## Mandatory restoration before public release

V11 restores the strict profile and freezes the private candidate after
independent enforcement verification. V12 then assesses the complete
candidate and re-verifies affected evidence after remediation. Public
release requires V12 assurance, [V12.1 live acceptance](../../milestones/milestone-v12.1-execution.md) and explicit exact-candidate owner
authorisation. [V12 specification](../../milestones/milestone-v12-execution.md)

1. Stop autonomous milestone progression at V1 pre-release. Select `strict` in the
   profile and reconcile all instruction summaries to strict operation; retain this
   directive and historical progress as records, not active private permission.
2. Verify preserved strict implementation hashes. Any necessary change to the strict
   baseline requires a documented independent security review, not silently replacing
   the snapshot to obtain a pass.
3. Run strict synthetic tests, protected-tree audits and full regression. Have an
   independent reviewer verify changed tests preserve meaningful contracts and
   reconcile every authorized private-period protected delta.
4. Verify local strict enforcement and prepare the exact workflow/ruleset configuration. GitHub Free is fixed. Actual publisher-bound checks, PR-only integration, stale-review invalidation, the main-only environment and denial of unauthorized bypass are mandatory at V13-G01. Remote verification workflows remain disabled before that authorized window.
5. Independently collect the exact strict-enforcement receipt and the separate
   acceptance packet. The same receipt bytes must match the signed
   `strict-local-enforcement` digest at the V11 freeze, or the distinct `strict-remote-enforcement` digest at V13 release review. Keep the evidence in private custody.
6. Adopt `governance/strict-v1/acceptance-trust.json` separately through authorized
   strict main governance. The policy contains `schema: 1`, the exact
   `repository` name, and the distinct `reviewer` and `verifier` public
   `ssh-ed25519` keys without comments, and a `publishers` mapping from the
   canonical protected-check contexts to their exact GitHub App integration IDs.
   Record the independently approved SHA-256.
   Each signer must hold their own private key and validate the underlying
   evidence. Both stages read the separately adopted trust policy through authenticated GitHub readback. The final release stage also reads actual effective remote rulesets, workflow state, publisher bindings, main-only environment and the exact public main.
7. Run the appropriate gate using the exact evidence and the existing H
   release-evidence guard. Run this from independently controlled, verified source.

   ```sh
   python3 -I -B governance/development.py freeze \
     --evidence "$STRICT_RECEIPT" --acceptance-packet "$PACKET" \
     --trust-policy "$PUBLIC_TRUST_POLICY" --trust-policy-sha256 "$APPROVED_TRUST_SHA256"
   ```

   For V13 eligibility, run the same command with `release` and the distinct
   final packet. Obtain explicit owner approval before acting on release eligibility.

Every schema-2 packet binds the repository, commit, tree, phase, approved-policy digest,
and a validity window using UTC timestamps. The exact `inputs` digests cover
the cumulative listing, V12.1 transfer matrix, V13 governance transfer and canonical requirements. Record
a SHA-256 for every independently verified canonical requirement disposition
in `canonicalRequirements`. Include each mandatory retained selector in
`retainedSuites` with the actual `passed` status and `receiptSha256`. Set the
`controls` evidence digests for predecessor engineering, effective strict local enforcement at freeze, protected integrity, source-to-artifact correspondence and the assurance manifest. Final review requires V12 and independent V12.1 evidence plus effective strict remote enforcement. The distinct `remoteGovernance.V13-G01` disposition is `pending` at freeze and must be `passed`, bound to the signed actual enforcement receipt, at final review.

The `transferred` map lists every `Original milestone:Requirement ID` transfer
row, the eleven L121 gates and the three external selector successors. A
freeze packet records these as `pending`, `not-run` or `blocked`. A final packet
requires each to carry `passed` and its independently authenticated actual
receipt hash. Separate `reviewer` and `verifier` sign the same packet bytes
with the SSH signature namespace `v1-acceptance@confluxor.org`. Place the
detached signatures beside the packet as `PACKET.reviewer.sig` and
`PACKET.verifier.sig`. The eligible result is a review input and confers no
authority to publish.

## Current progress

T05 local acceptance is recorded in [the receipt](../verification/t05-acceptance.md).
The recovered serialization repair is preserved, Git configuration/claim races and
portable schema validation are corrected, and real disposable PostgreSQL checks passed.
The independent review's release-gate candidate-binding issue was corrected. The gate
requires clean committed governance inputs plus an exact independently verified receipt.
T05 private integration completed at `70c5eff`; local/remote main were verified equal.
T06 integrated at `584354a` with verified local/remote equality. T07 integrated at `a855461`; T08 integrated at `f5a9bd9`.
The task is stopped at the pre-release boundary. The latest operator instruction
explicitly defers strict-governance restoration and CI activation; no further work
is automatically authorized by this completed task. Live deployment,
hosted product publication, external spending and public release remain gated.

## Disposable verification resources

The development profile covers private disposable database clusters. The regression runner checks utility versions, Darwin IPC headroom where supported and bounded disposable initialization. A prerequisite failure leaves the native gate open. Inspect the private receipt before another attempt. Host IPC remediation, system tuning and intervention in an existing server require separate operator authority. [Verification procedure](../troubleshooting.md#disposable-postgresql-verification)
