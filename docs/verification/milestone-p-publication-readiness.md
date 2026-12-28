# Milestone P publication readiness — 3 December 2026

> Historical private diagnostic receipts referenced in this record are not included in the public checkout. Their recorded paths and reported outcomes are preserved; this navigation update does not verify the receipt bytes.

**Historical readiness checkpoint.** Subsequent hosted acceptance and publication
are recorded in [P closure](milestone-p-closure.md). Earlier capacity and target
blocks below describe this checkpoint, not the current status.

**P awaits hosted acceptance; B has not started.** Exact initial protected
admission is now approved and reconciled. The [source candidate](https://github.com/mmeshref/orchestrix/commit/0b9c9d9961dc53e9c7b3334de47c05937b2ca26c) derives from
`e6420443430e8880272f952968fd78b0869584ff` and is published on the private
`milestone/p-acceptance-20261203` branch. Its tree is
`15def95b150cd1396cd280d0e417367ec90a54c2`; commit and push exited 0 and the
remote SHA matched. This documentation follow-up does not claim CI acceptance
for either commit; the PR must test its actual final candidate. PR creation is gated on verified included
Actions capacity. No merge, visibility change or release is authorised. Existing
user changes are preserved and only reviewed milestone files are selected.

## Criterion-to-evidence

| P criterion | Current evidence and disposition |
| --- | --- |
| Core/provider independence and two mechanisms | Unchanged Core and native fixture inputs match retained evidence. The recorded independence check exited 0. Native tool-free transport is synthetic; Codex remains the implemented delegated adapter and strict coordinated dispatch remains denied. |
| Typed configuration, policy and default deny | Retained native macOS ARM64 integration: 468 passed, 0 failed, 0 skipped; nine solution projects, build exit 0, zero compiler warnings/errors. Suite commands exited 0. No solution/container build or completed offline suite was repeated. |
| Portable PostgreSQL, isolation and transport | Revalidated receipts cover default/custom fresh identities, migration replay/checksums, runtime transaction rollback and privilege denials, local TLS/SCRAM and cross-environment denial. Interrupted migration 1002 and lost COMMIT acknowledgement have recorded recovery evidence. Production remains unmigrated. External target-network acceptance is unverified. |
| Credentials | Both real existing `testRuntime` and `testMigration` Keychain reads passed interactively through the unchanged .NET reader, exit 0 each. No PostgreSQL connection or production-purpose read was performed. Mounted-secret permissions, symlink denial and fresh-process rotation retain their accepted Linux fixture scope. Unattended access and long-lived pool rotation remain unverified. |
| Native/container deployment | Native macOS ARM64 evidence retained. Each Linux ARM64/x64 container suite has 25 baseline + 14 additive passes, zero failures and one macOS-only skip. x64 ran under Docker emulation on the ARM64 reference host. Native Linux/Windows ARM64/x64 and native macOS x64 still require actual hosted execution. |
| Test integrity | Current reviewed checker is `6bed444174c88c36451f895557ce440666e6e05b`. Raw worktree audit against `1365ce36cd84a3e68fda39ebe8262ae89ebf3c22` exits 1 with ten protected differences. Previously approved workflow/checker/runner changes match. The operator approved all four initial additions; [local exact approvals reconcile](milestone-p-local-integrity.md), exit 0, without changing the raw audit result. No baseline, checker or old approval was changed. |
| Hosted acceptance and publication | Existing private repository and Actions-enabled state verified read-only. All six configured labels are documented standard private-repository runners. Remaining account capacity could not be verified: billing API returned 404 with a `user`-scope requirement; the browser was signed out. No token scope, credential, billing setting or runner configuration was changed. A branch-only push cannot trigger either existing workflow; the PR and CI remain gated on capacity. |

The six runner labels are `macos-15`, `macos-15-intel`, `ubuntu-24.04`,
`ubuntu-24.04-arm`, `windows-2025` and `windows-11-arm`. GitHub lists them as
standard private-repository targets eligible for included usage; that does not
prove capacity remains in this account. [Runner reference](https://docs.github.com/en/actions/reference/runners/github-hosted-runners)
· [Billing API](https://docs.github.com/en/rest/billing/usage#get-billing-usage-report-for-a-user).

## Keychain diagnosis and bounded evidence

The reader starts the fixed `/usr/bin/security` executable with purpose-selected
legacy service/account mappings, no shell and a cleared environment. It closes
stdin, uses a linked 20-second deadline, reads at most 66 output characters and
one error character, requires exactly 64 ASCII hex characters plus newline,
and clears buffers after readers finish. Failure/cancellation stops the process;
it has no fallback credential source. The effective user matched the console
owner. No environment, credential, Keychain or process-command-line dump was taken.

The first attempt here failed before retrieval because the filesystem sandbox
denied the existing .NET file-app cache under Library (exit 1). The authorised
normal sandbox escalation allowed execution. Both test-purpose checks then
returned `Keychain credential format verified.` and exit 0. The agent did not
approve a system dialog, change an ACL, replace an item, rotate a credential or
grant persistent access. No product defect was confirmed and no source/test fix
was made. The original approximately 20-second failures retain **unknown cause**;
current success does not retroactively explain them or certify unattended access.

## Exact protected admission

The full local review package (`diagnostics/p-close-execution-20261203T163308Z/protected-admission/REVIEW.md`; historical private receipt, not in this checkout)
contains the complete diff, all before/after blob identities, modes and rationale.
It covers only these already-existing, previously uncommitted files:

- `src/Orchestrix.Persistence.PostgreSql/PortableVerificationAccess.cs`
- `tools/OrchestrixHost/OrchestrixHost.cs`
- `tools/OrchestrixHost/verification/MilestonePChecks.cs`
- `tools/OrchestrixHost/verification/NativeInferenceFixture.cs`

All before identities are absent; all proposed modes are `100644`. Patch SHA-256
is `dbdc25265e7651799e9684bcc023f65adfda2d8d11a52de2635c1ced2a5f49c8`.
The operator explicitly approved this exact patch in the follow-up message.
Postimage/mode verification and reverse-application validation exited 0. The
[local reconciliation](milestone-p-local-integrity.md) does not change or reapply
these files. The operator-supplied AGENTS instructions and previously
approved CI, checker and runner patches are not being resubmitted. Local exact
admission remains distinct from both raw audit exit 1 and H remote merge control.

## Revalidated receipts and preservation

Receipt revalidation (`diagnostics/p-close-execution-20261203T163308Z/receipt-revalidation.json`; historical private receipt, not in this checkout)
checked every evidence digest recorded by the local integration, original
platform batch and documentation resume: 162, 164 and 183 references respectively,
with zero missing or mismatched bytes. These overlapping counts are digest
comparisons, not additional tests. Of 113 recorded platform build inputs, 112
match; README documentation is the only changed input. Product and test sources
are unchanged. The original platform receipt remains FAIL solely for its
historical document-writer failure; its successful resume remains separate.

| Retained receipt | SHA-256 |
| --- | --- |
| Local integration `milestone-p-local-20261203T154928Z-7efe28e7/result.json` | `99a42e0bea870ad3fa786bf4ff42d9caa6f3fd23cbdce02d083afdf02cec6099` |
| Original platform `platform-acceptance-20261203T161134Z-7c41c866b5d3/result.json` | `06e53d8c542dab3b418881a1c70a3ecfffce7a8329b27373ed21356e4dcf119a` |
| Platform resume `platform-acceptance-20261203T162023Z-495cbd61eb0b/result.json` | `c55d0577d1757e07ca0e8a71f683fe40658cb436456b1a937fcaad834e336205` |

Original review checkpoint evidence directory (preserved unchanged):
`diagnostics/p-close-execution-20261203T163308Z/`. Detailed diagnostics are ignored
and must not be committed. Only reviewed sanitised evidence summaries belong in
the publication candidate. Current evidence identities:

| Local artifact | SHA-256 |
| --- | --- |
| `receipt-revalidation.json` | `83a14a165f4974792d44304074f2a17000ba905477d33611c40280bb1486c9d7` |
| `keychain-acceptance.json` | `6230b4404654766ddc6d291e6093c555f0fa209564d59467fb19554ad7f19bec` |
| `approval-reconciliation.json` | `fd3cc1f4c5d07344b6398cb57cd177c5a1d907445b4237a151c811c700271934` |
| `raw-integrity.json` | `bf80696ac32dc2e41ae057ae09806b455b3c1df36486916b6937664537057b30` |
| `protected-admission/identities.json` | `4a56e110024277866cd245e081b5fc105cc9a50f958d791e832e8eebd330475b` |
| `protected-admission/initial-portable-additions.patch` | `dbdc25265e7651799e9684bcc023f65adfda2d8d11a52de2635c1ced2a5f49c8` |

## Remaining sequence

1. Exact initial admission is approved and reconciled. Verify existing Actions
   capacity without expanding credentials, changing visibility or purchasing usage.
2. The source candidate is reviewed and published on the dedicated private P
   branch: 91 explicitly selected files, no raw diagnostics or credential files.
   Staged/committed tree and exact approvals matched; 620 local link/fragment
   checks passed. After capacity verification, open the prepared PR for the
   existing workflow against the actual final candidate. Main remains unchanged.
3. Verify every required job's actual architecture, counts, denials and checkout
   identity on that candidate. Reconcile any closure-only commit under its own
   required checks, then publish truthful P closure on that branch.
4. Only after P acceptance, branch B from the verified P tip and implement its
   full authoritative accounting/scheduling/recovery scope. Do not merge main.

This review changes documentation and local diagnostics only. It introduces no
provider/platform dependencies, configuration defaults, financial semantics or
architectural decisions. Original configurable defaults are preserved; the
existing narrow independence check remains applicable to unchanged source.
Optional host/provider adapter coupling is unchanged. No live inference, external
spending, production mutation or new dependency occurred. ADRs 0015–0020 were
reviewed and remain unchanged. Diagram status labels were reviewed and updated;
rendered Mermaid verification was not performed.

## Verification at the original documentation checkpoint

`git diff --check` and `git diff --cached --check` each exited 0. A read-only
Python hash/mode/index/branch and Markdown validation exited 0: all source and
protected bytes/modes were preserved, the index and HEAD were unchanged, and
346 local link/fragment references resolved. The final raw integrity invocation
exited 1 with the exact same ten historical differences. The review patch's
reverse-application check exited 0. The complete local results are in
`diagnostics/p-close-execution-20261203T163308Z/verification.json`.

These checks establish documentation consistency and preserved inputs, not P
closure. Exact approval was subsequently supplied and verified; the capacity placeholder
was not an answer. The new records are retained separately under
`diagnostics/p-publication-resume-20261203T165451Z/`. No answer is inferred from
elapsed time.
