# Confluxor roadmap

> **Current reading note (27 December 2026):** [Current source and release status](docs/current-status.md) reconciles the now-public repository, `main` and `dev`, Issue #50/PR #60, and outstanding V1 work. Historical milestone plans below retain their original approval and evidence scopes. Public source access does not establish an official release.

Issue #103 is in review. A Build that another worker continues, or that waits for the checks
of another Build, is reported as in progress and is continued by the background worker, for
Builds with and without stages. It corrects the cause of the AT08 and AT10 failures on Linux.
Both tests stay in the nightly and manual runs until PR coverage is restored.
[Evidence](docs/verification/busy-build-worker.md)

Issue #45 (portal provider sign-in) is in progress. The Worker API and the portal panel for the
personal ChatGPT sign-in are implemented and tested against a synthetic guard. The credential
guard of Issue #55 is connected in code and tested with a simulated OpenAI; no installer enables it yet.
Hosted sign-in remains. [Contract and limits](docs/frontend/v06.1/provider-sign-in.md),
[test record](docs/verification/issue-45-portal-sign-in.md)
Issue #42 (portal onboarding without Terminal commands) is in progress. The first part covers
a setup progress list, first project creation on the personal workspace page and an offline
practice run. Still open: a real provider, spending and compute limits, the hosted journeys,
the unavailable provider and denied operation cases, and an installed-bundle journey.
[Test record](docs/verification/issue-42-onboarding.md)
Issue #56 (imported Build path) is in progress. A Build of an issue over 8,192 UTF-8
bytes is now refused before a run exists. Approve and publish now check the issue on GitHub
and refuse a changed one. The draft links to that issue with `Refs`. Jira sources still rely
on their last sync and get no link. Registered tests cover a second issue, synced and unsynced
late edits, and altered code. Still open work includes a run with a real issue and provider.
Test records: [text limit and isolation](docs/verification/issue-56-imported-build-tests.md),
[unsynced edits and issue link](docs/verification/issue-56-unsynced-issue-edit.md)

Issue #50 is delivered. Replacement M (run 2f86c2e6) was accepted without errors, passed
its contained verification and was published as draft PR #60 after the owner's exact
interactive approval on 25 December 2026. The owner merged it, and the runtime work behind
it is consolidated into private `main`. Deferred from its review: three warnings about CLI
recovery hints and repeated help markers. The V1 strict-governance, acceptance and release
gates below are unchanged and still open. The next paragraphs are the history of the runs.

Replacement I used all eight sealed revision rounds, and its last review still asked
for three changes. A replacement run can now be sealed to continue from the last
candidate of the rejected run it supersedes. Replacement J did so in a live run and also
ended after eight rounds, because the reviews kept finding other examples of the same
causes. Replacement K gave authors and reviewers all earlier findings and also ended after
eight rounds. Running its last candidate offline showed that 31 of its 79 tests failed.
No review had seen a test result, and code outside the writable excerpt was hidden. New
runs can be sealed to run the required checks before each review and to show the
surrounding source. Independent verification and the live run remain.

Replacement G ended `ArtifactIntegrityError` because one quoted text in a revision
did not match. New runs can be sealed with compact revisions that leave such a
replacement out and never approve the incomplete candidate. Personal Build routes
can select requests up to 524,288 bytes. Both are implemented and verified offline.
An enrolled personal receiver also accepts a listener certificate that is renewed
with its enrolled key. Packaging, independent verification and the next live run
remain.

Replacement F ended `ReviewRejected` after its only sealed revision round. The
next pilot run needs several rounds: configurable revision rounds (migration
1059), renewal of a stage that was never registered and two more rebind guard
histories are implemented. Failed required checks also use a revision round
(migration 1060). Installed journeys, packaging, independent
verification and the live run remain. The paragraphs below describe the earlier
recovery of F.

Replacement F's run 8c5a8283 completed its author, then blocked at Review
because the review request was larger than the 262,144 B input limit. Three
general corrections prepare its in-place recovery:

- compact JSON stage requests;
- an explicit `InputLimitExceeded` block reason (migration 1058);
- a review renewal that carries the completed author with bounded operator
  evidence.

After Gemini verifies the exact candidate, the isolated pilot installs it and
continues F within its three remaining Build calls and the 448,247 output
ceiling. Confluxor then completes review, revision, final review, verification
and candidate creation. Draft publication still requires the owner's exact
approval.

Replacement D's run 5633945e was sealed and launched, but PostgreSQL refused its
author before transmission (`reason=execution-window`): migration 1056 still capped
the sealed sender window at 300 s. Nothing was sent and no inference was used.
Forward migration 1057 raises that cap to the 900 s technical bound. An audit of
every execution-time constraint across the Host, Worker, native sender,
transport, PostgreSQL, leases, grants, catalogue, scheduler, verification and
recovery found no other point that refuses the pilot's pump-driven 900 s author.
It recorded the remaining tight margins and operating preconditions in
troubleshooting. The run also stayed in `Authoring` with a pending review; an
unrecoverable unsent stage now blocks with its deadline reason. Replacement E will
cancel 5633945e, apply 1057 and run within the approved four-call limit.

Replacement C's author (run 2b0246b1) was also cut off at 298.5 s. That makes two
consecutive authors stopped by the fixed transfer bound. The bound is now
configurable up to 900 s across the managed limits, a version 2 native bridge
export and the macOS ingress. Configured values are unchanged until an operator
raises them. Replacement D will raise only the Author stages and the route, with
a rebuilt bridge and ingress, then rebind and run within the approved four-call
limit.

Replacement run 751070f6's author call was cut off at the 300 s native transport
bound. The sender had claimed it but recorded no outcome, so supported
reconciliation cannot settle it, and Confluxor counts it at its full assumed
ceiling. Replacement C needs one more sender rotation, and the rebind guard
refused that run. The Host guard now accepts a cancelled, interrupted Build run
whose only unresolved stage is such a request, and keeps the request uncertain.
A pilot regression on a private copy accepts 5 shapes and refuses 39 variants,
including unrelated live and unsettled work. With the cancellation applied, the
terminal, blocked, mixed-review and new regressions all pass. No replacement C
inference has begun.

The replacement run's first launch came too late for its author stage window, so
Confluxor blocked it (ExecutionDeadlineExceeded) before any stage existed. The
successor run needs one more sender rotation, and the rebind guard did not yet
recognize that cancelled, never-staged run as inert. The Host guard now accepts
exactly that shape. A pilot regression on a private copy accepts it and refuses
17 variants. No replacement inference has begun.

The replacement run's seal then stopped because editing Issue #50 left its local
assignment bound to the previous issue revision, so the task had no owner. The
engineer CLI now exposes the existing assignment endpoint as `task assign`, letting
the operator re-confirm the same owner for the edited text without the portal.

The C7c review ended its run Rejected, and the replacement run's sender rebind
then refused that terminal history. The Host guard now accepts a terminal
Build run whose every stage is settled and holds nothing. A pilot regression
on a private database copy accepts the real history and refuses 26 negative
variants. Packaging, the output-capacity restoration and resumed activation
still await operator approval. No replacement inference has begun.

