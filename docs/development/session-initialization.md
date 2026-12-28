# Session initialization and recovery

> **Scope note:** this procedure retains its exact private-checkpoint contract. The source repository has since moved to [Confluxor/confluxor](https://github.com/Confluxor/confluxor) and is public pre-release. The initializer still checks the former private repository and must not be treated as a passing public-contributor procedure. Use the [contribution guide](../../CONTRIBUTING.md) and obtain explicit owner authority for any alternative custody procedure. Do not weaken the existing checks; the governance workstream owns their migration.

Set `CONFLUXOR_ENGINEERING_CUSTODY` to a private, persistent directory.
From the selected persistent worktree run the same gate at every new session,
resumption or subordinate handoff, before substantial engineering.

    python3 -I -B scripts/initialize-session.py --checkout "$PWD" --checkpoint "$CONFLUXOR_MILESTONE_CHECKPOINT"

Read the [operating rules](../operating-rules.md) and the checkpoint's Markdown
companion. The gate checks physical custody including the common Git directory,
effective global and repository instruction files, actual clean commit/tree,
bundle content, private GitHub visibility and exact backup ref. Where the
checkpoint lists runtime listeners it compares those observations read-only.
A stopped service, interrupted execution or uncertain charge requires separate
effect reconciliation. A passing source check cannot clear an effect hold.

Owner-approved repository-only engineering can use the same initializer with
`--offline-engineering ABSOLUTE_SCOPE_RECORD`. This is for source changes and
disposable offline verification. Use the current checkpoint with its original
`interruptedOperations` entries. The scope record is owner-private JSON with
`schema: 1`, `scope: "repository-engineering-only"`, the exact
`checkpointSha256`, and `interruptedEvidence` mapping each recorded absolute
evidence path to its SHA-256. Keep the owner approval with the scope record.
The initializer checks every evidence digest and continues to verify the exact
Git tree and independently restored private backup. It makes no changes to the
checkpoint, service, provider credentials or accounting. The standard invocation
still refuses interrupted operations. Operational maintenance, live effects and
release each retain their existing authority gates.

### Installed Build maintenance

Use the normal closed selection for the exact target installation. Start the
management surface with admission, dispatch, guarded apply and publication
closed. The current installation configuration read and activation grants
authorize the maintenance status and changes respectively.

1. Read `confluxor platform maintenance status`. If active leases remain,
   allow normal drain and use the retained recovery evidence for uncertain
   dispatches. Historical unresolved dispatches may remain in the report.
2. Run `confluxor platform maintenance begin OP EXPECTED_EPOCH` with a new UUID
   and the observed epoch. It refuses active leases and obsolete epochs. The
   persisted epoch fences an earlier Worker. Status reports the new epoch.
3. Follow the existing stop, verified cold backup and migration procedure for
   the exact installation when required. Preserve accounting and credential
   custody throughout. Keep the installation selection closed.
4. Use the closed management surface and `confluxor platform maintenance end
   OP EXPECTED_EPOCH` with a new UUID and the active maintenance epoch. Restart
   the Worker when ready to adopt the new epoch. Reopening live capabilities
   remains a separate authorized operation.

The version 1 JSON checkpoint fields are `schema`, `state`, `milestone`,
`approvedScope`, `candidate` (commit/tree), `worktree`, `backups` (bundle,
bundle SHA-256 and private ref), `completedRequirements`,
`outstandingRequirements`, `decisions`, `verification`, `approvals`,
`limitations`, `interruptedOperations`, `runtime`, `humanReadable` and
`nextActions`. A recovery-only checkpoint keeps substantial engineering
blocked. Record missing identities and backups explicitly. Persist a new
checkpoint after each meaningful change or verified result.

After V11 integration and approved consolidation, the V12 assurance checkpoint
uses the sole private main ref and the independently restored local bundle.
Set its backup ref to refs/heads/main and supply integratedAssurance with the
retained freezePacket, trustPolicy, trustPolicySha256 and strictLocalReceipt.
The gate requires the primary strict main checkout and the authenticated
historical freeze for the exact commit and tree. Ordinary development
checkpoints still require a separate private candidate backup ref.

Review any nested or override instruction before enabling it. Install the
[global policy](global-agents-policy.md) under the effective Codex home, while
preserving existing instructions. Inspect the selected override and byte
budget. Use `codex debug prompt-input` for a model-free fresh discovery probe
and record the active policy marker. Alternate worktrees and agents use
the same checkpoint gate before operating on their own worktree.

Candidate setup, native acceptance, packaging, backup and restore procedures
must run the documented [custody preflight](../operating-rules.md#durable-engineering-custody)
for every retained destination before creating it. Record source and receipt
identities outside Git and use independent destination readback.
