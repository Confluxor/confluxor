# Current source and release status

**Snapshot: 27 December 2026.** This page reconciles public source visibility, the branch baseline and the most recent integrated runtime work. It is not a release certificate. See the live [repository](https://github.com/Confluxor/confluxor), [issues](https://github.com/Confluxor/confluxor/issues) and [pull requests](https://github.com/Confluxor/confluxor/pulls) for changes after this snapshot.

## Repository and contribution

| Item | Observed state / required action |
| --- | --- |
| Canonical repository | `Confluxor/confluxor`; formerly `mmeshref/confluxor` and `mmeshref/orchestrix`. Public source, not general availability. |
| Integration branches | `main` and `dev` were both `70b28885ca826b2e71130e7398d1fddde59f152f` before this documentation reconciliation. Check live heads before creating work. |
| Contribution | Issue-specific branch and review PR to the agreed target; follow [CONTRIBUTING](../CONTRIBUTING.md), owner CLA verification and applicable protected branch checks. |
| Governance | The tracked `AGENTS.md` and `governance/development-profile.json` retain the former private procedure. The profile names the old private repository and private-V1 profile; historical disabled-CI procedures are not public-development authority. A mandatory CI ruleset was active for both branches with nine required checks and no bypass actors at inspection; jobs were failing. The protected agent-instruction update, strict-profile migration and complete effective review/CI enforcement remain separate governance work. |
| Licence | [Confluxor Public License 1.1](../LICENSE), incorporated [base terms](legal/LICENSE-BASE.txt), [CLA guidance](legal/README.md). Prior valid grants and third-party licenses retain their scope. [Issue #59](https://github.com/Confluxor/confluxor/issues/59) remains open; The revised licence and CLA 1.1 package is included in this proposed integration; compliant customer-directed inference is permitted subject to the exact terms. The owner-directed internal review is not an external legal certification. Private signing readiness and pre-merge verification follow the [signing procedure](legal/cla/SIGNING-PROCEDURE.md); issue closure and automated enforcement remain separate. |
| Release | Pre-release; no production or stability guarantee. Official distribution and acceptance remain separate. |

## Implemented versus demonstrated

| Capability | Evidence and remaining work |
| --- | --- |
| Local reference platform | V09 accepted at its historical exact revision; V09.1 provider, V09.2 hosted engineering and V09.3 remediation scopes subsequently accepted. This is not acceptance of every later build. |
| Imported issue to draft PR | [Issue #50](https://github.com/Confluxor/confluxor/issues/50) closed after [PR #60](https://github.com/Confluxor/confluxor/pull/60) was merged on 25 December 2026. One subscription-backed Build, contained verification, independent review and exact human approval are recorded. Three CLI review warnings remained; this does not close [#56](https://github.com/Confluxor/confluxor/issues/56) or [#55](https://github.com/Confluxor/confluxor/issues/55). |
| Build lifecycle | Sealed route and stage limits, revisions, scoped recovery, per-candidate checks, retained findings and separate draft approval are implemented. [Current contract](architecture/build-lifecycle-current.md) links the exact source and retained verification. |
| CLI | Offline help, workspace-scoped commands, task assignment, successor intents, maintenance and funding inspection are present. Native Apple Silicon terminal checks and remaining CLI/portal parity are distinct obligations. |
| Managed Team / EC2 | Hosted engineering and controlled fixtures exist. The actual shared AWS Team deployment, scoped multi-user identity, concurrent runs, operational recovery and real provider/PR acceptance are not evidenced by this documentation audit. |
| Distribution | Source and prepared package/install paths exist; signing, notarization, final published artifacts and release acceptance are separate gates. |

## Outstanding release work

The GitHub issue register, not this snapshot, owns the live issue state. As inspected on 27 December 2026, release-blocker issues #42–#49, #51–#52 and #55–#56 remained open; #50 was closed. Pre-V1 items #20–#22, #40, #54 and #59 remained open. [#57](https://github.com/Confluxor/confluxor/issues/57) (automatic draft publication) and [#58](https://github.com/Confluxor/confluxor/issues/58) (AWS Context) remain post-V1; AWS Context is not Amazon Bedrock inference or the Team deployment.

1. Restore and demonstrate strict governance and effective remote CI for the exact candidate, without modifying protected checks outside approved scope.
2. Reconcile historical V11/V12 assurance with the newer integrated runtime and public repository.
3. Complete the [V12.1 native, provider and hosted acceptance](../milestones/milestone-v12.1-execution.md), including the remaining pilot predicates and independent evidence.
4. Complete [V13 distribution and release gates](../milestones/milestone-v13-execution.md) and obtain explicit release authorization. Public source visibility has occurred already; it is not evidence of successful release qualification.

## Reading and evidence rules

- [Project context](project-context.md), [roadmap](../ROADMAP.md), [release notes draft](release-notes-v1.md), [acceptance register](verification/v03-live-acceptance-register.md) and [changelog](../CHANGELOG.md) retain milestone-specific evidence.
- Historical records are evidence at their recorded revision, not operating instructions for today's branches. The regenerated PDFs under [manual/](../manual/) reflect this documentation baseline and contain current reference indexes and onboarding role playbooks. They are pre-release snapshots; consult the live Markdown documentation and issue register. Older editions remain in Git history.
- A passing offline check is not a native or live-provider pass. An approved draft PR is not merge approval, and a GitHub issue closing is not cumulative release qualification.
- No live provider, AWS deployment, installation or release has been exercised by this documentation reconciliation.