Pilot-faithful reconciliation of the 61794d87 candidate found a client-abort
defect: `run continue` could strand a minutes-long review as uncertain. The
continuation routes now stop a committed effect only on Host drain. Slow
CLI-driven and pump-driven installed review journeys pass offline. The pilot
procedure now keeps the admitted credential continuity, refreshes the expired
enrollment and lets Confluxor's pump dispatch the review. Exact runtime and
activation approval remain pending; no successor review inference has begun.

The stopped isolated pilot has completed migration 1055 and sealed-author
adoption. A refreshed same-account credential exposed a disabled-sender rebind
guard refusal for the inert successor parent. The narrow guard correction has
passed a read-only pilot check; exact replacement packaging and activation
approval remain pending. No successor review inference has begun.

The C6 activation stopped before any live step. The pilot's provider
credential had expired, a closed start refused at the sender check, and the
rotation's sender rebind refused while the never-sent review remained
uncertain. The C7 candidate lets a fully closed Host recover locally with an
expired grant, without allowing inference, and lets the rebind guard accept a
successor whose only review attempt is an attested, zero-use non-send. These
changes were verified offline with component checks and an ordered replay on a
copy of the stopped pilot database. Full joined replica acceptance was not
performed; see [C7 evidence](docs/verification/build-lifecycle-phase1a.md#c7-expired-credential-recovery-and-rebind).

The C7 activation completed its backup, runtime staging and migration 1056,
then stopped before any effect. The closed recovery start refused at
`personal-execution-provisioning` because the pilot's pinned output policy
required a current qualification. C7c keeps that policy in a closed
local-recovery process of the current epoch. Its procedure resumes from the
C7 checkpoint without repeating the backup or the migration. See
[C7c evidence](docs/verification/build-lifecycle-phase1a.md#c7c-closed-start-provisioning-and-resume).

The fourth Issue #50 pilot activation exposed a locally refused, never-sent
successor review. The private candidate settles a sender-attested non-send at
zero use without spending an attempt, renews the admitted review and admits
one approved recovery under the renewed checkpoint. The installed
native-sender journey and a disposable pilot-replica replay passed offline.
Packaging, pilot activation, the extra review request and publication remain
separately approved steps.

The admitted Issue #50 review-only successor is retained. A narrow review
renewal transition is implemented and has passed disposable PostgreSQL checks
on both migration lineages, including an expired undispatched review stage and
unchanged historical reservations. The joined installed personal grant rotation
and synthetic draft journey passed offline. Pilot activation remains separate.

The complete installed synthetic Host journey has now passed from typed
successor registration and dispatch-closed author adoption through independent
review, Docker verification, candidate commit and native draft publication.
The original uncertain review and output-token holds remained intact. Exact
pilot packaging, approval and live continuation remain pending; this offline
result is not live pilot acceptance. F1 late original-review settlement remains
deferred until the public-release correction, with the pilot operational rule
prohibiting reconciliation of that review before successor review settles.


The isolated Issue #50 pilot has a verified cold backup and forward migrations
1052–1054. Installed Host–Worker–Sender qualification passed. Confluxor created
one duplicate-fenced review-only successor and sealed its source without author
inference. A distinct-run source-hash defect blocked adoption; the focused
correction is verified offline and awaits an exact pilot runtime upgrade.
Independent review, engine verification, commit creation and draft publication
remain the delivery sequence; public release gates remain separate.


The reduced V1 Build lifecycle uses migrations 52 and 1052 for durable state,
53 and 1053 for restricted sender authority, and 54 and 1054 for bounded
legacy-author adoption. Durable stage execution, provider authority,
review recovery, local verification and native publication qualify as separate
deliverables before installed pilot execution resumes.

Policy-bound Build intake, stage checkpoints, conservative token-capacity
accounting and explicit reviewer-successor persistence have focused offline
verification. A read-only maintenance preview preserves historical exposure.
Phase 1B has scoped deadline and revocation evidence, private sender outcome
custody and catalogue renewal checks. Integrated continuation, sender
reconciliation, operational maintenance and cumulative acceptance remain open.

Phase 1C records local verification and reviewed commit preparation as
durable transitions. Native loopback verification has exercised review
artifact checks, target drift and draft acknowledgement recovery. Operational
maintenance and the integrated acceptance matrix remain required before pilot
execution.

The issue #50 Build prerequisite adds opt-in personal subscription execution budgets. Independent exact-candidate and live-provider qualification remain separate gates. Direct-intent replay revalidates its current qualification. The local runtime also supports a pinned quarantine capacity upgrade and automatic catalogue renewal between Build stages.

## Current milestone status · 15 December 2026

The personal capacity upgrade validates mixed qualification and unresolved author holds, including canonical lowercase author recovery permits. Installed S7 and live feasibility require separate evidence.

The isolated S7 pilot qualified the subscription route. Its first Issue #50
author dispatch entered reconciliation during the native TLS handoff. The
dispatch and its reservations remain in custody. Offline ingress verification
and live Build acceptance are tracked independently.

Stored personal Build input limits can be revised through authorized configuration. Offline S5 and installed acceptance are tracked separately.


V12.1 personal recovery includes support for an equivalent refreshed
projection of a sealed imported task, including after the original author
checkpoint. Live execution still requires a fresh
source observation and a scoped execution renewal.

Recovery after an unknown author outcome still requires a durable,
separately authorized attempt that preserves the original claim and holds.

V09 through V10 engineering are accepted and privately integrated. V10 closed at
`31dfb88bc06a959c421e9e114a013ea92cf0e133`. Installed and deterministic
evidence retains its original scope. Actual provider, EC2 and joined target
acceptance remain pending V12.1. See the
[acceptance register](docs/verification/v03-live-acceptance-register.md) and
[milestone index](milestones/00-index.md).

V11 prepares strict local governance and the exact private candidate freeze.
V12 independently assesses that candidate. GitHub Free is fixed. Actual
remote governance remains mandatory at
[V13-G01](milestones/milestone-v13-execution.md#v13-g01---controlled-visibility-and-mandatory-effective-github-enforcement),
after separate visibility authorization and before distribution.

The notes below preserve revision-bound historical checkpoints.

The V12.1 personal pilot is testing recovery of an expired execution window
for an already accepted and sealed imported Build. The original issue source
and runtime maintenance candidate have separate revision custody.

The personal pilot separates expired local occupancy from durable reservations.
Up to three selected unresolved qualification dispatches still count against the original
token ceilings. The closed renewal path checks all selected original histories before rebinding. Live
acceptance and exact Build capacity require current evidence. A stopped named
personal installation can narrow its route output limit without changing the
capacity accounts or their reservations.

The personal scheduler verifies that each pinned unresolved qualification
still has its full durable reservations before isolating local occupancy.
The closed sender rebind separately checks terminal settlement and released
holds for completed history.

V12.1 adds closed first enrollment for a named personal subscription
receiver. Live enrollment, provider dispatch and draft publication remain
separate installed acceptance checks.

The personal pilot can pin an executable remote profile to an exact imported
task revision. Closed pre-submit enrolment still establishes read access.
An installed Build needs its separate task-bound execution policy.
The named personal subscription installation can adopt that policy by
replacing the management process while retaining the qualified sender.
The local personal Build can use a digest-pinned private CLI verifier
prepared from the exact reviewed baseline and cached toolchain images.
The native Worker checks that the verifier's configuration and durable
ownership directories are private and inside the enrolled personal profile.
Personal pre-submit also supports reading workspace provider eligibility
under the existing installation provider-read grant and workspace membership.
The qualification scheduler can reserve a single source-free subscription
operation through the installed command. Its actual usage counts toward the
same output limit as the four possible personal Build inference stages.
Engine verification has a separate local compute reservation. Live receiver
qualification remains open.

Personal provider-managed ChatGPT qualification can represent a scoped
registered-app route with unavailable financial metadata. Policy enforcement
at Worker admission and durable review and export acceptance remain open.

The private Qwen pending-debit projection distinguishes a verified response
from final settlement when the exact dispatch's USD holds remain intact.
Durable continuation through review and export while billing is pending
still needs implementation and PostgreSQL restart verification.

The private local engineering bootstrap adds remote candidate export and
individually pinned paths for CLI, onboarding and additive regressions.
Remote capture checks proposed additions against the complete pinned Git
tree before granting an absent path.
An opt-in offline imported Build now supports separate author and reviewer
dispatches. Pinned source excerpts reduce the input and replacement size for
large authorized files. Imported export requires a durable acceptance of the
exact diff by a separate reviewer and revalidates the contributing settlements.
When the reviewer requests a revision, completion uses the revised dispatches
and export checks the original round as well. The version 3 rehearsal now
exercises revision requests for workspace edits. The qualified loopback
route now has separate local child grants and a launch-time reservation
check. Disposable runtime verification exercises both review rounds,
restart after author settlement, and exact authorized export. Installed
activation with an independently qualified local model and real issue
delivery remain open under V12.1. The implementation also admits qualified
dedicated subscription and metered senders. Metered admission accounts for
both review rounds before the first call. Live sender acceptance remains open.
[Managed engineering guide](docs/deployment/personal-managed-engineering.md#configure-a-qualified-local-imported-build)

[Issue #38](https://github.com/Confluxor/confluxor/issues/38) tracks local token
accounting for metered inference as a V1 release blocker. The initial Haiku 5.5
and GPT-OSS 20B targets require exact provider qualification before pilot use.
[Qualification contract](docs/deployment/metered-local-token-accounting.md)

V6 adds a personal sender selection, a registered model catalogue check
and separate qualified imported author and reviewer routes. Complete the
private request envelope, installed rehearsal and independent evidence of
bounded subscription usage before live qualification.
[Personal sender lifecycle](docs/deployment/dedicated-provider-sender.md#personal-macos-receivers)

The Issue #50 runtime prerequisite includes imported Build successor fencing.
Targeted acceptance and protected fixture approval are tracked independently from the issue implementation.

## Historical progress snapshots (retained)

All eleven V08 deterministic native acceptance journeys passed at their
individually tested revisions. The final AT05 GitHub trigger and replay case
passed at clean candidate `b047322c8602daa7e82d306f49c7b03f3eae72a4`.
The separate controlled six-file guarded delivery also retains acceptance.
The retained closure receipt records private integration at `70237a4d3d5e804f1b82322d136b7425d314a62b`. V08 remains closed. AT12 local qualification proceeds in V09. Live providers, EC2 deployment, V10 documentation cleanup and release authority remain separately gated.

V09 must correct the historical interactive native personal default and the diagnostic-only restriction before installed closure. The owner approved OS-account-backed personal sessions and exact-operation privilege authorization in [ADR 0049](docs/adr/0049-local-first-personal-identity-and-on-demand-privilege-elevation.md). The corrective candidate implements account-backed sessions, named-profile isolation and pinned personal engineering composition. Installed qualification remains open, including the explicitly pinned member allowance and compute provisioning, protected Build, accounting and guarded delivery. [V09 candidate](docs/implementation/milestone-v09.md)
[V08 native reconciliation](docs/verification/v08-continuation-reconciliation.md)

V09 retains the accepted personal Build, exact delivery and dirty-Git stale-source refusal. Managed interactive authentication, installed managed source and concurrency, protected execution, and populated restore retain their scoped receipts. The staged-acknowledgement cold restart, managed browser engineering, foreign-account witness and final cumulative qualification remain open. Local archive preparation now detects an empty output from the selected OpenSSL before treating it as a backup. [Recovery preflight](docs/deployment/recovery.md#encrypted-database-and-artifact-archives)

V07 is formally accepted, integrated and closed on main at `d92fba253d40f572b744f7c01939f014d105e733`. The provider-free and unfunded Apple Silicon installation and lifecycle retain their tested revision. Actual provider authentication and explicit funding selection remain open in V09.1. [Native acceptance](docs/verification/v07-owner-native.md#final-owner-native-acceptance)

V06 and V06.1 are accepted. V06.2 is the Confluxor technical rename and the owner-controlled private repository and website trust cutover. [V06.2 status](docs/implementation/milestone-v06-2.md)

The P39 engineering corrections passed deterministic resource ordering and adapter attribution checks. Native restart and refusal acceptance remain open for the corrected application. [Evidence](docs/verification/v06-native-closure-progress.md#p39-engineering-graph-and-adapter-attribution)

Guarded hybrid HTTPS for typed work sources has disposable Jira and GitHub wire evidence. Native PostgreSQL and target artifact qualification remain open. [Source invocation](docs/verification/v06-work-source-invocation.md)

The optional POSIX provider withdrawal has synthetic stock gateway and upstream denial evidence. External service administration and composed ingress rollover still require target qualification. [Provider withdrawal](docs/verification/v06-provider-credential-withdrawal.md)

Admin and the CLI expose current qualification for installed providers, versioned discovery of approved metadata and an independently granted local custody proof. Target provider and native management qualification remain open. [Provider model verification](docs/verification/v06-provider-model-lifecycle.md)

The private integration candidate includes purpose-scoped model discovery, workspace naming, assigned-run governance, and the Worker and CLI contract for delegated workspace provider eligibility, including serialized adapter handoff. Merge review still depends on exact protected authority, applicable reference-Mac functional verification and resolution of demonstrated blocking defects. The website and its delivery workflows follow the authoritative main revision `9aedf4885c19`. [Integrated management](docs/frontend/v06.1/integrated-management.md)


Private V06/V06.1 integration is in progress. The Worker, CLI and optional console share personal onboarding, membership discovery, scoped installation reads, managed stop controls, enrolled engineering generations and bounded global USD limits. Installation administrators can read local diagnostic queue totals through both clients. A separate trust grant exposes installed identity policy, request transport evidence and optional HTTP response counters. Clarification and backlog reads use durable current-authority delivery. The enrolled provider/model lifecycle selects a qualified stock configuration for restart. Native qualification remains open for these paths. Assigned-run provider evidence uses the same scoped read across these clients. [Assigned-run provider evidence](docs/frontend/v06.1/personal-provider-evidence.md) Remaining work includes independently verified rule coverage, backend-specific credential withdrawal, management and reporting parity, native qualification, protected approvals and controlled performance. [Integrated management contracts](docs/frontend/v06.1/integrated-management.md) · [Queue implementation](docs/frontend/v06.1/installation-queue.md)

Installation incident observation reads the configured instance-metric aggregate through a dedicated Worker, CLI and console contract. Native PostgreSQL evidence is pending. [Installation incident verification](docs/frontend/v06.1/installation-incidents.md)

Workspace response finalization handles client closure after a completed body. The native refusal receipt and publication effect attribution gates remain open. [Verification](docs/verification/v06-residual-closure.md#completed-workspace-response-evidence)

Published draft receipts require current reviewer authority through the HTTP body handoff. [Verification](docs/verification/v06-residual-closure.md#published-draft-receipt-handoff)
Stock publication now scopes repeated repository read checks to the approved run and recalculates current policy. The claim, branch, draft intent and submission continue to require full proofs. Exact installed acknowledgement tests remain open. [Publication evidence](docs/verification/v06-native-closure-progress.md#stock-publication-remediation)

Workspace membership and member-credit changes recheck current request authority immediately before PostgreSQL commits. Native database qualification remains open. [Commit authority evidence](docs/verification/v06-workspace-mutation-commit.md)

Outcome reporting confirms task outcomes, metadata and redactions through a bounded receipt tied to the exact committed operation and current recipient. Native database qualification remains open. [Report mutation receipt evidence](docs/verification/v06-report-mutation-receipts.md)

Installation provider registration can declare, activate, disable and restore a single signed enrollment without changing unrelated providers. Local qualification uses synthetic signed catalogs. [Provider registrations](docs/frontend/v06.1/provider-registration.md)

The latest V06 delivery repairs scratch recovery and advances NTFS custody, credential activation and runtime governance. The remaining four implementation gaps and installed gates are tracked against the exact candidate. [Scope and evidence](docs/verification/v06-native-closure-progress.md)

R-SEC-040 gains a recoverable POSIX direct listener lease and observed TLS activation or rollback. Installed TLS, ingress forwarding and upstream credential revocation retain separate gates. [Focused evidence](docs/verification/v06-management-tls-cutover.md)

R-SEC-040 adds observed Worker OIDC trust activation and rollback with a retained revocation floor. A separate same-profile operation makes linked principal withdrawals durable across restart. Upstream identity administration and installed verification remain open. [OIDC verification](docs/verification/v06-management-oidc-cutover.md)

The current V06 candidate implements operation-bound exceptions, advances four other partial requirements and fixes the legacy migration role input. The tally is 1 independently verified, 34 implemented with verification outstanding and 4 partial. [Candidate evidence](docs/verification/v06-final-candidate.md)

The overnight checkpoint added effect-time identity rechecks, optional Windows CMS archive rotation and a synthetic HTTPS named-group check and recorded five partial requirements. [Overnight verification](docs/verification/v06-overnight.md)

V06 now records durable trusted Git and artifact ownership, qualified late provider settlement and branch-only publication continuation. The adopted Mac run passed eight scoped steps. Both publication cases stopped during the two proxy restarts because the fixture added a function and trigger refused by the portable checkout. Native qualification of the new recovery mechanisms is pending. [Recovery evidence and qualification](docs/verification/v06-execution-recovery-completion.md)

V06 residual work adds publication database acknowledgement recovery, effect-time identity rechecks, bounded engineering drain and POSIX CMS migration resume. The owner-native Batch 3 results passed both macOS launchd lifecycle scopes. Native database fault scenarios, complete mediation, platform recovery and exact-candidate verification remain open. [Residual implementation and evidence](docs/verification/v06-residual-closure.md)

V06 Batch 2 adds an optional Windows guest executor and portable Windows cutoff capture, verification and runtime-state restore. The exposed Windows profile still requires installed containment, crash, credential and recovery evidence on x64 and ARM64. The reference Mac's original reporting journey and minimal Background probe passed at the adopted Batch 2 revision. Later scoped Background lifecycle evidence and exact cumulative acceptance are tracked in the residual V06 record. [Continuation and owner-native checks](docs/verification/v06-batch2-continuation.md)

V06 closure is in development. The original guardrail restoration and installed prepaid-only checks passed on the reference Mac at `8dad2175`. Both corrected authority cases passed on the reference Mac at `35081cf`. Registration adoption, Windows engineering and recovery, independent cryptographic coverage, matched performance and exact cumulative verification remain open. [Closure ledger](docs/verification/v06-implementation-closure.md)

V06 is in development on its milestone branch. The 39 dispositions, intermediate native results and integration blockers are recorded in the [V06 report](docs/implementation/milestone-v06.md). Preserve the historical Object Lock attribution and organizational custody limitations. Continue to substantiate security claims and resolve demonstrated evidence-integrity defects. The owner accepts single-owner operation throughout V1. See the [V07 handoff](docs/implementation/milestone-v07.md) for the private distribution candidate and approved acceptance scope.

Both Windows architectures passed scoped native management qualification on their recorded revisions. ARM64 also passed the complete fresh fixture provisioning path. Broader Windows workspace, database and engineering acceptance gates remain open. [Windows ARM64 evidence](docs/verification/v06-windows-arm64.md) · [Windows x64 evidence](docs/verification/v06-windows-x64.md)

## Approved V06 to public V1 sequence

The standalone CLI accepts the existing installation commands before workspace selection. Offline executable checks passed. The installed Worker and CLI scenario still requires exact native qualification. [Verification](docs/frontend/v06.1/installation-evaluation.md#headless-cli-verification)

Workspace delegation supports the single narrower permission to read
effective provider eligibility for an active team member. Both clients
share the grant lifecycle. Native database, independent browser and
remaining delegation families are separate gates.
[Delegation contract](docs/frontend/v06.1/workspace-provider-delegations.md)

Installation-granted named-team creation uses the shared membership, naming
and security decision stores, with the same command in the console and CLI.
Native database and integrated browser qualification remain open.
[Creation contract](docs/frontend/v06.1/team-workspace-creation.md)

The direct user and service self-identity disclosures now require current
recipient authority at the HTTP handoff and acknowledged evidence in governed
deployments. Physical journal fault and independent end-to-end qualification
remain open. The shared installation read boundary also checks a TLS-only
credential withdrawal before writing the response body. [Verification scope](docs/verification/v06-self-identity-disclosure.md) · [Installation epoch evidence](docs/verification/v06-installation-read-epoch.md)

| Milestone | Deliverable |
| --- | --- |
| V06 / V06.1 | Mandatory backend and portal functionality, reference-Mac functional acceptance, security and correctness |
| V06.2 | Mechanical technical rename and affected regression |
| V07 | Private installation, packaging and distribution candidate. [Evidence and native acceptance](docs/verification/v07-distribution.md) |
| [V08](milestones/milestone-v08-execution.md) | End-to-end architecture reconciliation and multi-project execution |
| [V09](milestones/milestone-v09-execution.md) | Closed and integrated. Installed reference-Mac acceptance remains in its exact historical scope. |
| [V09.1](milestones/milestone-v09.1-execution.md) | Provider engineering and deterministic qualification. Preserve subscription limits, strict metered limits and effect-time financial and authorization controls. |
| [V09.2](milestones/milestone-v09.2-execution.md) | Hosted deployment engineering and deterministic qualification of remote CLI, portal, infrastructure, SCM and governed delivery. |
| [V09.3](milestones/milestone-v09.3-execution.md) | Remediation, security servicing and integrated local verification. |
| [V10](milestones/milestone-v10-execution.md) | Documentation and README reconciliation, public readiness, cleanup, SBOM and CBOM |
| [V11](milestones/milestone-v11-execution.md) | Strict governance restoration and exact private release-candidate freeze |
| [V12](milestones/milestone-v12-execution.md) | Independent cybersecurity assurance, sanitized ordinary issues in the private Confluxor repository for every confirmed vulnerability, and exact-candidate remediation and verification. |
| [V12.1 - Production Qualification and Live Acceptance](milestones/milestone-v12.1-execution.md) | Actual native, provider and hosted acceptance on the exact security-assessed candidate, the Mac and Builvero production pilots, and independent participant acceptance under R-GOV-009. |
| [V13](milestones/milestone-v13-execution.md) | Public V1 release and distribution after V12.1 acceptance and exact owner authorisation. |

V08 uses versioned project and profile bindings, sealed local and
remote source, the existing scheduler, and independent protected
verification. AT01 directory delivery and AT02 dirty Git capture and
stale apply refusal passed on their exact native candidates. The
separate native six-file case passed guarded apply and replay after an
orderly Worker restart. AT03 remote draft delivery and AT06
same-repository concurrency passed at their separately tested revisions.
Managed verification covers project-bound parallel authors, a protected
.NET build and a rejected regression. AT04, AT05 and AT07–AT11 still
require joined acceptance.
[V08 status](docs/implementation/milestone-v08.md)

The [execution pack](milestones/00-index.md) maps previous internal numbers
to the active sequence. Historical receipts and suite IDs retain their original
identifiers. V08 starts from the retained [architecture audit](milestones/references/v08-read-only-audit.md)
at `61e6339b80c46d79b5d0c2368694a5868172d6ae` and revalidates the affected
paths against the closure revision.

Public roadmap versions describe capability horizons. V1 combines governed
task admission with local or remote execution next to the selected source.
V2 adds distributed and hybrid execution through scoped developer clients.
V3 retains the earlier AI change governance horizon. V4 retains AI
augmentation and continuous improvement. [Website roadmap source](web/src/pages/roadmap.astro)

The owner has obtained Daybreak access. Validate capabilities and permitted
scope before any assessment. Apply the [owner-approved V1 qualification scope](docs/audit/v1-qualification-contracts.md#binding-v1-qualification-scope) through public release. [V12 specification](milestones/milestone-v12-execution.md)

The owner adopted the Batch 1 remediation and three exact fixture changes. The joined restore passed. Batch 2 repairs the Build activity projection and adds private NTFS Git storage, service stop fencing and native CMS archive protection/recovery. Installed reporting parity, pre-login launchd, Windows preventive execution, recovery and native lifecycle acceptance remain open. [Exact evidence and native procedures](docs/verification/v06-product-batch2.md)

The overnight checkpoint recorded 1 verified, 33 implemented with verification outstanding and 5 partial. The earlier reconciliation recorded 1 verified, 27 implemented with verification outstanding and 11 partial. Windows SCM credential opens now pin verified NTFS handles. The diagnostic exception has an early owner restoration path, and the additive prepaid and joined-pilot fixtures have scoped native Mac passes. The first V06 product batch adds macOS client TLS startup, before-access revocation checks for restored identity, and workspace session invalidation. Intel macOS remains unrun, and cumulative exact-candidate acceptance remains pending. [Batch evidence](docs/verification/v06-implementation-closure.md#product-completion-batch-1) [Requirement dispositions](docs/audit/v06-requirement-dispositions.md#disposition-counts-and-integration-authority) · [Intel package](docs/verification/v06-native-platforms.md#intel-macos-one-host-execution-package)

The V05 baseline contains 227 requirements. The current matrix adds 21 and retains all 227 IDs, for 248 total. V06 preserves deployment and installation architecture and delivers preventive governance and cryptographic prerequisites. V07 delivers graphical installation, distribution and nontechnical onboarding. V09 closes local integrated verification, V09.1 and V09.2 qualify the separately authorized native and hosted systems, and V09.3 repairs and retests live defects. V10 audits the complete tree, documentation and supply chain. V11 owns independent deterministic governance and the exact private candidate freeze. V12 owns independent cybersecurity assurance before public release. [Versioned qualification contracts](docs/audit/v1-qualification-contracts.md) · [Requirement inventory](docs/audit/v1-requirements-matrix.csv) · [V06 governance qualification](docs/audit/v06-governance-event-coverage.md)

V05 covers 37 original security, accounting and recovery requirements. [Per-requirement gates](docs/audit/v05-requirement-dispositions.md)

V04.1 and V05 are integrated for private development. Their historical verification and earlier performance dispositions remain recorded. The owner withdrew controlled performance qualification and accepts applicable historical evidence for V1. [Private integration decision and release blockers](docs/verification/overnight-performance.md#v05-private-integration-decision)

V04 passed all 59 mandatory native suites on `c80903ea4e4c30c9cb37896f344d09450667bdac` and integrated into private main at `008cf2482a19a285f591667ead21a1d1c29afc4f`. Six separately gated categories remain excluded. Both ordered benchmarks passed all eight original thresholds with 100 measured workflows per arm and 60-second idle windows. V04.1 adds nine scheduling and persistence requirements before V05. [V04 acceptance](docs/verification/v04-runtime-acceptance.md) · [V04.1 scope](docs/implementation/milestone-v04-1.md)

V02.8 integrated after independent native verification of all 54 applicable suites. V03 extends engineering execution with qualified routing, context and coordination. V04–V07 follow the V03 gate, followed by multi-project execution V08, installed local V09, native Mac mini V09.1, EC2 V09.2, final remediation V09.3 and the private candidate freeze (V11) and mandatory pre-publication assurance (V12). [V03 status](docs/implementation/milestone-v03.md) · [V02.8 ledger](docs/implementation/milestone-v02-8.md)

V02 progresses the [V01 completion plan](docs/audit/v1-completion-plan.md). See [implementation and current evidence](docs/implementation/milestone-v02.md) for the verified scope and remaining live gate.


Test-integrity protection precedes the coordinated internal rebrand and README
onboarding, then Milestone P and its acceptance gates precede B–H. The local
gate, approved mechanical rebrand and onboarding are already present; do not
restart them. The approved recovery, runner correction and final local P.2
governance patches are also applied. Remote merge enforcement remains an H
gate. [Current decisions and evidence](docs/project-context.md) ·
[Historical foundation evidence](docs/verification/orchestrix-foundation.md)

| Milestone | Deliverable | Status |
| --- | --- | --- |
| A | PostgreSQL persistence, immutable migrations, scoped repositories, opt-in coordinator persistence and acceptance harness | **Accepted within test scope.** [Implementation](docs/implementation/08-milestone-a.md) · [Final evidence](docs/verification/milestone-a-final.md) |
| P | Platform and Provider Independence | **Accepted in documented P scope** · [Closure](docs/verification/milestone-p-closure.md) · [Scope](#milestone-p--platform-and-provider-independence) |
| B | Atomic budget accounting, reservations and reconciliation, durable scheduling and recovery | **Accepted within documented B scope.** [Evidence and exact approval gate](docs/verification/milestone-b.md) |
| C | Native inference providers, with commercial APIs evaluated under explicit spending controls and optional AWS and local adapters | [Loopback chat draft](docs/implementation/milestone-c.md). Verification and wider provider acceptance pending. |
| D | Context intelligence over repository and reviewed history, with optional AWS Context and MCP | [Local retrieval draft](docs/implementation/milestone-d.md). Offline acceptance pending. |
| E | Managed agents, explicitly authorised tools and verified execution containment, including Codex compatibility | [Managed tools draft](docs/implementation/milestone-e.md). Runtime and containment acceptance pending. |
| F | Intelligent provider and model routing, multi-agent execution and independent verification | [Private draft](docs/implementation/milestone-f.md). Offline acceptance and runtime integration pending. |
| G | Dashboard, management API and unattended operation | [Private draft](docs/implementation/milestone-g.md). Synthetic queue checks only. Lifecycle and credential acceptance pending. |
| H | Hardening, benchmarking and operator-approved public release | [Private draft](docs/implementation/milestone-h.md). Verification, activation and release held. |
| I | Integrated observability platform for cost, quality, drift and operations | Private draft · execution evidence and backend selection pending |

## Private V1 progression

The personal pilot can retain a read-only profile during its scoped Build transition. Live readiness for the exact installed successor remains a qualification gate.

The owner has authorized autonomous completion and private integration through V1.
Use the [active profile](docs/development/private-v1.md); no routine milestone
approval checkpoint is required. T05 acceptance precedes T06, then T07 rehearsal
and T08. After T08 integration, stop with the consolidated V1 readiness report.
The current operator directive defers strict-governance restoration and CI activation;
both still require independent verification before any later public release.

## Team platform delivery

The supplied integration handoff establishes accepted C–I at `f0a6aca`.
The operator handoff records CORE accepted at `b9d1505` within its scoped
integration evidence. See the [canonical context](docs/project-context.md#t01-draft-checkpoint).
T01 integrated workspace membership and revocation within the operator's
recorded scope. [Canonical context](docs/project-context.md#t02-draft-checkpoint)

DOCS drafts the design reconciliation and RULES carries the separate operating
rules update.
The acceptance records for A, P and B retain their existing scope.

| Stage | Planned result and gate |
| --- | --- |
| CORE | Reuse integrated contracts and close gaps in durable clarification, verified ownership, shared authentication and restart-safe resumption. Accept independently of optional clients. |
| T01 | Integrated workspace membership, revocation and scoped identity. Live tenant acceptance remains open. |
| T02 | [Draft work sources and backlog](docs/implementation/milestone-t02.md). Offline integration and live pilot acceptance pending. |
| T03 | [Requester allowances, B settlement and scoped reporting](docs/implementation/milestone-t03.md) integrated at `ab6ee87e5893bc4038c0060674118575c4e0a496`. |
| T04 | [Integrated workflow](docs/implementation/milestone-t04.md), with recorded Release workflow, both-lineage queued recovery and macOS containment evidence. Linux/internal-step recovery and paid inference remain gated. |
| T05–T06 | T05 [local acceptance](docs/verification/t05-acceptance.md) covers offline/API/Git and disposable PostgreSQL; integrated at `70c5eff`; hosted publication remains unverified. T06 optional portal and engineer CLI passed [local API/client acceptance](docs/verification/t06-clients.md); integrated privately at `584354a`. |
| T07 | Scoped offline pilot package and isolated recovery rehearsal verified. Target-specific production composition, identity, funding, containment, encrypted recovery and authorised live evidence remain deployment-readiness gates. [Evidence](docs/verification/t07-pilot.md). |
| T08 | Optional rebuildable reports, reviewed outcomes, scoped clients, deterministic coaching and aggregate-only adapter contracts implemented. Scoped integrated offline acceptance passed and integrated privately at `f5a9bd9`; live reporting/vendor/deployment gates remain open. [Evidence](docs/verification/t08-outcomes.md). |

T08 distinguishes eligible human adoption from reviewed task outcomes and
reports coverage and cohort maturity alongside rates. All illustrated data
are synthetic; implemented reporting has the scoped acceptance and limitations above. Later outcome
connectors and organisational rollups have separate acceptance gates.
[Canonical specification](docs/team-platform/spec.md) ·
[Reporting PNG](docs/team-platform/assets/quality-reporting.png) ·
[Mermaid](docs/team-platform/assets/quality-reporting.md) ·
[Synthetic chart examples](docs/team-platform/assets/quality-dashboards.png)

## Milestone P – Platform and Provider Independence

Milestone P implements explicit deployment configuration and demonstrates two
execution mechanisms through the shared coordinator. P.2 adds a fresh PostgreSQL
lineage and mounted credentials. Local secured database and ARM64/x64 container
acceptance is retained; both test-purpose .NET Keychain reads passed. Exact protected
admission is reconciled. Six native hosted targets passed on the published candidate.
[Closure and exact SHA evidence](docs/verification/milestone-p-closure.md).

### Milestone P acceptance criteria

| Area | Accepted evidence and retained boundary |
| --- | --- |
| Core and provider independence | Fresh hosted Core dependency check; native tool-free and delegated fixtures; recorded retrospective audit. Production native adapters remain C work. |
| Typed configuration and policy | Six native OS/architecture suites and profile probes passed with mandatory denials and no inference. |
| Credentials and PostgreSQL | Local default/custom identities, TLS/SCRAM, isolation, rollback/reconciliation, Linux mounted secrets and both interactive test-purpose .NET Keychain reads accepted. External deployment and unattended access keep separate gates. |
| Native and container deployment | Native macOS/Linux/Windows ARM64/x64 portable suites passed; Linux ARM64/x64 containers separately verified, with container x64 emulated. Unattended services remain G work. |
| Test extensibility and CI | 656 hosted passes, zero failures, 12 documented platform skips; raw historical integrity exit 1 preserved alongside local exact reconciliation exit 0. Remote App activation failed before evaluation and remains the existing H enforcement gate. |

C has a private draft for loopback chat. E drafts snapshot-based managed operations. Additional tools and delegated containment require evidence. [Provider architecture](docs/architecture/providers.md) · [Platform architecture](docs/architecture/platform-portability.md)

### Retrospective foundation and Milestone A audit

The [recorded audit](docs/implementation/milestone-p.md#retrospective-audit)
classifies Core contracts, provider adapters, credentials, database identities,
operator tools, tests, configuration and deployment assumptions. It removed
mandatory agent fields from native inference and centralised the legacy
identity map while preserving legitimate adapter behaviour and immutable SQL.
The closure maps each required criterion to local and hosted evidence; a static
dependency check or synthetic native transport alone would not establish them.

## Historical foundation

The initial implementation established the Apple Silicon development environment, ChatGPT authentication, Codex discovery and a direct agent adapter. The provider-independent foundation added execution modes, capability contracts, registry, static policy, budget preflight and a coordinator for one explicitly selected provider. These foundations support later milestones. They do not establish native inference, durable scheduling or successful policy-bound Codex execution. [Implementation history](docs/implementation/) · [Phase 7 checkpoint](docs/verification/phase-07-final.md) · [Codex evidence](docs/verification/phase-06-discovery.md)

## Accepted scope and remaining gates

Milestone A records 392 offline tests across nine solution projects, 48 live operational security assertions and 11 live persistence groups. No required checks failed or were skipped. The test database has migrations 1 and 2. Production remains unmigrated. Interactive native Keychain retrieval passed. Clean-install provisioning, unattended Keychain retrieval and same-user process isolation remain open. [Final acceptance](docs/verification/milestone-a-final.md)

B has accepted atomic reservation and reconciliation with local database and native hosted evidence. Monetary dispatch remains disabled. Coordinated Codex dispatch remains gated on confirmed preventive controls. Routing must treat policy compatibility as mandatory and use trusted evidence for provider and model selection. Repository context and reviewed execution evidence come first. Transfers to external context services require authorisation.

The project uses the source-available Confluxor Public License 1.1 for rights lawfully designated under it; valid earlier grants and third-party licences are preserved. The source repository is now public; official product release still requires explicit operator approval and all applicable acceptance gates. [Licence](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md) · [Architecture and decisions](docs/architecture/overview.md) · [Security guidance](SECURITY.md)

## Implementation roadmap diagram

The diagram is a historical foundation-planning snapshot, not the status of current implementation. Later integrated work and acceptance are recorded in the milestone sequence, project context and current status. Completed foundation work is not reset.

```mermaid
flowchart TB
    A["A · Persistence<br/>Accepted within test scope"] --> INTEGRITY["Test integrity · local gate present"]
    INTEGRITY --> BRAND["Approved internal rebrand and README onboarding · present"]
    BRAND --> PORT["P · Platform and Provider Independence<br/>Accepted · published closure tip hosted verified"]
    PORT --> B["B · Atomic budget and scheduling<br/>Accepted · local database and six native targets"]
    B --> C["C · Native inference adapters<br/>Loopback chat draft · verification pending"]
    C --> D["D · Local context draft<br/>Verification pending"]
    D --> E["E · Managed tools and containment"]
    E --> F["F · Routing and multi-agent execution"]
    F --> G["G · Management and unattended operation"]
    G --> H["H · Hardening, benchmarks and release"]
    H --> OBS["I · Integrated observability platform"]
    OBS --> CORE["CORE · Shared clarification and identity"]
    CORE --> TEAM["T01–T07 · Team workflow and pilot"]
    TEAM --> REPORT["T08 · Optional adoption and outcome reporting"]
    classDef live fill:#e8f5ed,stroke:#328359,color:#173923
    classDef planned fill:#fff4dc,stroke:#a36920,color:#402a0d
    classDef partial fill:#eaf2ff,stroke:#3563a1,color:#14263f
    class A live
    class PORT live
    class B live
    class INTEGRITY,BRAND partial
    class C,D partial
    class E,F,G partial
    class H,OBS,CORE,TEAM,REPORT planned
```

## Milestones B–H delivery boundaries

The existing ADRs and detailed implementation contracts remain authoritative.
These deliverables extend them without replacing the typed profile,
execution, persistence or database-lineage designs.

| Milestone | Required deliverables and acceptance direction |
| --- | --- |
| B | Atomic budget and resource reservations, actual-use reconciliation, durable queues, leases, eligibility, deferral and crash recovery. Verify concurrent limits, idempotent settlement and uncertain dispatch recovery before enabling monetary execution. Keep subscription quota, usage credits and currency distinct. |
| C | Capability-dependent inference adapters for OpenAI, Anthropic, Gemini, Bedrock, Ergo, Azure, Vertex, Ollama, llama.cpp, vLLM and OpenAI-compatible endpoints. Verify each selected integration's authentication, model/capability contract, cancellation, redaction and accounting with synthetic tests and separately authorised live acceptance. No universal subscription or billing assumption. |
| D | Repository and reviewed-history retrieval first; provenance, freshness, permissions, ranking, context budgets and verified knowledge promotion. Evaluate quality and resource effects against equivalent tasks. AWS Context and MCP remain optional and external transfer requires authorisation. |
| E | Managed agent tools and delegated-runtime containment; verify filesystem, process, network, disclosure and external-effect limits across direct and indirect tool paths. Unsupported controls fail closed, including Codex's current gaps. |
| F | Evidence-driven routing, specialised multi-agent execution, independent deterministic verification, review and escalation. Compare eligible routes on versioned representative tasks; preserve rationale, uncertainty and human intervention evidence. No automatic paid fallback. |
| G | Basic operational dashboard, management API, task submission/status and unattended lifecycle. Verify authentication, shutdown, restart, health and the selected service credential backend. This is distinct from I's integrated cost, quality and drift platform. |
| H | Security hardening, representative benchmarks, release artifacts and licensing, recovery procedures, the remote governance gate and cryptographic readiness criteria below. Public release and visibility changes require explicit operator approval. |

## Milestone I – Observability platform

**Private, unverified candidate.** The draft adds opt-in local task observations,
a typed evidence journal, and accounting, quality, drift and alert evaluation.
The criteria below remain open. G retains its basic UI and queue-check scope.
H retains its release and security obligations. Backend and instrument acceptance
remain pending. [I implementation](docs/implementation/milestone-i.md) ·
[Draft receipt](docs/verification/milestone-i.md) · [ADR 0024](docs/adr/0024-observability-instruments.md)

| Deliverable | Measurable acceptance evidence required |
| --- | --- |
| Correlation and drill-down | Correlate job/task, invocation/attempt, provider, model and reported version across metrics, logs and traces. Every synthetic event with a known identity resolves from dashboard to the correct job and evidence; missing versions remain explicitly unknown. |
| Cost and capacity | Display estimates, reservations, actual charges, reconciliation differences, budgets, quota consumption, retries and cost per accepted task with explicit currencies, units, periods and denominators. Inject exact known charges, duplicates, late observations and unknown values; verify no double counting, exact reconciliation and visible unresolved accounting. Never infer currency from subscription percentages or credits. |
| Quality | Version quality gates and review policies; partition acceptance, success/failure, regressions and human intervention by task class and provider/model version. Inject known successes, gate failures and review reversals and verify all numerators, denominators and drill-down results. Provider success remains separate from accepted work. |
| Drift | Use versioned fixed evaluation baselines, recorded datasets/task mix and sample sizes. Define thresholds and minimum samples before evaluation; report insufficient data. Inject a known regression and intentional drift, verify detection, and exercise false-positive triage, investigation and authorised rollback procedures. Baseline changes require review and preserve prior comparisons. |
| Operations and alerts | Track latency distributions, queue depth/age, retries, CPU/memory/storage, service health and telemetry loss. Configure thresholds, evaluation windows and delivery targets. Inject faults and verify alert delivery, deduplication, recovery and acknowledgement against recorded expected outcomes and delivery deadlines. |
| Evidence protection | Redact at ingestion and export; enforce scoped access and configurable retention with durable, queryable historical evidence. Synthetic secret markers must be absent from telemetry, dashboards and alerts; verify denied access, expiry and approved evidence retrieval. Do not upload repository content or traces automatically. |
| Deployment and resource impact | Measure idle and representative-load CPU, memory, disk growth, ingestion/query latency and retention/storage cost on the reference Mac mini. Record workload, versions and before/after overhead; compare against explicit deployment budgets and document tuning and tradeoffs. Verify supported target deployments separately. |

All thresholds, sample minima, delivery deadlines, retention periods and resource
budgets must be explicitly set and recorded before their acceptance runs; values
are unresolved, not invented defaults. Use synthetic/injected known events for
deterministic checks. Live integrations and external spend retain their existing
authorisation boundaries. See [planned architecture](docs/architecture/diagrams.md#planned-end-state)
and [durable context](docs/project-context.md).

## Mandatory public release governance gate

V11 verifies strict local governance and freezes the exact private candidate. The fixed GitHub Free plan requires the controlled V13 visibility window for actual branch and environment enforcement. Both branch rulesets, the four publisher-bound checks, PR-only protection and the main-only trusted-integrity environment remain mandatory. Distribution and release closure stay held until independent V13-G01 verification passes.

During private development, deterministic local verification and
explicit operator approval remain mandatory. Local verification
must not be represented as equivalent to remote merge enforcement.

Public release is not complete until:

- [ ] The operator explicitly authorises public visibility.
- [ ] During the separately authorized V13 visibility window, both repository rulesets, PR protection and the main-only trusted-integrity environment are activated and independently verified before distribution.
- [ ] Direct implementation-agent pushes to main are prohibited.
- [ ] Trusted integrity and regression checks are mandatory.
- [ ] Required check publishers are independently verified.
- [ ] Agent and operator approval identities are separated.
- [ ] Exact-change human approval is verified end to end.
- [ ] Approval withdrawal and stale approval handling are verified.
- [ ] Unauthorised protected test changes demonstrably cannot merge.
- [ ] Legitimate additive tests can be introduced without weakening
      existing behavioural contracts.
- [ ] Governance self-modification and bypass attempts are tested.
- [ ] Third-party licensing and security audits are complete.
- [ ] V11 freezes the approved private candidate and distribution identities.
- [ ] V12 assurance covers the entire exact release candidate. All Critical and High findings and all foundational governance violations are resolved, and Medium and Low dispositions are independently reviewed.
- [ ] Requalify the [personal Mac managed engineering path](docs/deployment/personal-managed-engineering.md) against the existing V12.1 Mac pilot requirements.
- [ ] V12.1 accepts every applicable transferred live gate and both actual production pilots on the exact assessed candidate. Authenticate and integrate [V1-009](https://github.com/Confluxor/confluxor/issues/38), and requalify affected security, installed and release artifacts before V13.
- [ ] Both custody exceptions are resolved and remediation has independently re-qualified affected evidence.
- [ ] The owner authorises public release of the exact V12-accepted candidate.

These are mandatory Milestone H acceptance criteria.

## Cryptographic agility and post-quantum readiness

Cryptographic agility is a permanent architectural requirement.
Implementation must use maintained standards-compliant libraries
rather than custom cryptographic algorithms.

### Requirements by milestone

- [x] **Milestone B:** Preserve algorithm-independent and versioned
  persistent security formats where applicable.
- [ ] **Milestone C:** Assess provider transport cryptographic
  capabilities and limitations.
- [ ] **Milestone D:** Classify sensitive context and its required
  confidentiality lifetime.
- [ ] **Milestone E:** Establish cryptographic policy, capability
  discovery and downgrade prevention where applicable.
- [ ] **Milestone F:** Support upgradeable authentication and
  secure communication between distributed agents.
- [ ] **Milestone G:** Support upgradeable API transport security,
  authentication and signing mechanisms.
- [ ] **Milestone H:** Complete the cryptographic inventory,
  post-quantum readiness assessment and migration strategy.

### Milestone H acceptance criteria

- [ ] Produce a Cryptographic Bill of Materials (CBOM).
- [ ] Identify RSA, elliptic-curve and other quantum-vulnerable
  public-key cryptographic dependencies.
- [ ] Assess harvest-now, decrypt-later exposure.
- [ ] Assess ML-KEM, ML-DSA and SLH-DSA support.
- [ ] Assess standardised hybrid post-quantum TLS support.
- [ ] Verify platform and cryptographic backend capabilities.
- [ ] Verify mandatory cryptographic policy enforcement.
- [ ] Verify resistance to unauthorised algorithm downgrades.
- [ ] Document key rotation and cryptographic migration procedures.
- [ ] Document external provider and infrastructure limitations.
- [ ] Publish accurate cryptographic support and compatibility claims.

Post-quantum readiness must not introduce mandatory platform-specific
dependencies or prevent operation in compatible classical environments
unless explicitly required by deployment security policy.

See [architectural decision](docs/adr/0020-cryptographic-agility-and-post-quantum-readiness.md).


## Post-V1 backlog

Reconsider these items when intended users demonstrate a need: broader configuration editing across installations, additional provider-account or billing integrations, browser management of telemetry destinations and sampling, and finer per-workspace retention, alerts or delegated policy customization. Any future provider integration must retain signed enrollment, credential custody, spending controls and current effect-time authority. V1 uses typed configuration, deployment-owned defaults and its agreed provider and platform routes. [V1 inclusion policy](docs/operating-rules.md#v1-feature-scope-and-engineering-cost)

The private V1 pilot tracks provider response compatibility separately from
offline workflow acceptance. An unresolved qualification retains its original
reservation until attributable reconciliation.

The personal pilot can now verify a complete authenticated stream when its
pinned subscription transport returns no declared media type. Live provider
qualification still requires independent readback.

Production-mode synthetic provider acceptance is deferred. A disposable replica
with its own installation identity cannot complete a personal credential and
catalogue renewal against the loopback provider fixture: `provider-login`
opens only the fixed authorization origin in a browser, and the management
Worker renews the catalogue through the default transport. A provider seam for
designated acceptance replicas was prototyped for Issue #50 and then withdrawn
from the candidate. Reconsider it as its own work item, with refusal tests,
before claiming full joined replica acceptance of a personal pilot.
# Issue #50 isolated pilot delivery checkpoint

The current private candidate addresses the mixed-history reviewer occupancy
guard found during installed qualification. Pilot readiness remains open until
the exact corrected runtime is approved and a live Host–Worker–Sender
qualification succeeds. Independent review, engine verification, commit
creation and native draft publication follow in that order.
The next pilot readiness gate is a fresh exact runtime installation followed
by the supported closed sender rebind and one bounded qualification. The
no-effect deferred qualification record is retained for audit.
