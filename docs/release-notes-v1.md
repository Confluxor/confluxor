# Confluxor V1 release notes draft

This draft describes the locally accepted V09 baseline, V09.1–V09.3 engineering and subsequent integrated Issue #50 runtime fixes. The source repository is public; official publication, download channels, release signatures and general availability remain subject to the separate release process. [Current source and release status](current-status.md).

## Local engineering

The reference Apple Silicon Mac workflow supports local account-backed CLI
sessions, named profiles, reviewed task admission and exact local delivery.
Use a configured workspace and project to select the applicable source and
execution policy. The portal is optional. Confluxor retains the task intent,
source identity, protected verification evidence and accounting state when a
request must pause or recover. [Start with an approved installation](getting-started.md)

A Build creates a candidate for review. An exact local delivery can be
replayed safely under the applicable authority. Intervening edits can make a
candidate stale and require a fresh operation. A governed draft PR uses
separate repository authorization and approval of the reviewed candidate.
These controls do not authorize merging. [Distribution and support](deployment/distribution.md)
· [Draft publication](deployment/stock-draft-publication.md)

## Recent integrated engineering changes

- Issue #50 CLI help and command discovery were delivered through PR #60 on 25 December 2026. The contained verifier and independent review preceded exact owner-approved draft publication and human merge. Three review warnings and a native Darwin terminal qualification remained distinct concerns.
- Imported Builds support bounded revision rounds, compact revisions, compatible predecessor continuation, earlier review evidence, optional per-candidate checks, and read-only excerpt context. A sealed draft policy may list outstanding findings for human review, including explicitly opted-in open errors; that never waives required checks or merge review.
- Recovery carries verified completed stages forward where authorized, preserves uncertain reservations, and permits bounded personal route settings up to the implemented maxima; existing deployments do not automatically adopt new limits.

See the [current Build contract](architecture/build-lifecycle-current.md) for implementation references and verification limits. Issue #56 and the full release gates remain open.

## Platform and provider scope

| Surface | Evidence to date |
| --- | --- |
| Apple Silicon macOS | Reference local installed and native V09 acceptance. |
| Linux and Windows | Scoped portable, packaging or native observations at their tested revisions. They do not confer identical installed workflow coverage across platforms. |
| Remote hosting and GitHub effects | Accepted hosted deployment engineering and independently verified local fixtures. Actual EC2 deployment, hosted provider use and governed external effects remain [V12.1 gates](../milestones/milestone-v12.1-execution.md). |
| ChatGPT subscription and AWS Bedrock | Optional adapters with accepted deterministic control verification. One live subscription-backed draft journey is recorded; full actual bounded provider dispatch and target qualification remain a [V12.1 gate](../milestones/milestone-v12.1-execution.md). ChatGPT subscription requests use deterministic local word and serialized-byte input limits and a local output acceptance ceiling. The approved deferral of upstream subscription generation limits leaves Bedrock's preventive limits in force. |

Keep provider and monetary settings disabled until the exact route and
funding policy are qualified and authorized. Uncertain provider charges remain
open for reconciliation. See the [platform evidence](architecture/platform-portability.md),
[provider contracts](architecture/providers.md) and
[acceptance register](verification/v03-live-acceptance-register.md).

## Upgrade and recovery

Review the compatibility and migration guidance before moving an existing
deployment. Quiesce the exact service and preserve current database, artifact
and credential custody. Restore only from a verified cutoff and reconcile
authority and uncertain effects before restarting product execution.
[Installation and upgrade](installation.md) · [Recovery and rollback](deployment/recovery.md)
