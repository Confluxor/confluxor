# Current governed Build lifecycle

This describes the integrated source at the 27 December 2026 documentation baseline, not a universal deployment qualification. The [status record](../current-status.md) separates implementation, offline verification, limited live evidence and remaining release gates.

## End-to-end flow

```mermaid
flowchart TD
  Issue[Imported issue revision and authorized assignment] --> Intent[Intent, source seal, selected execution policy and funding]
  Intent --> Author[Author or bounded revision]
  Author --> Candidate[Materialized candidate and digest]
  Candidate --> Precheck{Optional sealed candidate checks}
  Precheck -->|Disabled or result recorded| Review[Independent review with exact candidate evidence]
  Precheck -->|Unavailable| Stop
  Review --> Decision{Policy-bound decision}
  Decision -->|Revision allowed| Author
  Decision -->|Reject, exhausted rounds or invalid evidence| Stop[Blocked or terminal outcome]
  Decision -->|Accepted under sealed policy| Verify[Final contained verification]
  Verify -->|Failure with sealed round left| Author
  Verify -->|Failure without eligible revision| Stop
  Verify -->|Pass| Manifest[Candidate commit and exact manifest]
  Manifest --> Human[Interactive approval of exact digest and findings]
  Human --> Publish[Separately authorized draft PR]
  Publish --> Merge[Independent GitHub review and protected merge process]
```

The optional pre-review check is not a substitute for final verification. An unavailable verifier, failed required check, incomplete revision or rejected review cannot be silently accepted. A stage or publication with uncertain effects must be reconciled before another effect. Approved draft creation never authorizes merge, deployment or release.

## Sealed Build policy options

These controls are revision-bound fields of [`BuildExecutionPolicy`](../../src/Confluxor.Core/BuildLifecycle/BuildExecutionPolicy.cs). The newer optional switches preserve legacy serialization and digest when omitted/default; the revision count itself remains a sealed field. Do not change a sealed run in place to obtain a different result.

| Field | Contract |
| --- | --- |
| `maximumRevisionRounds` | Bounded configurable rounds, 0–8; parent capacity and stage limits constrain execution. |
| `compactRevisions` | Requires at least one revision round. Replacements that cannot be applied are reported rather than silently accepted; incomplete changes cannot pass. |
| `continuePredecessor` | Start from the last reviewed candidate and open findings of an explicitly superseded run, under a compatible seal. |
| `reviewHistory` | Provide bounded earlier findings to revisers and reviewers, including an eligible continued predecessor. Requires `compactRevisions`. |
| `candidateChecks` | Check each candidate before review and bind the durable result to its digest and author dispatch. Requires `compactRevisions`. Final checks still run. Migration 1061/61 adds the per-round record. |
| `excerptContext` | Supply read-only surrounding source for writable excerpts; no expansion of the write grant. Requires `compactRevisions`. |
| `warningsDoNotBlock` | With `candidateChecks`, a passing, complete candidate can be accepted when a revise response reports no errors; all outstanding findings enter the approved evidence. Explicit rejection still stops. |
| `openErrorsFromRound` | Optional explicitly sealed draft policy, requiring `warningsDoNotBlock`. Starting at the selected zero-based round, a checked, complete candidate can reach human approval with open errors identified as such. It is not a waiver of checks or merge-quality requirements. Without this opt-in, open review errors block acceptance. |

See the [policy validation](../../src/Confluxor.Core/BuildLifecycle/BuildExecutionPolicy.cs), [generated Build orchestration](../../src/Confluxor.Core/EngineeringWorkflowService.GeneratedBuild.cs), [candidate-check record](../../src/Confluxor.Core/BuildLifecycle/BuildCandidateChecks.cs) and [Phase 1A verification](../verification/build-lifecycle-phase1a.md).

## Authority, limits and recovery

- An imported task requires its authorized current revision and assignment. Reconfirm an assignment after a source issue edit; never infer authorization from a GitHub display name.
- A personal Build route may select up to 786,432 serialized input bytes and a qualified personal subscription transport up to 900 seconds. The configured route, sealed stage, grant, lease and provider evidence may impose lower limits. The global and per-provider budgets remain enforced. These maxima are not recommended deployment defaults.
- Carry a completed author or accepted stage forward only through the supported typed renewal. An attested never-sent stage can be retried under the recorded recovery authority without charging an attempt. A sent-but-unresolved stage retains its original conservative reservation and is eligible for an explicitly authorized successor only under the recovery contract.
- Final local verification uses `LocalComputeSlots` at global and provider scopes. Policy-bound provisioning adds the required global account when the approved plan contains only provider slots, with its limit derived from those approved slots. Do not arbitrarily increase capacity to clear a block.
- One Build is checked at a time. A Build that finds the checks of another Build running waits in PostgreSQL, and the background worker continues it under its current authority. A Build with stages waits as a queued job. A Build without stages has already settled its author, so its outstanding checks are recorded in the verification table instead. [Evidence](../verification/busy-build-worker.md)
- Draft publication binds the reviewed candidate, base, report digest, approved target and risks to exact human approval. It creates a draft, not a merge. Source changes, revocation or a mismatched publication intent can invalidate progress.

[Personal managed engineering](../deployment/personal-managed-engineering.md) · [Sender limits and recovery](../deployment/dedicated-provider-sender.md) · [Draft publisher](../deployment/stock-draft-publication.md) · [CLI help and commands](../../tools/ConfluxorCli/README.md)

## Evidence

The real issue #50 journey, draft PR #60 and subsequent integration establish one scoped live workflow. The phase records include earlier failed attempts, revision checks and recovery evidence. The accepted review of PR #60 still listed three warnings; the issue closed on 25 December 2026. Remaining full local, hosted, provider, security and release acceptance is tracked separately by [the issue register](https://github.com/Confluxor/confluxor/issues) and [V12.1](../../milestones/milestone-v12.1-execution.md).
