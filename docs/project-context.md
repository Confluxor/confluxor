# Confluxor project context

> **Current status (27 December 2026).** [Confluxor/confluxor](https://github.com/Confluxor/confluxor) is now public pre-release source. Both `main` and `dev` are integration branches; they were identical at the audited baseline. The private-only branch/CI and repository-visibility descriptions below are historical. [Current status and evidence](current-status.md) reconciles the new repository identity, issue/PR state, licence, governance transition and outstanding release gates. PR #60 is merged and issue #50 closed; issue #56 remains open. The old private profile remains in tracked configuration and must not be mistaken for effective public governance. No current hosted Team pilot or full V1 release is claimed.

Historical integration checkpoint: Issue #50 is delivered (25 December 2026). Run 2f86c2e6 (replacement M) produced draft
PR #60 at `5afb7e93` after eight subscription calls, zero review errors, contained
verification and the owner's exact interactive approval. The owner merged it. Private
`main` now consolidates the Issue #50 runtime work, PR #60 and its follow-ups, and is the
only development branch. Superseded branches, stashes and unreachable commits are kept in
a verified private bundle outside the repository. The pilot is stopped with publication
disabled. The original uncertain review stays frozen, and its F1 correction remains a
public-release obligation. Open items:

- three deferred CLI warnings: recovery hints for a blocked session export, recovery hints
  for a malformed command without a workspace, and repeated help markers;
- `candidate approve` works only inside the CLI's interactive shell, and the local service
  accepts one sign-in at a time;
- the CI change of PR #60's follow-ups (`5db5a301`), which builds the CLI before the help
  tests: the strict baseline pins the earlier workflow, so it needs separate approval;
- the V1 pre-release gate: strict profile, remote enforcement and independent verification.

The paragraphs below are the history that led here.

Replacement F (run 8c5a8283, 23 December 2026) completed its author (dispatch
afd70ab9, 28,804 output tokens). Its review request then measured 267,697 B,
over the 262,144 B input limit. The review was never sent, and the run blocked
at Review with a misleading `ExecutionDeadlineExceeded`. The owner approved three
general corrections and an in-place recovery of F, with no cancellation, no new
run and no larger input limit:

- C1: compact JSON stage requests. On F's real output the review request is
  241,214 B, the revision 246,340–250,893 B and the final review 241,226 B,
  including the operator evidence. The sender permit is compact too: with the
  default encoder, F's review permit exceeded its 270,336-byte bound and the
  installed F-artifact rehearsal recorded an uncertain review dispatch.
- C2: `InputLimitExceeded` (reason 23, migration 1058) for a measured excess.
- C3: a review renewal that carries the completed author and optional bounded
  operator evidence.
- Renewal window: the fixed 12-minute cap became the 60-minute lease maximum.
  Every pilot stage needs 900 s of grant left at dispatch, so the cap made a
  pilot renewal impossible.
- Rebind guard: a run Blocked at Review after a settled author, waiting for its
  carried-author renewal, is inert history for a sender rebind. Before this, the
  guard refused the credential rotation that F's recovery needs, on the real
  pilot history (validate, 22:59Z on 2026-12-23).
- Live recovery (2026-12-24, 04:30Z): the review ran and requested revision. The
  revision was cancelled after 263.8 s by a qualification-refresh race: an
  atomic catalogue renewal looked like lost authority to the in-flight poll. It
  stays ReconciliationRequired with its 45,056-token hold. The race is corrected
  in the working tree (see Phase 1A verification). F itself cannot resume: its
  sealed policy allows one attempt per stage, and the revision stage window has
  closed. The race correction is commit `ece20176`.
- Option B (owner decision, 2026-12-24 07:55Z): a general recovery for a stage
  that was sent but never resolved. An explicit `renew-admitted-stage` names the
  unresolved dispatch and carries the accepted author and review. One explicitly
  authorized `uncertain=true` successor then retries the revision with identical
  inputs. The original attempt keeps its uncertain outcome and its 45,056-token
  assumed-ceiling hold, and late results are fenced. F needs two more
  subscription calls (revision retry and final review). These stay within the
  four approved recovery calls. The 448,247 ceiling leaves 104,807 free per
  output account, which covers the 2 × 45,056 needed, so no capacity increase is
  required. Implemented and verified offline: see Phase 1A, "Recovery of a sent,
  unresolved stage".

- F then ended `ReviewRejected` (2026-12-24 13:04Z): its second review found
  genuine defects and its policy allowed one revision round. The owner lifted the
  numeric limits for the isolated pilot and authorized as many rounds as needed.
  Configurable rounds (0–8, migration 59/1059), renewal of an unregistered stage
  and two rebind guard histories are implemented in the working tree. Status: see
  Phase 1A, "Configurable revision rounds".
- Offline replays of two earlier Confluxor candidates (runs E and F) failed the
  contained checks. Such a failure ended a run without the author seeing it. Failed
  checks now use a sealed revision round (migration 60/1060). Status: see Phase 1A,
  "Failed checks as a revision round".

Recovery needs capacity only for the three remaining stages (3 × 45,056 tokens
against 151,420 free under the 448,247 ceiling). Two limits remain under the
262,144 B bound, and each would block before any send:

- a final review after a revision more than 22% larger than F's author output
  (over 121,244 B);
- a revision after a maximum-length review written mostly in quotation marks or
  reverse solidi.

Pilot installation follows Gemini's independent GO on the exact candidate.

Replacement D (23 December 2026) sealed run 5633945e with a 900 s author window.
PostgreSQL then refused the author before transmission: migration 1056 still
limited the database sender authorization to 300 s. The sender attested the
attempt as not sent, so it used nothing. The run then stayed in `Authoring` with
a pending review, because an unsent stage without an approved recovery waited
indefinitely. Forward migration 1057 raises the database bound to the 900 s
technical transport bound. A stage that can no longer be recovered now blocks
with its deadline reason. An audit of every execution-time constraint found no
other limit on the pilot's pump-driven 900 s author; the preconditions are
listed in [troubleshooting](troubleshooting.md#long-personal-build-stages-execution-time-preconditions).
Two installed journeys cover a 330 s author through the restricted sender role
and the unsent-author block. Replacement E (owner-approved, conditional on
Gemini's GO) cancels 5633945e, applies 1057 and runs within four Build calls.

The C6 activation stopped before any live step. The pilot's access token had
expired, a closed start refused at the sender check, and the rotation's sender
rebind refused while the never-sent review was uncertain. The C7 candidate
lets a fully closed Host recover locally with an expired grant, while every
send path stays strict. The rebind guard now accepts a successor whose only
review attempt is an exact, zero-use attested non-send. Component checks and an
ordered replay on a copy of the stopped pilot database passed offline. Full
joined acceptance on a replica was not performed; production-mode synthetic
provider support is deferred. One staged procedure, validated read-only
against the pilot, carries activation; it needs approval and must finish
before the sender listener certificate expires (2026-12-25 01:49 UTC). See
[C7 evidence](verification/build-lifecycle-phase1a.md#c7-expired-credential-recovery-and-rebind).

The C7 activation (2026-12-22) completed S1-S3 on the pilot: a verified backup,
runtime staging and migration 1056. Its closed recovery start then refused at
`personal-execution-provisioning` before any effect, and the ledger was
unchanged. The pilot's provisioning baseline (5120 output tokens) relies on
its pinned v2 output policy, which required a current qualification. C7c lets
only a closed local-recovery process of the current credential epoch keep
that policy. The C7c procedure resumes from the verified C7 checkpoint and
checks Docker before every Host start. See
[C7c evidence](verification/build-lifecycle-phase1a.md#c7c-closed-start-provisioning-and-resume).

The fourth Issue #50 pilot activation committed the successor review, but the
native sender refused it locally: the run was admitted on the exact route and
the review dispatch carried a stale stable route. The private candidate
corrects the stamping and labels local refusals. A sender-attested non-send no
longer counts as an attempt or blocks renewal, and one approved recovery
retries the same review under the renewed checkpoint. A replay on a disposable
copy of the post-activation pilot database passed with the pilot's own
scheduling plans. The installed native-sender journey covers the full path;
see [Phase 1A](verification/build-lifecycle-phase1a.md#attested-non-send-recovery).
That journey also found two general defects, both corrected. An administrator
reconciliation returned 409 after it had already settled. A continuation whose
client had left recorded a permanent integrity fault on the adopted author.
The original uncertain review stays frozen. The pilot is stopped, and
activation, the extra review request and publication each need approval.

Claude owns Issue #50 delivery from 21 December 2026, at 61794d87 on
`codex/issue-50-budget-local`. Exact Host methods replayed on a byte-identical
clone of the stopped pilot database reproduce the aa0839d7 rebind refusal and
accept 61794d87's rebind and authority enable. The remaining journey exposed a
continuation client-abort defect, now corrected with slow-review installed
coverage. It also exposed three procedure defects: renewal continuity, the
missing credential refresh, and the catalogue-bound launch window. See
[Phase 1A](verification/build-lifecycle-phase1a.md#long-running-review-continuation).
The pilot remains stopped and closed; activation needs exact approval.

The admitted Issue #50 successor reached an expired personal subscription
grant and undispatched review deadline after its author artifact was adopted.
The private candidate now carries an append-only, administrator-authorized
review renewal: it binds the original admitted grant revision, preserves the
run and source seal, refreshes only compatible review authority and resets the
review and run deadline origin. Migration 55/1055 adds the checkpoint kind
without changing prior migration bytes. Disposable PostgreSQL verification
passed on both lineages with historical reservations unchanged. The personal
grant rotation and deadline recovery passed the joined installed Host journey
through a synthetic native draft. No new runtime has been activated.

The installed synthetic Host regression now exercises the joined Issue #50
continuation: typed successor registration, closed-dispatch admission and
verified author adoption, distinct review, Docker verification, commit and
native draft. The original review stays uncertain with unknown usage and
output-token holds. See [Phase 1A](verification/build-lifecycle-phase1a.md#legacy-author-adoption).
This is offline evidence; the stopped pilot has not received the new runtime.
The prior catalogue read is spent. Exact runtime approval and a fresh scoped
catalogue read remain necessary before pilot activation. B1 and B2 are not
current pilot blockers. The F1 correction remains a public-release obligation;
no original-review reconciliation is permitted before successor review settles.


Issue #50 installed pilot evidence: the sealed source and completed author
match independent copies; migration 1051 advanced through 1054 with all prior
job, reservation and intent fields preserved. The renewed enrollment is active.
The pilot is stopped and its sender remains disabled because the old Host
mixed-history rebind rejects the original uncertain reviewer after author
settlement. The focused guard correction passed read-only on the installed
history but has not been activated. No new inference occurred.


The owner approved the reduced V1 Build lifecycle, with the independent review
controlling the final scope. Repository-only engineering keeps existing live
interruptions and accounting immutable. See the [Phase 0 contract](verification/build-lifecycle-phase0.md)
for the migration and verification boundaries.

[Phase 1A](verification/build-lifecycle-phase1a.md) records offline evidence
for policy-bound intake, stage identity, settlement and output replay. The
isolated pilot remains stopped with its original recovery evidence in custody.

The current private worktree adds forward migrations 54/1054 and a general
legacy-author adoption path for a new typed successor. It links the retained
author artifact and uncertain original review without rewriting the prior
run or releasing its reservations. SQL-only portable migration and native
migration application and focused review-only registration and lease on both
lineages passed. Exact installed-pilot qualification is pending. Documentation
coverage for this increment includes README, roadmap, changelog, architecture
overview, ADR 0035, Phase 1A, test inventory, troubleshooting and this context.

Forward migration 1053 extends the existing PostgreSQL sender function to
check typed dispatch metadata and the current task head. The matching legacy
migration is 53. Both retain the original 52/1052 migration bytes and require
the same restricted sender role.

The private Mac integration branch supports qualified Local, Subscription
and MeteredMonetary routes for imported Build. The funded route uses the
existing dedicated sender contracts. Metered admission commits the combined
upper bound for all four possible calls before the author can dispatch. Its author and reviewer bind separate dispatches
to the sealed source, model, request and scheduler reservation. The focused
stage contract runs offline with
`python3 -I -B tests/independent/v08/test_qualified_imported_stage.py -v`.
The disposable Mac runtime also verifies GitHub intake, pinned Git capture,
recovery after author settlement, both review rounds, the Docker check, and
byte-identical export through the durable disclosure fence. Installed
management HTTPS and real-provider acceptance remain open under V12.1.
Run the two funded regressions through
`tests/independent/v08/test_qualified_imported_funding.py` on the same disposable
Docker database and GitHub fixture. They use synthetic dedicated senders,
and the metered case exercises reentry after an independently signed fixture
debit becomes available.
Run the Issue #50 successor-safety regression through
`tests/independent/v08/test_imported_build_successor_safety.py` on the same fixture.
Four concurrent successors admit exactly one, before launch and again after a
restart. Duplicates are refused with `TaskExecutionConflict` and roll back. Superseded
runs stay fenced, and their reservations survive restart and stage-grant expiry.

> **Current V1 sequencing.** V09 stays closed. V09.1 provider engineering, V09.2 hosted deployment engineering and V09.3 servicing and integrated local verification are accepted and integrated. V10 prepares documentation and supply-chain evidence, V11 restores strict governance and freezes the exact candidate, and V12 independently assesses it. Actual external provider, deployed credential, hosted, publication and final target acceptance formerly described here are mandatory in [V12.1](../milestones/milestone-v12.1-execution.md) before V13 release. The [transfer matrix](audit/v12.1-acceptance-transfers.csv) preserves original predicates and evidence scopes. The earlier workstream names and receipt scopes below remain traceable.

## Current status · 15 December 2026

The personal remote engineering profile supports a separate task and revision
pin for imported Builds. Enrollment and intent authorization retain separate
policy checks. The private pilot still requires installed workflow proof.

V09 local acceptance is closed at `3c3a4f367ce426e0d1c22ced21dfa5b4b3dee8f1` (tree `7e79d2635660e585d4fc7320b49e9f2ada548b4e`). The owner accepted all applicable V09 local obligations at this exact integrated candidate. The retained engineering scopes subsequently integrated at:

| Milestone | Integrated commit | Accepted engineering scope |
| --- | --- | --- |
| V09.1 | `486499dae411044ee095f638d83c3d48ae744074` | Provider implementation and deterministic qualification. |
| V09.2 | `7e5388c603ed528db17d378bfb3e91b24272692a` | Hosted deployment implementation and deterministic qualification. |
| V09.3 | `4e26a39930c04a6215cc93c8562ba1a0e8cb132b` | Servicing, remediation and integrated local verification. |

Final deployed credential custody, actual provider and hosted acceptance,
financial reconciliation, real publication and joined requalification remain
pending under [V12.1 - Production Qualification and Live Acceptance](../milestones/milestone-v12.1-execution.md). The former V12.2 production pilots are tracked there as PILOT-MAC and PILOT-BUILVERO. V1-009 remains on [issue #38](https://github.com/Confluxor/confluxor/issues/38) and [PR #39](https://github.com/Confluxor/confluxor/pull/39).

V10 documentation and supply-chain engineering are accepted on private main at
`31dfb88bc06a959c421e9e114a013ea92cf0e133`. The owner approved the intended
historical attribution disposition. Public visibility requires separate authority.
V11 owns strict local governance and the exact private freeze. V12 owns
independent security assurance and V12.1 governs actual deployment. GitHub Free
is fixed. V13 separately governs controlled visibility, effective remote
enforcement and distribution. See the [milestone index](../milestones/00-index.md)
and [remote governance crosswalk](audit/v13-governance-transfer.csv).

The sections following this status summary preserve historical implementation notes. Their revision-specific outcomes remain valid for the revisions named there; older open/closed labels are not current milestone status. The original V09 per-requirement table in the acceptance register is a historical checkpoint snapshot superseded by owner closure at the exact candidate above. Use the transfer matrix above for the pending V12.1 gates and their original milestone scope.

Authenticated V11 and V12 assurance is accepted for the existing V12 source at `1038d6f9dffe1dba65fc5d70db7f983656dc6b97`. The [V11 readiness record](implementation/milestone-v11-preparation.md) is historical. Actual remote enforcement remains pending V13-G01.

The V6 Mac pilot introduces an installation-bound sender identity and
per-route user launch jobs for the personal profile. Registered model
visibility can be checked with the app's existing OAuth grant. The
provider's documented app settings and Responses interface do not
establish per-call credit bounds or request-level credit settlement.
Live readiness and complete installed rehearsal remain open.

V6.1 binds distinct metered author and included-only subscription reviewer
routes to the exact imported Build and its revisions. The assigned stage
qualification now survives scheduler persistence, restart and reviewed
export. The private Qwen request envelope and live provider funding
contracts remain separate gates.

The private Qwen envelope uses the complete serialized Converse body plus
independently approved framing. The native receiver restricts it to
personal installation custody and the committed sender path. The
existing 30-second deadline remains at all execution boundaries. Live
qualification still needs provider framing, billing and actual role
session evidence.

The Issue #50 runtime prerequisite adds explicit imported Build successors and durable task ownership. The [V08 operating procedure](implementation/milestone-v08.md#imported-build-successors) describes the authorization and accounting boundary. Exact-candidate verification and pending protected corrections remain in the private milestone checkpoint.

The isolated Issue #50 pilot renewed its existing subscription, verified both
management readbacks and passed the source-free S7 qualification. Confluxor
sealed one imported successor and used one author permit. The macOS ingress
terminated the longer connection before a verified result reached the Worker.
Native records retain this dispatch in reconciliation with its full output
holds. The ingress runtime change follows the already qualified execution
window and keeps the legacy default. The stopped pilot preserves the original
runtime and its evidence while the ingress correction is verified offline.

The named Mac Host rebind accepts canonical lowercase author recovery permit
digests. Offline native checks exercised signed receiver selection, the cold
rebind and restart on a disposable profile. The valid permit passed, a malformed
permit was refused, and both runs retained all 35 reservations. The isolated
pilot's installed qualification remains separate.

## Historical implementation and verification notes

### Earlier status notes (historical checkpoint)

The V09 personal engineering follow-up requires an explicitly pinned member
allowance and compute plan before native admission or dispatch. The product
uses the existing scheduler and PostgreSQL ledger. Follow the
[V09 setup and evidence record](implementation/milestone-v09.md) for the
deterministic TLS rehearsal. V09 and the two preserved installed attempts
remain open at their recorded scopes.

The owner adopted [ADR 0049](adr/0049-local-first-personal-identity-and-on-demand-privilege-elevation.md) as the binding V09 target. Ordinary personal use derives identity from the existing OS account without interactive Confluxor authentication. The installed personal CLI and portal must use protected local sessions and the shared engineering pipeline. The previous prompt-based and diagnostic-only defaults are superseded prospectively. V07 and V08 remain closed in their accepted scopes. Initial V09 artifact preparation is accepted for the original baseline only. The corrective candidate implements the protected account-backed path and scoped personal engineering composition. Focused tests and installed evidence retain independent status. [V09 implementation](implementation/milestone-v09.md)

V06, V06.1 and V06.2 are formally accepted. The owner confirms that V07 is
accepted, integrated and closed. Main at
`d92fba253d40f572b744f7c01939f014d105e733` contains the accepted
provider-free native installation and lifecycle implementation. Its retained
receipts identify the tested runtime and artifacts.
[V07 owner-native evidence](verification/v07-owner-native.md#final-owner-native-acceptance)

The closed [V08 architecture reconciliation and multi-project execution](../milestones/milestone-v08-execution.md) precedes active V09 installed local acceptance. V09.1 carries actual provider authentication
and explicit funding selection from V07. V09.2 and V09.3 cover the authorised
hosted exercise and targeted remediation. V10 owns README reconciliation.
V11 freezes the strict candidate and V12 independently assesses it. Historical
milestone references retain their original meaning.
[Roadmap and milestone mapping](../ROADMAP.md#approved-v06-to-public-v1-sequence) · [V08 approvals](implementation/milestone-v08.md)

Workspace response delivery now finalizes allowed and completed evidence in one bounded PostgreSQL transaction after the body handoff. The captured client cancellation could otherwise cancel post-delivery audit writes. Synthetic HTTP reproduced that cancellation. Native refusal receipt and publication effect attribution remain open. [Verification](verification/v06-residual-closure.md#completed-workspace-response-evidence)

Stock GitHub and Jira reads can select the pinned split libcurl/OpenSSL ABI and hold source and credential authority through actual HTTPS writes. Eight disposable strict wire cases passed. Native PostgreSQL and target artifact custody remain separate. [Typed work-source transport](verification/v06-work-source-invocation.md)

An optional POSIX provider withdrawal records an exact retired UUID and requires an independently pinned upstream denial observation. The strict stock gateway and disposable HTTPS issuer passed the interrupted recovery fixture. Third-party issuer administration and composed ingress remain open. [Provider withdrawal](verification/v06-provider-credential-withdrawal.md)

The private integration includes operator-enrolled engineering generations, versioned stop controls, bounded global USD ceilings, personal provisioning, workspace naming, installed provider model discovery and bounded personal-run governance. The authenticated console and headless CLI share Worker operations. The website and delivery workflows match main at `9aedf4885c19`, including the pinned reusable publication workflow. The owner confirmed the website was deployed and verified. Integrated native and protected verification remain open. [Management and qualification](frontend/v06.1/integrated-management.md)

The installed operations fixture reached the headless CLI and exposed a command check that rejected valid installation operations before credential input. The two CLI entry points now share the same command grammar. Offline checks passed and exact native qualification remains open. [CLI evidence](frontend/v06.1/installation-evaluation.md#headless-cli-verification)

The installation incident read binds the configured operations source and current installation grant through an exact response handoff. Focused component and HTTP/CLI checks pass. Native PostgreSQL qualification remains open. [Installation incident evidence](frontend/v06.1/installation-incidents.md)

The provider registration lifecycle can select a separate signed enrollment without changing independent recipient, funding, or execution authority. The focused fixture verifies actual stock registry state on restart and denial after removal. [Provider registration evidence](frontend/v06.1/provider-registration.md)

Private integration joins the V06 product, V06.1 verification descendant and qualified website checkpoint. The owner controls subsequent website revisions and visual approval. The [current roadmap](../ROADMAP.md#approved-v06-to-public-v1-sequence) retains those gates under the reconciled numbering. [Integrated management](frontend/v06.1/integrated-management.md)

Published draft receipts require current reviewer authority through the HTTP body handoff. [Verification](verification/v06-residual-closure.md#published-draft-receipt-handoff)

Workspace membership and member-credit changes recheck current request authority immediately before PostgreSQL commits. Native database qualification remains open. [Commit authority evidence](verification/v06-workspace-mutation-commit.md)

Outcome reporting confirms task outcomes, metadata and redactions through a bounded receipt tied to the exact committed operation and current recipient. Native database qualification remains open. [Report mutation receipt evidence](verification/v06-report-mutation-receipts.md)

The R-SEC-040 follow-up adds a managed POSIX direct listener lease and durable loopback TLS observation. Focused synthetic evidence covers activation and rollback after a fence. Installed HTTPS remains gated by native qualification. [Procedure and evidence](verification/v06-management-tls-cutover.md)

The optional managed OIDC path verifies exact identity artifacts and retained revocations through stock authorization before publication. A bounded same-profile transition durably withdraws one linked non-owner principal. Synthetic key, issuer, principal and interrupt recovery cases have focused evidence. Installed issuer and TLS remain separate. [OIDC review](verification/v06-management-oidc-cutover.md)

V06 now records durable trusted Git and artifact ownership, qualified late provider settlement and branch-only publication continuation. The adopted Mac run passed eight scoped steps. Both publication cases stopped during the two proxy restarts because the fixture added a function and trigger refused by the portable checkout. Native qualification of the new recovery mechanisms is pending. [Recovery evidence and qualification](verification/v06-execution-recovery-completion.md)

Residual V06 on the private milestone branch adds exact publication acknowledgement handling, additional effect-time checks, bounded engineering drain and POSIX CMS recipient migration resume. Batch 3 passed both scoped macOS launchd lifecycles, the installed monetary pilot and authoritative workspace recovery. The only failed Batch 3 workload was the commit-authority fixture. Windows hosting implementation covers the configured SCM/isolated Linux execution profile on both architectures. Its qualification remains open. No live, final cumulative or private integration acceptance occurred. [Residual V06 decisions, evidence and handoff](verification/v06-residual-closure.md)

Stock publication reduces repeated proof preparation during repository reads. Local synthetic probes cover the 503 and reconciliation responses after an acknowledged scheduler mutation with an injected lost return. Exact installed PostgreSQL fault qualification remains open. [Publication evidence](verification/v06-native-closure-progress.md#stock-publication-remediation)

The Worker and CLI implement an exact-workspace delegated provider allowlist over the running installation registry. Offline scheduler, Kestrel and PostgreSQL 17 WASM checks cover the policy slice. Synthetic concurrency checks cover provider handoff and in-flight revocation. Physical PostgreSQL handoff qualification is pending. Portal integration and native qualification remain open. [Workspace provider eligibility](frontend/v06.1/workspace-provider-policy.md)

Clarification and backlog reads now bind existing projections to the same scheduler revision, current recipient and source freshness at the durable response handoff. Source writes retain their current identity and epoch checks through commit. [Clarification and backlog evidence](verification/v06-clarification-backlog-delivery.md)

Workspace response delivery now finalizes allowed and completed evidence in one bounded PostgreSQL transaction after the body handoff. The captured client cancellation could otherwise cancel post-delivery audit writes. Synthetic HTTP reproduced that cancellation. Native refusal receipt and publication effect attribution remain open. [Verification](verification/v06-residual-closure.md#completed-workspace-response-evidence)

Stock GitHub and Jira reads can select the pinned split libcurl/OpenSSL ABI and hold source and credential authority through actual HTTPS writes. Eight disposable strict wire cases passed. Native PostgreSQL and target artifact custody remain separate. [Typed work-source transport](verification/v06-work-source-invocation.md)

An optional POSIX provider withdrawal records an exact retired UUID and requires an independently pinned upstream denial observation. The strict stock gateway and disposable HTTPS issuer passed the interrupted recovery fixture. Third-party issuer administration and composed ingress remain open. [Provider withdrawal](verification/v06-provider-credential-withdrawal.md)

The private integration includes operator-enrolled engineering generations, versioned stop controls, bounded global USD ceilings, personal provisioning, workspace naming, installed provider model discovery and bounded personal-run governance. The authenticated console and headless CLI share Worker operations. The website and delivery workflows match main at `9aedf4885c19`, including the pinned reusable publication workflow. The owner confirmed the website was deployed and verified. Integrated native and protected verification remain open. [Management and qualification](frontend/v06.1/integrated-management.md)

The installed operations fixture reached the headless CLI and exposed a command check that rejected valid installation operations before credential input. The two CLI entry points now share the same command grammar. Offline checks passed and exact native qualification remains open. [CLI evidence](frontend/v06.1/installation-evaluation.md#headless-cli-verification)

The installation incident read binds the configured operations source and current installation grant through an exact response handoff. Focused component and HTTP/CLI checks pass. Native PostgreSQL qualification remains open. [Installation incident evidence](frontend/v06.1/installation-incidents.md)

The provider registration lifecycle can select a separate signed enrollment without changing independent recipient, funding, or execution authority. The focused fixture verifies actual stock registry state on restart and denial after removal. [Provider registration evidence](frontend/v06.1/provider-registration.md)

Private integration joins the V06 product, V06.1 verification descendant and qualified website checkpoint. The owner controls subsequent website revisions and visual approval. The [current roadmap](../ROADMAP.md#approved-v06-to-public-v1-sequence) retains those gates under the reconciled numbering. [Integrated management](frontend/v06.1/integrated-management.md)

Published draft receipts require current reviewer authority through the HTTP body handoff. [Verification](verification/v06-residual-closure.md#published-draft-receipt-handoff)

Workspace membership and member-credit changes recheck current request authority immediately before PostgreSQL commits. Native database qualification remains open. [Commit authority evidence](verification/v06-workspace-mutation-commit.md)

Outcome reporting confirms task outcomes, metadata and redactions through a bounded receipt tied to the exact committed operation and current recipient. Native database qualification remains open. [Report mutation receipt evidence](verification/v06-report-mutation-receipts.md)

The R-SEC-040 follow-up adds a managed POSIX direct listener lease and durable loopback TLS observation. Focused synthetic evidence covers activation and rollback after a fence. Installed HTTPS remains gated by native qualification. [Procedure and evidence](verification/v06-management-tls-cutover.md)

The optional managed OIDC path verifies exact identity artifacts and retained revocations through stock authorization before publication. A bounded same-profile transition durably withdraws one linked non-owner principal. Synthetic key, issuer, principal and interrupt recovery cases have focused evidence. Installed issuer and TLS remain separate. [OIDC review](verification/v06-management-oidc-cutover.md)

V06 now records durable trusted Git and artifact ownership, qualified late provider settlement and branch-only publication continuation. The adopted Mac run passed eight scoped steps. Both publication cases stopped during the two proxy restarts because the fixture added a function and trigger refused by the portable checkout. Native qualification of the new recovery mechanisms is pending. [Recovery evidence and qualification](verification/v06-execution-recovery-completion.md)

Residual V06 on the private milestone branch adds exact publication acknowledgement handling, additional effect-time checks, bounded engineering drain and POSIX CMS recipient migration resume. Batch 3 passed both scoped macOS launchd lifecycles, the installed monetary pilot and authoritative workspace recovery. The only failed Batch 3 workload was the commit-authority fixture. Windows hosting implementation covers the configured SCM/isolated Linux execution profile on both architectures. Its qualification remains open. No live, final cumulative or private integration acceptance occurred. [Residual V06 decisions, evidence and handoff](verification/v06-residual-closure.md)

Stock publication reduces repeated proof preparation during repository reads. Local synthetic probes cover the 503 and reconciliation responses after an acknowledged scheduler mutation with an injected lost return. Exact installed PostgreSQL fault qualification remains open. [Publication evidence](verification/v06-native-closure-progress.md#stock-publication-remediation)

The Worker and CLI implement an exact-workspace delegated provider allowlist over the running installation registry. Offline scheduler, Kestrel and PostgreSQL 17 WASM checks cover the policy slice. Synthetic concurrency checks cover provider handoff and in-flight revocation. Physical PostgreSQL handoff qualification is pending. Portal integration and native qualification remain open. [Workspace provider eligibility](frontend/v06.1/workspace-provider-policy.md)

Clarification and backlog reads now bind existing projections to the same scheduler revision, current recipient and source freshness at the durable response handoff. Source writes retain their current identity and epoch checks through commit. [Clarification and backlog evidence](verification/v06-clarification-backlog-delivery.md)

## V06 development handoff (historical)

A current, installation-authorized Administrator can grant or withdraw a
recipient-scoped read of effective provider eligibility in the same team
workspace. The bounded response handoff rechecks the grant activation,
issuer authority, membership revisions, expiry and policy selection.
Other delegation families remain open. [Delegation evidence](verification/v06-workspace-provider-delegations.md)

Named team workspace creation accepts a distinct installation grant. A
single durable transition creates the initial Administrator and the name and
binds the exact replay receipt to the actor and grant activation.
The console and CLI submit the same versioned operation. Role invitation and
personal setup retain their existing routes. [Team creation evidence](verification/v06-team-workspace-creation.md)

Self-identity disclosure keeps separate user and service grants and rechecks
current authority up to the body handoff. Stock composition requires the
existing journal when an atomic scheduler store or governance deployment ID
is configured. The original standalone identity profile remains available.
Synthetic Kestrel tests confirm the boundary. Physical journal faults,
independent verification and exact integrated qualification remain pending.
[Verification scope](verification/v06-self-identity-disclosure.md)

The shared installation response authority also rechecks the running
credential epoch after the journal acknowledges a pending response. Trusted
TLS evidence on an already admitted connection loses authority when its
TLS-only epoch is withdrawn. Loopback checks exercise the production gate
with real marker replacement and a synthetic journal. [Installation epoch evidence](verification/v06-installation-read-epoch.md)

The overnight V06 candidate adds effect-time request identity checks for
cancellation, reporting and incident writes, and serializes the isolated
guardrail diagnostic against restoration. It adds optional NTFS CMS
single-archive rotation and an offline HTTPS selected-group proof.
Native qualification and five broader implementation dispositions remain
open. [Overnight V06 evidence](verification/v06-overnight.md)

The owner adopted Batch 2 through `c58747a6b210ce318645276cb5190b037cd71740`. The original installed shared-client, joined restore and reporting server passed on the reference Mac. GUI Worker lifecycle passed. A minimal explicit user-domain Background agent ran and cleaned up. The old wrapper omitted the full Background lifecycle, and the additive observer counted two exact-manifest presentations as publication-family events. Both protected corrections remain unapplied. The continuation adds an opt-in Hyper-V guest executor and portable Windows cutoff tools. Native Windows containment and recovery evidence and genuinely pre-login macOS service qualification remain open. The reference provider/funding defaults stay configurable and Core only adds a platform-neutral check contract. Reviewed ADRs 0015, 0016, 0020, 0033, 0041, 0042 and added ADR 0045. Updated deployment, recovery, architecture diagrams, troubleshooting, the requirement ledger and native handoff. [Batch 2 continuation](verification/v06-batch2-continuation.md)

Batch 1 native acceptance at `cfec79cd` found seven failing consolidated steps and a separate Network.framework gateway failure. The owner adopted the remediation and all three exact protected fixture corrections. The consolidated run at `7cf3fd3` passed 23 steps, and the targeted joined pilot restore at `82b2942` passed. The shared-client Build count and unattended session stayed open.

Batch 2 projects Build outcome from the committed scheduler settlement, adds Windows NTFS Git and CMS paths and fences new engineering effects at supervisor stop. Scope, proof and remaining authority are recorded in the Batch 2 ledger. The original subscription-first default stays configurable. Core gains no provider or OS dependency. Reviewed ADRs 0015, 0016, 0020, 0029, 0032, 0033 and 0044 and updated architecture, platform, deployment, recovery, verification and troubleshooting guidance. [Batch 2 handoff](verification/v06-product-batch2.md)

Product batch 1 starts at `5aa6ea07091d8eb04465baaabdf1814e978b6796`. The owner-adopted registration and checkout correction have scoped evidence across two revisions. The batch applies Network.framework at macOS process startup, retains withdrawal evidence at the recovered management boundary, and fixes overlapped portal workspace selection. The original reference defaults remain configurable. Core dependency validation and the individual platform receipts establish their respective scopes. [Reconciliation, verification and documentation coverage](verification/v06-implementation-closure.md#product-completion-batch-1)

The corrected legacy and portable guardrail authority bodies passed on the owner's reference Mac at `35081cf6237e4dce4f1c798ebc80fda50b5d62e1`. The owner independently confirmed one occurrence of each expected refusal classification. The proposed eight-entry cumulative expansion passed isolated Python verification and awaits adoption. The 248 canonical requirements and 39 V06 dispositions retain their counts and acceptance predicates. [Native evidence and proposal](verification/v06-implementation-closure.md#corrected-native-authority-evidence-at-35081cf)

The reconciliation reviewed the native verification decision (ADR 0042),
the architecture overview and diagrams, and the reference verification
schedule. The proposal is restricted to verification and adds no product
provider, platform, configuration or deployment dependency. The original
configurable reference defaults are preserved. The scoped Core dependency
check passed. Exact-candidate platform and provider independence remain
separately governed.

The 8 December 2026 owner runs at `8dad2175f86e8eb0346f91dc2210b7aa6d3b6ed1` recorded 18 passing test bodies and two failures in the additive guardrail authority fixture. The original restoration, installed prepaid and joined pilot checks passed. Closure remains open at the same 1/25/13 dispositions. [Receipts and proposals](verification/v06-implementation-closure.md#owner-executed-mac-evidence-at-8dad2175) · [Local follow-up](verification/v06-local-verification-schedule.md)

The closure batch starts from the owner-reconciled `aa1dfd92b4c300b5670fce96f6f09eae1f3b352e`. It isolates the two baseline native failures and adds bounded synthetic evidence, guardrail acknowledgement and expiry hardening, Windows candidate storage, and exact SDK compiler input collection. The 248-ID inventory and the 39 V06 dispositions retain their original counts. Refer to the [execution ledger](verification/v06-implementation-closure.md) for exact revisions, preserved historical evidence, native prerequisites and outstanding decisions.

The overnight continuation starts at reconciliation commit `309e4fdd9f074924f55f88af5ebe31d9d6b4b02f`. It adds exact diagnostic restoration, hardened Windows credential opens, independent installed prepaid and joined pilot fixtures, archive key link rejection, isolated launcher receipt reconciliation and sampled PostgreSQL backend turnover. The registered cumulative test oracle contains a pre-existing PostgreSQL suite inventory mismatch. Native targeted execution and independent governance acceptance remain open. [Implementation and gates](implementation/milestone-v06.md#overnight-development-continuation)

Reconciliation started from clean `milestone/v06` at `a1011df5ab8f5e060c67e7a5fa84947a64234319` after the ARM64 launchd documentation adoption. The 248-ID inventory retains all 39 V06 assignments. Windows SCM can select a private NTFS runtime credential directory, with Windows-native verification pending. No later release candidate was frozen. The Intel package includes installed client/browser and isolated upgrade/rollback commands, with host execution pending mandatory implementation closure and operator authority. [Batch evidence](implementation/milestone-v06.md#mandatory-requirement-reconciliation) · [Intel package](verification/v06-native-platforms.md#intel-macos-one-host-execution-package)

The focused [governance event matrix](audit/v06-governance-event-coverage.md) records 23 covered paths, 2 inactive conditional policies and 1 external authority with revision-pinned checks. The final cases cover limit denials, active revocation, uncertain effects and per-adapter refusals. The owner reported 13 conclusive single-account S3 outcomes, including exact-version integrity and encrypted recovery, and two inconclusive Object Lock attributions. R-GOV-006 remains partially verified. Definitive attribution and independent organizational custody block public release. The owner permits private integration with these two items outstanding once all other mandatory V06 acceptance requirements pass. [Custody evidence](verification/v06-continuation.md#single-account-s3-custody-verification)

Native x64 and ARM64 private workspace Compose passed with actual PostgreSQL, authenticated ingress, encrypted governance export and database restart. The [continuation evidence](verification/v06-continuation.md) records exact revisions. The [39 dispositions](audit/v06-requirement-dispositions.md) retain governance lifecycle gaps, independent deployment custody and release blockers. The [one-batch platform request](verification/v06-native-platforms.md) covers Intel macOS and both Windows architectures.

The native Windows x64 batch exercised the management queue, installed SCM service, restricted grants, certificate selection and rotation, private TLS ingress and noninteractive CLI refusal at `351b04aefcbf21fa998be2b227ce2388c7609537`. The corrected stock script then passed at `e34b83fea684aefdfea7eb2fe90bc56e69d89b1a` after the owner authorized the SCM metadata and synthetic ACL changes. Windows unattended database credentials, encrypted recovery and complete engineering journeys retain separate gates. [Windows x64 evidence](verification/v06-windows-x64.md)

The disposable UTM Windows ARM64 guest passed the fresh supervisor provisioning path and stock native harness at `373ef34a0834a577f9221d64a274e04d129dd032`. Restricted SCM restart, grant and leaf replacement, private HTTPS, TLS 1.3 enforcement, saved-state recovery and unsupported capability refusals have focused evidence. The service ended stopped. R-PLT-005 remains partially verified at the platform level and the outstanding mandatory Windows requirements retain their gates. [Windows ARM64 evidence](verification/v06-windows-arm64.md)

After cce9b1b the owner authorized the exact fixture changes and one isolated positive diagnostic exception. V06 now has focused native evidence for append-only exception activation and expiry, the hardened Unix listener, installed cross-host workspace access and the synthetic import-to-draft pilot. Complete journal coverage, private ingress and remaining native targets still gate cumulative verification and private integration. [Continuation evidence](verification/v06-continuation.md)

Development began from private main c4088d8. Scoped Linux fixtures verified governance retention, restored workflow state with replacement credentials, installed cross-client approval and bounded member listing. Keep all intermediate receipts tied to their tested revision. The [development report](implementation/milestone-v06.md) records the active branch, every requirement, protected-test decisions, missing platform evidence and cumulative qualification. The earlier R-OBS-026 and exact-candidate gates remain open.

The V06.1 trust panel and CLI read the effective Worker policy, the evidence for their request and optional retained HTTP response counts through a dedicated installation grant. Native Worker TLS, PostgreSQL and browser qualification remain distinct. [Trust documentation and evidence](frontend/v06.1/installation-trust.md)

The V06.1 Admin diagnostic queue reads bounded local totals through the Worker and CLI. Current installation authority and the durable handoff gate the aggregate. Focused verification is distinct from installed Worker and browser qualification. [Queue documentation and evidence](frontend/v06.1/installation-queue.md)

V06.1 provider administration can inspect and select independently enrolled model configurations through a shared Admin and CLI lifecycle. Focused validation covers stock registry recomposition. Native installed qualification and arbitrary provider enrollment remain separately gated. [Provider and model configuration](frontend/v06.1/provider-configuration.md)

Assigned-run provider evidence links a retained attributed dispatch event to its immutable checkpoint and exact persisted execution. The portal and CLI share the Worker disclosure boundary. Focused HTTP/CLI, SQL and UI fixture checks are separate from native PostgreSQL and integrated browser qualification. [Scope and evidence](frontend/v06.1/personal-provider-evidence.md)

## Historical roadmap authority notes (revision-scoped)

The V09.1 dedicated sender can activate a refreshed subscription grant offline under its own service identity. Installed custody, native egress and scheduler permit issuance remain qualification gates. [Activation procedure](deployment/dedicated-provider-sender.md#subscription-credential-activation)

V09.1 retains deterministic ChatGPT subscription and Bedrock engineering
with distinct funding controls. V12.1 accepts the deployed routes and their
actual funding evidence. The owner deferred only the ChatGPT subscription preview
upstream output generation ceiling until after public V1. Acceptable
output remains locally bounded, and preventive zero additional charges
and paid-credit use remain required for this route. Refer to
[ADR 0050](adr/0050-provider-control-boundary-for-bounded-live-inference.md)
and [issue #19](https://github.com/Confluxor/confluxor/issues/19).

The 227-row V05 planning baseline is reconciled to 248 unique requirements. All original IDs remain. V06–V10 implementation, independent qualification, private integration and release authority are separate decisions. Review covered ADRs 0016, 0020 and 0040–0042, the architecture overview, release gates, operating rules, historical milestone evidence and distribution guidance. This planning change introduces no provider or platform dependency and preserves the configurable subscription-first reference workflow. [Milestone scopes and acceptance criteria](audit/v1-qualification-contracts.md) · [Performance evidence](verification/overnight-performance.md)

V04.1 and V05 closure uses [exact native suite evaluation](verification/native-closure.md). The prior V04.1 gate recorded 60/61 mandatory passes. Its two successful growth receipts and the failed ON-first throughput comparison remain preserved. The latest V05 stack retains the separate replay audit requirement. Native acceptance, private integration and external qualification each require their own evidence.

## V08 remote engineering checkpoint

The interrupted native batch at `3baa73ce9001ee24b9ffacfd5bd50cd9dd5b876b`
preserves individual AT04 and AT07 case passes. AT04 satisfies its approved
deterministic predicate at `3baa73ce`; AT07 satisfies its full deterministic
predicate at `27aff207`, including foreign candidate-receipt read denial.
AT08–AT10 passed their complete deterministic native cases at `4c2c9645`.
AT11 passed its complete deterministic restore and operations case at
`9ab7b8b7`. AT05 subsequently passed its complete installed deterministic
case at `b047322c`, tree `298f0062d7ac5409ae82242222729650e78e4e9c`.
All eleven journeys and the separate six-file guarded delivery are accepted
at their individual tested revisions. Private integration remains open.
At `2d9c129b`, AT05 failed during sync after its first repository read;
the exact socket exception was not retained. The subsequent private
correction scopes nonblocking socket mode to authorized physical writes
and passes repeated pinned Network.framework TLS sequences. AT05-only
installed native acceptance remained required; that delayed probe did not
prove the exact native failure mechanism at that checkpoint.
At `22481b88`, AT05 again failed after one repository read, now with a
direct `io` marker. Reproducing the fixture's immediate response timing
under macOS Network.framework produced `io-body-read` and
`io-http-response-ended` on round 0 without PostgreSQL. The Worker source
stream now applies the previously qualified pending-TLS-record receive
rule. One hundred complete immediate-response rounds and a truncated-body
denial passed; the earlier delayed probe could not qualify that timing path.
The subsequent AT05 native receipt passed the full journey. The network
upstream main is `2a9b97c4`, ahead of local main `d92fba25`; six overlapping
website files have identical blobs and the combined integration tree is
`57e503f34b39571ba89f8ee990c46767650e884e` without merge conflicts.
The continuation corrects the focused transport, timestamp and scoped
accepted-candidate paths and adds bounded AT09 diagnostics; those changes
retained their independently tested native results. Historical AT01–AT03 and AT06
receipts remain pinned and were not repeated. No live inference, deployment
or external spending is part of this checkpoint.
[Native reconciliation](verification/v08-continuation-reconciliation.md)

The remote Build scheduler resumes protected verification after a
settled author interruption. PostgreSQL commits the pending verification
record with author settlement and acknowledges the exact independently
verified artifact. The same candidate can prepare an explicitly
approved remote draft with a separate publication configuration.
Deterministic component and joined disposable evidence remain distinct
from installed Worker and shipped CLI acceptance. Historical AT01 and
AT02 receipts stay at their exact tested revisions.
[Implementation and verification state](implementation/milestone-v08.md#managed-remote-source-acquisition)

## Current scheduling and security milestones

V04 passed all 59 mandatory native suites on `c80903ea4e4c30c9cb37896f344d09450667bdac` and integrated into private main at `008cf2482a19a285f591667ead21a1d1c29afc4f`. Six separately gated categories remain excluded. Both ordered benchmarks passed all eight original thresholds with 100 measured workflows per arm and 60-second idle windows. The milestone branch was retired and both checkouts synchronized. The evidence in the retained V04 checkout remains available. The historical V04 checkpoints below describe earlier revisions.

The current population is 227 requirements. V04.1 owns nine new rows, and V05 retains its original 37. V05 integration depends on accepted V04.1. [Scope and evidence](implementation/milestone-v04-1.md) · [Completion plan](audit/v1-completion-plan.md)

## V04 private development checkpoint

Trusted private main is `b1bb6b977c01d270406943bcc572e4f2e56e7531`. The final V03 native acceptance entry supersedes the earlier checkpoints below. The V04 branch owns integrated event capture, BCL instrumentation, management views, financial and quality measurement, drift policies, incident storage and reference profiles. The [V04 acceptance ledger](verification/v04-runtime-acceptance.md) records the exact candidate, verification outcomes, limitations and integration gate. [Documentation coverage](implementation/milestone-v04.md) · [Backend ADR](adr/0039-integrated-operational-observability.md)

The independent native run at `ee0057e9f3002deda1023c6833b6d07fb6b7f4b9` passed 57/58 suites with zero net IPC identifier growth. Both paired receipts exceeded the original 0.02-core incremental idle target. The corrective inventory keeps all 58 suites and adds deterministic PostgreSQL lifecycle coverage. Main remains at the trusted V03 revision pending the clean corrective native gate.


## V03 private development checkpoint

Independent native verification of `d13717b` ran every applicable suite and passed 54/55. The qualified-profile failure was traced to grant-only revision roles in the stage graph. Source `e03fd02533b373d73ce5af8fd0b35f5acb14ffe8` corrects the projection and adds independent SQL reconciliation to the installed journey. Native acceptance of the corrected branch is pending. [Corrective evidence](verification/v03-runtime-acceptance.md#workspace-funding-graph-correction)

The V03 implementation is at `ef1ac6cbad6ae6be97c6c55103b1613cf8304c0a`. The clean regression at `d4ffe78ba91fe6ac488f89e026610fb1f8dd3b22` passed 48 of 55 applicable suites. Five PostgreSQL and two Chromium suites failed before test execution because of sandbox permissions. The task branch remains pending native acceptance. [Exact suite ledger](verification/v03-runtime-acceptance.md)

V02.8 integrated at `5ed58726ea5aa8035847f14259e37fb9186cb174` after independent native acceptance of 54 suites. V03 develops qualified stage-specific routes, durable dependencies, scoped context and shared capacity. Implementation and local evidence precede real-world execution. Native Mac mini (ChatGPT subscription plus Bedrock) and full EC2 deployment with remote CLI have separate pending acceptance gates. V09.3 consolidates fixes before V10. Earlier stops in historical receipts apply to those revisions. [Milestone and documentation coverage](implementation/milestone-v03.md) · [Acceptance register](verification/v03-live-acceptance-register.md)

## V02.8 private development checkpoint

The operator clarified that subscription-first is a personal deployment preference. The general workflow accepts distinct funded and local registrations. Signed deployment evidence and exact host-owned run grants bind the qualified gateway path. Source authoring, independent review/revision and capped synthetic funding have local fixture coverage. No live model was invoked. The installed Apple model reported available with an unknown variant. Native Chromium and disposable PostgreSQL require an execution environment permitting their IPC. The trusted audit has 31 scoped and 13 blocked V02 rows, five partial and one locally verified. No external gate has been closed. [Milestone, changed coverage and verification](implementation/milestone-v02-8.md) · [Decision](adr/0036-engineering-recipients-and-funding.md)

## V02 local acceptance checkpoint

The operator authorised V02 from private main at `e3a7d89a3a8db36554942c417be9328f71cd7212`. The verified starting state had one local branch, one remote branch, one registered worktree and no pending changes. Private visibility and disabled remote verification workflows were confirmed. The earlier V01 stop applied to the completed audit. The [V02 implementation record](implementation/milestone-v02.md) tracks all 50 assigned rows. The clean source at `0feeb51cedf761330bf4d76feee5f96d95a6b773` passed all 51 applicable regression suites, including the installed engineering rehearsal on native macOS ARM64. The [runtime receipt](verification/v02-runtime-acceptance.md) covers bounded deterministic Analyze, Assist and Build, independent checks and restart. One requirement is locally closed, 31 have scoped verification, five are partial and 13 are blocked by missing preventive capabilities. Real subscription execution remains denied. Full V02 acceptance remains open. Stop at this checkpoint pending verifiable recipient controls and separate live authority.

## Historical V01 audit checkpoint

The operator authorized a documentation-only audit at `31a1983e0129cfbbc1eea22dd165a013da769104`. Cleanup left one local branch, one remote branch and one worktree before V01. The audit confirmed those refs and did not access the recovery backup. The [audit summary](audit/v1-completeness.md) indexes the authoritative traceability matrix, runtime trace, test inventory, gap register and V02–V09 completion plan. Stock engineering composition, safe subscription dispatch, model-generated Build changes, integrated telemetry, deployment and release evidence remain open. Stop after V01 for operator review. Governance restoration, CI activation and public release are future decisions.

## Historical T08 stopping point

T08 passed mandatory scoped offline acceptance and integrated privately at
`f5a9bd9e785335dd48d9ae89d8ac249a8fddab32`. Source candidate, local main, remote
main and preserved feature branch were verified equal after the push. The closing
receipt update changes documentation only. T05/T06/T07 history remains intact.

Stop here. The operator explicitly requested the consolidated V1 readiness report
and no further milestone work, strict-governance restoration, CI activation or public
visibility change yet. The private development profile remains unchanged; product
security and runtime governance remain mandatory. Public release and production
readiness are not claimed. [Readiness and remaining gates](verification/v1-readiness.md)
· [T08 acceptance](verification/t08-outcomes.md). Earlier continuation paragraphs and
the temporary T05-only stop are historical; this is the current handoff.

## Active development profile: private V1 autonomous

The repository owner granted **standing authorization on 4 December 2026** for
Confluxor development through V1, ending immediately before public release.
This is persistent across sessions and agents, not a per-session exception.
`governance/development-profile.json` selects `private-v1-autonomous`.
This section supersedes conflicting repository-development approval and stop-on-test-
failure requirements anywhere in this repository while that profile is active.
Historical instructions and evidence retain their original strict-profile meaning.

Agents may autonomously modify source, architecture, dependencies, project-local
configuration, existing tests/fixtures/registrations and verification infrastructure;
remove technically obsolete fixtures; investigate and repair failures; develop
migrations; operate disposable test databases; update documentation; create branches,
commit, push to the private Confluxor repository, create PRs and integrate verified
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

Use `python3 -I -B governance/development.py check --base <full-trusted-commit> --worktree`
for routine development integrity. It records protected deltas and permits them
under standing authority while preserving hard immutable-file checks. The original
`governance/integrity.py` remains the unchanged **strict diagnostic**, not an active
private-profile approval blocker. No local hook enforces individual approval.
At this historical private checkpoint, remote CI verification workflows were required to remain disabled. Do not apply that instruction to public development; see the current status above.

**Mandatory pre-release gate:** stop at the V1 pre-release boundary, switch the
profile to `strict` and verify local strict governance. Actual GitHub enforcement is held for the separately authorized V13-G01 visibility window on the fixed GitHub Free plan,
and obtain independent verification of enforcement against the exact release
candidate. `python3 -I -B governance/development.py release` must reject the private
profile. A successful local receipt check alone is not independent verification
or release authority. Explicit operator public-release approval remains necessary.
See `docs/development/private-v1.md` for the restoration checklist and current evidence.


## T06 local acceptance checkpoint

T06 on `feature/t06-clients` passed the final integrated client runner (6 Python
suite tests /148 named checks plus20 browser checks) and cumulative offline regression
(416 tests,15 projects,2 existing NU1510 warnings,0errors). The existing T05 exact
approval fixture and26 serialization checks passed after additive review report
metadata; original v1 bytes/digests remain unchanged. Review caught and corrected
terminal-key sanitation, review/manifest mismatch, stale ownership, timestamp-ordered
membership display and bounded legacy credit body handling. T06 private integration completed at
`584354adc2721bfb7fcb4aeab22e1b1389be3cda`; feature and main pushes exited0,
local/remote main matched and the working tree was clean. T07 subsequently integrated at `a855461`; T08 is in progress
on `feature/t08-outcome-reporting`. [Complete scope](verification/t06-clients.md).

Documentation coverage: README, roadmap, changelog, architecture overview/diagrams,
configuration, portable hosting, troubleshooting, implementation and ADR0032 updated;
ADRs0016/0026/0029 reviewed. No vendor SDK, provider requirement or persisted format
change; existing defaults preserved. Live issuer/CORS, hosted publication, remote
listener/EC2 deployment and non-macOS client execution remain unverified.

## T05 local acceptance checkpoint

The standing private V1 profile is active and locally verified (8 new profile tests;
30 unchanged strict-integrity tests). Strict tooling and remote verification workflow
definitions retain their original bytes. Remote verification is disabled. The complete
T05 branch passed integrated offline regression (416 tests), generated-JSON compatibility
(25 checks), publication fence checks (9), local SHA-1/SHA-256 object transfer and
non-overwrite, direct API authorization/approval/publication, and real disposable
PostgreSQL migration/runtime-grant/restart checks on both lineages (4 tests, 12 groups).
Independent review found no remaining confirmed T05 blocker after fixing release-gate
candidate binding. [Full receipt and limitations](verification/t05-acceptance.md).

T05 was committed at `2d7be9f9315e912afed05e18f6cdd8ce30ef6bb1` and integrated without
history rewriting at `70c5eff3cc8305b417b6aff78d6224d2276b5ffa`. Local and private remote
main were verified equal; the merge tree equals the tested feature tree. All three remote
verification workflows remained disabled. T06 subsequently integrated at `584354a`; T07 and T08 follow in order.
Do not repeat passed checks without new changes or another technical reason. Hosted
product publication, deployment and public release remain separately gated. The local
private profile records protected deltas under standing authority; raw strict diagnostics
retain historical meaning. No source/SQL history or runtime controls were weakened.

## T05 compatibility repair checkpoint (historical)

On baseline `589f01b0ef0722b662116245f45fa13e596a2fc5`, the operator reported
the macOS ARM64 file-app reflection-disabled manifest failure. The bounded
repair preserves v1 encodings using generated metadata. The operator subsequently
authorized autonomous fixture compatibility changes with behavioral coverage
preserved; the two prepared fixture diffs and a stale migration-list assertion were repaired
under that session-specific authority. Product security and governance controls remain unchanged. No permanent
governance policy relaxation was written. [Commands, outcomes, applied patch and
limitations](verification/t05-serialization.md).

Documentation coverage: README, ROADMAP, CHANGELOG, this context, T05 implementation,
architecture overview/diagrams, configuration, deployment and troubleshooting reviewed.
ADRs 0016, 0017, 0020, 0021 and 0029 reviewed; no new architectural decision or
ADR change is required. Original subscription-first macOS defaults remain intact.

## T04 integrated checkpoint

T04 integrated through [PR #3](https://github.com/Confluxor/confluxor/pull/3) at
`a79cf54fadeba79cf8c22d04e87bd07a67970c72`. Its historical receipt records Release
workflow, both-lineage queued-job recovery, macOS Docker containment and container
removal after cancellation/crash on `22f2de0f48c2a45a2bbf491ccf7fd568981d48b5`.
This reconciles the earlier draft-only documentation; it does not fabricate fresh
execution. T05 adds scoped offline workflow/serialization evidence. Linux containment,
internal partial Build-step resumption, concrete deployment plan catalog and paid
inference retain separate gates. [Scope and limitations](implementation/milestone-t04.md).

## T03 draft checkpoint

[T03](implementation/milestone-t03.md) extends B accounting on accepted T02
baseline `062d7bd44a12adb017e5ee47c30730181eef9c4a`. ADR 0028 records requester
attribution and separate provider billing. The source and additive fixtures
await integration. Coverage included the README diagram, roadmap, architecture,
team specification, operating rules and B/I implementation guidance.
The native macOS and subscription-first profile remains the default.

## T02 draft checkpoint

The operator's integration receipt supersedes the T01 draft status below.
T01 integrated on main at `4e4c779e1a41f794533cd9aa4f9831fd5ba196c4`.
Prior evidence covers synthetic HTTPS identity and separate PostgreSQL checks.
Live tenant sign-in and production acceptance remain open.

[T02](implementation/milestone-t02.md) adds optional sources and an atomic
canonical backlog with unexecuted fixtures. ADR 0027 records the source and
ownership model. The coverage review included README, roadmap, configuration,
troubleshooting, architecture overview and diagrams, portable PostgreSQL,
the original default profile, operating rules, the team specification and
ADRs 0016, 0021, 0025 and 0026. The operating rules and team specification
continue to state the target policy. The subscription-first reference
profile and earlier evidence retain their recorded scope.

## T01 draft checkpoint

The operator handoff records accepted CORE at
`b9d1505937bf7baaaee69539355d2f9b61ca3fc5`. Its later integration receipt
has SHA-256
`3310c040c0e07a26b48da78553cb64fa3dffb973c74817973315fbdb830bdc49`
and supersedes the historical draft status below. Synthetic token HTTPS and
separate PostgreSQL persistence and race checks were in scope. Live tenant
sign-in, production deployment, notification delivery and positive
post-quantum negotiation are open.

[T01](implementation/milestone-t01.md) drafts versioned workspace membership,
an operator bootstrap, membership-gated clarification and effect checks,
client allowlists, public PKCE sign-in and separate crypto status. Source
and fixtures await verification. The documentation coverage review included
README, roadmap, architecture overview and diagrams, configuration, PostgreSQL
deployment, troubleshooting and ADRs 0016, 0020 and 0025. ADR 0026 records
the new membership decision. Team-platform diagrams and operating rules
continue to describe the target and its policy boundaries.

## CORE draft checkpoint

The supplied C–I integration acceptance establishes `f0a6aca` for CORE.
The [gap map](team-platform/core-gap-map.md) and [implementation note](implementation/milestone-core.md)
record governed scheduling, the additive schema, protected assertion changes,
scoped management identity and remaining acceptance work.
The earlier draft status entries below describe their recorded checkpoints.

## Team-platform design reconciliation · DOCS draft

The [review edition 2 specification](team-platform/spec.md) records the
new end-state requirement across Analyze, Assist and Build. Resolve material
uncertainty through authorised evidence or persist a checkpoint and ask the
verified owner or delegate. Revalidate the current revision, authority,
answer and budget before resuming once. A clarification answer does not
grant publication authority. The exact approved draft can be published
through a scoped service, with merge and release held for humans.

At this earlier design checkpoint the accepted runtime baseline covered A/P/B, including
explicit-provider coordination, B reservations and fenced leases, and
reconciliation of uncertain effects. The coordinator and scheduler have no
shared owner-question/resumption contract or team management API in this
worktree. Integrate and independently accept C–I on main before CORE, then
sequence T01–T08 per the [roadmap](../ROADMAP.md#team-platform-delivery).
CORE owns the post-integration gap map. T07 owns live pilot readiness,
including owner-provided model/region, price and limit, issuer, source and
repository scopes, retention, network and recovery decisions. T08 owns
optional adoption and outcome reporting with synthetic acceptance fixtures.

The native macOS subscription-first default remains configurable. EC2,
Bedrock and Cognito are pilot selections behind replaceable adapter boundaries.
This draft introduces no runtime dependency or executable configuration.
The [edition 2 coverage ledger](team-platform/document-coverage.json)
records the editorial dispositions for the 106 supplied pre-existing paths.
This worktree has no tracked prior team-platform edition or previous
team-platform inventory to compare. The supplied edition 2 spec and kit
assets were preserved byte-for-byte, including the T08 reporting diagrams,
synthetic dashboard and fixture. Prior approvals, counts and verification
records below retain their original meaning.

## Historical Milestone I candidate status

I drafts an optional in-memory observability journal and scoped read views
over G. Core projects supplied execution, resource and reviewed quality
evidence, with synthetic source for replay, redaction, drift and alert
transitions. Runtime B/F ingestion, a durable backend and measured deployment
budgets are open. C through H are integrated on main within their documented scopes.
Execution and independent review are deferred. Protected additions await
exact review at merge. [I implementation](implementation/milestone-i.md) ·
[I draft receipt](verification/milestone-i.md)

## Earlier Milestone G candidate

G drafts an opt-in HTTPS loopback dashboard and management API for a fixed
queue-check task. The worker owns readiness, bounded processing and restartable
local state. The supervisor selects its management credential backend. The
original macOS/subscription-first workflow and the existing B scheduling
boundary remain in place. A trusted work resolver and authorised real-task
composition are open. C through F are integrated within their documented scopes. G is pending candidate validation and protected review.

G documentation coverage includes README, roadmap, changelog, this context,
technical index, configuration, installation, portable hosting, reference profile,
troubleshooting, overview and diagrams, third-party redistribution guidance,
and draft ADR 0023.
ADRs 0005, 0016, 0018, 0020 and 0021 informed the review.
Application of the private draft is distinct from protected merge approval
and deferred execution evidence.
[G implementation](implementation/milestone-g.md) · [G draft receipt](verification/milestone-g.md)

## Earlier Milestone F candidate

F drafts advisory routing and bounded synthetic author and reviewer coordination
in Core. The routing library evaluates caller-supplied evidence and returns
a proposal with rationale and coverage. The coordination receipt records
independent checks and a human review hold. F leaves the deployed subscription-first
macOS workflow intact. No new provider or platform dependency enters Core.
C, D and E are integrated in their documented scopes. F still requires candidate validation and protected-file review.

F documentation coverage includes README, roadmap, changelog, this context,
architecture overview and diagrams, configuration, reference deployment,
troubleshooting, and ADR 0007. ADRs 0004, 0005, 0008, 0010, 0012, 0013,
0016, 0017 and 0020 were reviewed for the draft scope.
[F implementation](implementation/milestone-f.md) · [F draft receipt](verification/milestone-f.md)

## Earlier Milestone D candidate

D drafts scoped repository and reviewed-history retrieval through a separate
local library. The trusted caller selects the scope, snapshot, file grants
and limits. Promotion requires an exact local review record backed by verified
execution evidence. Reference data remains outside the instruction and
disclosure paths. AWS Context and MCP have an optional connector contract.
The subscription-first native macOS reference and portable startup behaviour
are preserved. D adds no provider-specific or platform-specific dependency.
All builds, execution checks, platform evidence and integrity checks are
deferred. No external activity or merge approval occurred.

D documentation coverage includes README, roadmap, changelog, this context,
technical index, configuration, default profile, troubleshooting, architecture
overview and diagrams, and context ADRs 0006 and 0009. ADRs 0016 and 0020
were reviewed and retain their existing decisions. The receipt lists the
protected build and test inputs awaiting exact review at merge.
[D implementation](implementation/milestone-d.md) · [D draft receipt](verification/milestone-d.md)

## Earlier Milestone C candidate

P and B have landed on main per the operator. Historical acceptance and
publication receipts below preserve the status at the time they were recorded.
The ancestry and inherited code in this private checkout are unverified for C.

C drafts an explicitly enabled, isolated loopback OpenAI-compatible chat adapter.
The static host command stays inactive and the explicit inference command uses
the Core coordinator. B's existing durable interfaces accept the same adapter
and observed usage. Core has no new provider or platform dependency. The original
subscription-first/macOS defaults still apply, while loopback settings are opt-in.
Runtime and architecture-independence checks are deferred. There are no C live
results or merge approvals.

Documentation coverage includes README, roadmap, changelog, configuration,
portable deployment, troubleshooting, architecture overview/provider diagrams,
draft ADR 0022 and the C implementation and verification records. The receipt
lists the exact protected inputs requiring operator review at merge.
[C implementation](implementation/milestone-c.md) · [Draft receipt](verification/milestone-c.md)


## Historical B acceptance and private publication, 3 December 2026

B's exact source candidate `d2f004784e7b2ac28ee64bd3fd1893ee73fde3d0`
(tree `50e4bc9a6fbcb1a060bb78846c7b6170493e3709`) passed all nine jobs in
[hosted run 47188101684](https://github.com/Confluxor/confluxor/actions/runs/47188101684).
The actual test merge `64554d9875ab00fdb2b4660628fefb1b14432452` has the expected
main/candidate parents and the identical candidate tree. Logs independently verify
all six native architectures: **890 passed, zero failed, 12 documented P platform
skips**, zero compiler warnings/errors. Local acceptance is **507 offline tests**
plus **18 hash-verified local PostgreSQL groups**. Nine solution projects build.

The exact three-file patch `a322c45e900c3e2468a384e5883804d42e6293ec7ea60c24decf5632029eec2e`
is explicitly approved, applied and verified. Raw historical integrity exit 1 and
all prior receipts remain preserved; local exact reconciliation exits 0. The trusted
App still fails before evaluation due to its empty client-ID input, and H retains
that existing operator-only enforcement gate. No checker or baseline was weakened.

[Private draft PR #2](https://github.com/Confluxor/confluxor/pull/2) publishes
`milestone/b-accounting-scheduling-20261203` from verified P closure `bda2994`.
Main and P remain unchanged and unmerged. The documentation-only closure tip must
also pass its own hosted checks before the final B acceptance report. Its exact
identity and run are retained in local closure receipts and PR check history.
The latest pre-closure billing observation was $10.49 included compute remaining,
$0 billable Actions usage, and the unchanged $0 paid usage budget.

B delivers typed atomic reservations, actual-use reconciliation, durable queues,
eligibility/deferral, fenced leases, crash recovery, idempotent settlement and
uncertain-dispatch holds. New migrations 3/1003 preserve all prior SQL. Provider
calls remain outside transactions and monetary invocation stays disabled. No new
provider/platform dependency enters Core; Npgsql remains optional infrastructure.
Operational bounds are configurable and original subscription-first/macOS defaults
are preserved. Independence checks passed; no new package or cryptographic
algorithm was introduced and no post-quantum security is claimed.

No live inference, additional spending, production/reference database mutation,
credential change, merge or public release occurred. **Milestone C has not started
and must not start under this session.** Later performance/retention, unattended
operation, external database deployments and preventive monetary controls retain
explicit limitations. [Criterion-to-evidence acceptance](verification/milestone-b.md)
· [Exact approval ledger](verification/milestone-b-integrity.md)
· [Implementation and ADR 0021](implementation/milestone-b.md)

Documentation coverage: README, roadmap, changelog, context/index, B implementation
and verification, overview/current/target/queue/schema diagrams, database security,
configuration, installation, migration guidance, troubleshooting, ADR 0021 and status
extensions to ADRs 0004/0012/0014/0019. ADRs 0013/0016/0018/0020, default profile,
provider architecture, startup scripts, licensing and notices were reviewed.
Raw logs remain local. Earlier sections below retain their historical scope.

## Historical B approval checkpoint, 3 December 2026

P closure commit `bda2994d386031d83e3162023910827a366a06e2` passed its own
[hosted run](https://github.com/Confluxor/confluxor/actions/runs/47163642452):
656 passed, zero failed, 12 scoped platform skips, all nine jobs successful.
The test-merge parents and exact tree matched that closure candidate. The private
[P draft PR](https://github.com/Confluxor/confluxor/pull/1) remains unmerged; main
is unchanged. Included Actions capacity was verified before both P runs. The
existing $0 paid budget was unchanged. Remote integrity App activation still fails
before evaluation and remains H's previously documented operator gate.

B began only after that result on `milestone/b-accounting-scheduling-20261203`.
The candidate implements atomic typed capacity/reservation accounting, durable
queue/eligibility, fenced leases, pre-dispatch deferral, crash recovery, append-only
idempotent settlement and an existing-coordinator handoff. New migrations 3/1003
share identity-neutral DDL and preserve prior SQL. Nine solution projects build
with exit 0 and zero warnings/errors. Local evidence is 405 offline plus 18 disposable
PostgreSQL checks passed; zero final failures/skips. No protected test failed.
[Implementation](implementation/milestone-b.md) · [Detailed evidence](verification/milestone-b.md)

B is not accepted, committed or pushed. One exact protected-test review patch
remains unapplied and awaits operator approval:
`a322c45e900c3e2468a384e5883804d42e6293ec7ea60c24decf5632029eec2e`,
under local `diagnostics/b-migration-protected-review-20261203T173700Z/`.
It extends two catalog expectations and preserves the A live harness's original
migration authority. The 87-test persistence and 15-test P.2 suites, full regression,
B hosted matrix and publication await that approval. Do not treat earlier P approval
as approval for these new changes. No production/database credential changes,
live inference, additional spending, merge or public release occurred.

Architecture: ADR 0021 records the single-lock correctness-first adapter and its
throughput/retention limitations. No new provider/platform dependency enters Core;
Npgsql remains optional infrastructure. All new operational bounds are explicit;
subscription-first/macOS defaults are unchanged. Independence check passed. No
new packages or cryptographic algorithms were introduced; no PQ security is claimed.

Documentation coverage: README, roadmap, changelog, context/index, B implementation
and verification, overview/current/target/queue diagrams, database security,
configuration, installation, migration guidance, troubleshooting, and ADR 0021;
status extensions to ADRs 0004/0012/0014/0019. ADRs 0013/0016/0018/0020, default profile,
provider architecture, startup scripts and licensing/notices were reviewed and need
no behavioral change. Raw diagnostics remain local. Earlier entries below are
historical and do not override this status.


## Historical P accepted candidate and closure preparation, 3 December 2026

The published candidate `ec082d992aa674f73d1688935cdad83c95cefac1` passed all nine
[hosted verification jobs](https://github.com/Confluxor/confluxor/actions/runs/47161302133),
including six actual native architectures: 656 test executions passed, zero failed,
12 platform-specific skips. GitHub tested merge `3af733b7777906c18f93ed2e16f9967b5892786a`;
its parents and tree exactly match the expected main/candidate combination and
candidate tree. Nine solution projects built, zero compiler warnings/errors.

Authenticated billing verified $12.00 included compute remaining and an existing
$0 paid Actions budget before the run. [Private draft PR #1](https://github.com/Confluxor/confluxor/pull/1)
is unmerged. The trusted-integrity job failed before evaluation because its App
client-ID input is unavailable; operator activation remains H's existing gate,
not a local integrity PASS. No credentials or repository settings were changed.

[Criterion-to-evidence closure](verification/milestone-p-closure.md) consolidates
all P acceptance, immutable receipt hashes, actual architectures and skip boundaries.
The closure documentation commit must pass its own candidate checks before the
B branch is created from that verified tip. B implementation has not started.
Product/protected sources are unchanged; local database setup and successful suites
were reused. No live inference, purchased usage, production change or new dependency.
Original configurable defaults and optional adapter boundaries remain preserved.

Documentation coverage: README, ROADMAP, CHANGELOG, context, technical index,
installation/configuration, platform/overview/affected diagrams, governance,
P implementation, hosting/database/default-profile guidance, troubleshooting,
closure/platform/publication evidence. ADRs 0015–0020 reviewed; status references
0015/0018/0019 updated without changing their decisions. Earlier sections below
are historical checkpoints and do not override this acceptance record.


## Historical P publication review, 3 December 2026

Both existing test-purpose .NET Keychain reads passed interactively with unchanged
source and exit 0. All referenced receipt hashes match; 112/113 platform build
inputs match, with README documentation the only difference. Reuse the recorded
468 offline passes and both container scopes. Do not rerun database setup.

The historical raw audit remains exit 1 with ten differences. The approved CI
patch chain, checker and runner postimages match. The four newly reserved initial portable files now have explicit operator approval
under patch `dbdc25265e7651799e9684bcc023f65adfda2d8d11a52de2635c1ced2a5f49c8`;
current bytes and modes match. [Local exact-approval reconciliation](verification/milestone-p-local-integrity.md)
exited 0 while preserving raw historical exit 1. Existing approvals and
operator-supplied AGENTS instructions are not being resubmitted. GitHub is private and Actions enabled; the billing API lacks
read scope and the browser was signed out. Capacity remains unknown after the follow-up still contained a placeholder and
the billing tab remained signed out. The [source candidate](https://github.com/Confluxor/confluxor/commit/0b9c9d9961dc53e9c7b3334de47c05937b2ca26c) was committed and pushed to
`milestone/p-acceptance-20261203`; commit and push exited 0 and the remote ref
matched. The exact tree is `15def95b150cd1396cd280d0e417367ec90a54c2`.
Both existing workflows are PR-triggered, and no push run was created. The PR
body is prepared locally. PR creation and hosted runs remain gated on capacity;
B has not started because P is open. Any subsequent documentation-only tip must
receive the required hosted checks when the PR is opened.
[Criterion-to-evidence and exact review](verification/milestone-p-publication-readiness.md).

This session changed documentation and local diagnostics only. Product, protected
test/runner/workflow files, old approvals, failed receipts, licence
and immutable migrations are preserved. No provider/platform dependency or new
default was introduced. Original configurable defaults remain intact. The prior
Core independence check is reused against unchanged source; no coupling was added
or removed. No live inference, external spending or production operation occurred.

Documentation coverage for this update: README, ROADMAP, CHANGELOG, this context,
architecture overview/portability/three affected diagram flows, configuration,
default profile, portable hosting/database runbooks, governance, P implementation,
troubleshooting, platform/publication verification and local exact-approval
reconciliation. ADRs 0015–0020 reviewed;
no new architectural decision or ADR change. Historical verification records
remain unchanged. Diagram labels were structurally reviewed, not rendered.

<!-- BEGIN CONFLUXOR PLATFORM ACCEPTANCE -->
Platform acceptance: [current evidence](verification/platform-acceptance.md). Verified targets and outstanding native/hosted coverage are listed explicitly; the raw historical audit is retained separately from reconciled exact approvals.
<!-- END CONFLUXOR PLATFORM ACCEPTANCE -->

<!-- BEGIN CONFLUXOR P LOCAL READINESS -->

## Milestone P local integration review

The local database, TLS, environment-isolation, mounted-secret, and migration fault-recovery checks have recorded acceptance evidence. The milestone integration batch consolidates those receipts and reruns the existing offline regression. See [Milestone P readiness](verification/milestone-p-readiness.md) for current counts, integrity status and the documented acceptance review. Earlier pending lists below must be read with this newer evidence. This does not declare every platform or external deployment verified.

<!-- END CONFLUXOR P LOCAL READINESS -->


<!-- BEGIN CONFLUXOR LOCAL ACCEPTANCE 20261203 -->

## Local acceptance update - 3 December 2026

Default/custom portable PostgreSQL checks, Linux ARM64 application-container checks, and real mounted-secret connection/rotation checks now have scoped acceptance evidence. See [local portable acceptance](verification/local-portable-acceptance.md) for results, preserved failures and remaining gates. This updates earlier pending statements only for those verified scopes; full Milestone P acceptance remains incomplete.

<!-- END CONFLUXOR LOCAL ACCEPTANCE 20261203 -->


Last reconciled: **2026-12-03**, against current working files at local HEAD
`e6420443430e8880272f952968fd78b0869584ff`, including existing uncommitted work.
This is the single durable handoff for agreed direction, current status and
evidence. [ROADMAP](../ROADMAP.md) remains the delivery plan and detailed milestone
authority; no PLAN file exists. ADRs retain architectural authority, and dated
verification records retain their original scope. This record does not replace
[AGENTS](../AGENTS.md), [governance](governance.md) or exact approval manifests.

## Agreed product and boundaries

Confluxor coordinates models, agents, context and resource use under security,
financial constraints and deterministic quality gates. It is a source-available, Confluxor Public License 1.1,
provider-agnostic product targeting macOS, Linux and Windows on ARM64 and x64.
.NET 10 and PostgreSQL 17 remain the repository baseline. The Mac mini is the
reference deployment, not a hardware or operating-system requirement.

The configurable original profile prefers native macOS, local PostgreSQL,
Keychain and Codex with eligible subscription authentication. Portable defaults
disable inference. Subscriptions, additional usage credits, prepaid API credit
and direct monetary billing retain distinct meaning. Credentials, capability
evidence, model identity/version, price provenance and quota must be explicit
where needed; never invent values or silently select a paid fallback.

Native tool-free inference, orchestrator-managed agents and delegated agents are
separate mechanisms within the existing two execution modes. Native requests
may omit agent workspace, sandbox and reasoning fields. Codex is the implemented
delegated adapter, with historical direct live evidence; strict coordinated
dispatch remains denied. OpenAI, Anthropic, Gemini, Bedrock, Ergo, Azure, Vertex,
Ollama, llama.cpp, vLLM and OpenAI-compatible endpoints are planned,
capability-dependent adapter categories, not an implemented support list.

Keep stable boundaries for persistence, scheduling, credentials, providers,
execution/containment, context, deterministic verification, routing,
review/escalation, accounting and observability. Concrete providers and platform
APIs stay outside Core. Use the existing typed deployment/configuration profiles,
purpose-bound credentials and validated database identity/lineage design.
[Boundary matrix](architecture/overview.md#stable-end-state-boundaries) ·
[Current and target diagrams](architecture/diagrams.md#current-implementation)

Local repository context and reviewed execution history come first. AWS Context
and MCP are optional. Retrieved data is untrusted and only verified, reviewed
outcomes may enter trusted knowledge. No automatic repository or trace upload is
authorised. Preserve separate production/test databases, roles and credentials,
verified TLS and SCRAM remotely, and loopback-only plaintext.

ADR 0020 is accepted direction, with implementation/readiness verification still
pending. Preserve maintained standard cryptography, versioned algorithm-independent
formats where owned, capability detection, rotation/migration, downgrade prevention
and fail-closed mandatory policy. H includes the CBOM, vulnerable public-key
inventory, harvest-now/decrypt-later assessment, ML-KEM/ML-DSA/SLH-DSA and hybrid TLS
assessment, policy checks and migration procedures. Compatible classical modes
remain allowed unless deployment policy requires stronger support. Immutable
test/migration hashes remain unchanged; no post-quantum security claim is made.

## Milestones and next actions

| Work | What exists and evidence | Remaining gate / next action |
| --- | --- | --- |
| Foundation and A | Registry, policy, budget preflight, coordinator and PostgreSQL repositories; A accepted on legacy test only on 2026-12-02. | Preserve accepted behaviour. Production remains unmigrated; clean-install, unattended credentials and ambiguous-commit recovery have separate limits. |
| Integrity → internal rebrand → onboarding | Local guardrails and approved mechanical rename are present, with current Confluxor solution/project paths and README onboarding. | Do not reset completed work. Retain historical and persisted compatibility names. Remote enforcement belongs to H. |
| P and retrospective A audit | Recorded coupling audit; native fixture without mandatory agent fields; typed configuration, purpose-bound credentials, portable identity and container definitions. | Landed on main per the operator. Preserve the scope and provenance of the closure record above. |
| P.2 recovery and final local governance | Four recovered files and approved runner/integrity/CI changes are present; isolated and later local offline logs exist. | Preserve evidence-reconstructed classification, immutable approval artifacts and missing final-integrity/exit-code evidence. Do not reapply or re-request granted approvals. |
| B | Landed on main per the operator. Historical acceptance records 507 offline, 18 local database groups, 890 hosted passes and 12 scoped skips. | Monetary dispatch remains blocked. |
| C | Candidate loopback chat adapter, host command, B scheduling composition and synthetic tests. | Execute deferred checks, review protected inputs at merge, and separately authorise runtime acceptance. |
| D | Private draft for local context and reviewed knowledge. | Run offline and platform acceptance, compare representative tasks, and review protected additions at merge. |
| E | Private draft for managed snapshot text reads and fixed synthetic execution. Existing strict Codex gate retained. | Run deferred synthetic and regression checks, review protected inputs at merge, and require containment evidence before broader activation. |
| F | Private draft for advisory routing and synthetic multi-agent coordination with independent checks and review hold. | Run deferred verification, review protected inputs at merge, and establish evidence for runtime integration. |
| G | Private loopback management and queue-check draft. Default worker remains heartbeat. | Offline acceptance, protected review, supervisor lifecycle and credential verification, trusted work resolver. |
| H | Private draft with an offline release evidence guard, queue fixtures, recovery runbooks and source-level cryptographic/licence inventories. | Execution evidence, exact protected review, private activation rehearsal and explicit release approval. [H receipt](verification/milestone-h.md) |
| I | Private draft for scoped G observations, typed execution/accounting/quality projection, drift and alert transitions. | Deferred build, regression and exact protected review. Trusted B/F runtime composition, durable history, alert delivery, backend selection and reference measurements remain open. [I receipt](verification/milestone-i.md) |

Historical P-era work order, superseded by the current status above:

1. Consolidate post-recovery evidence against an operator-trusted base, exact
   approved changes and current bytes. Record actual command exit codes, named
   suite counts, modes and immutable hashes separately; do not infer integrity
   acceptance from passing tests or reverse-patch applicability.
2. Finish P's separately authorised portable PostgreSQL acceptance on fresh
   Confluxor and custom identities, including runtime transactions, privilege
   denial, replay/rollback/reconciliation and remote verified TLS/SCRAM.
3. Validate ARM64/x64 container build/runtime and mounted-secret behaviour, the
   new .NET Keychain reader, and each native OS/architecture target. Existing
   interactive operator Keychain evidence does not establish the new reader or
   unattended service access. Record unavailable targets explicitly.
4. Proceed through B–H after their dependency gates, then I. Telemetry contracts
   may be designed earlier; selecting an integrated observability backend requires
   an actual ADR, not a presumed choice.

[Portable database runbook](deployment/portable-postgresql.md) ·
[Hosting and platform matrix](deployment/portable-hosting.md) ·
[Retrospective audit](implementation/milestone-p.md#retrospective-audit)

## Recovery and governance evidence

The user explicitly granted **both** source restoration and the proposed runner
patch. A later local approval record,
`diagnostics/recovery-acceptance-20261203-114042-approvals.json`, additionally
records exact portable-integrity and portable-CI approval. It explicitly excludes
additional protected changes, database provisioning, container execution and
remote CI execution. These are local approvals, not remote merge approvals.

Read-only comparison during this reconciliation found:

| Artifact | Current state |
| --- | --- |
| `tools/ConfluxorHost/DeploymentConfiguration.cs` | Matches EXACT_VERIFIED recovery SHA-256 `64319d644df9105077f7c23eba2d20451e65c736b5f5b752346551cbec2a16cf`. |
| `tools/ConfluxorHost/HostComposition.cs` | Matches EXACT_VERIFIED recovery SHA-256 `2f1f87c65d230d051505cb6a7617bab3496024fda94458efd23fb29a3aa32924`. |
| `tools/ConfluxorHost/DatabaseCredentials.cs` | Matches EXACT_VERIFIED recovery SHA-256 `ef7d3f909a45d68ab6134bd95e7f48e99f0e72cf147a3752e4e2b32aaba3d212`. |
| `tools/ConfluxorHost/tests/MilestoneP2Checks.cs` | Matches EVIDENCE_RECONSTRUCTED SHA-256 `cb914e3f8d14f59b95702e5b7845626ceb2d01aa4e077cfa060261fef9259bce`. Matching the reconstruction does not independently prove the original final suite bytes. |
| Runner patch | Approved patch SHA-256 `2760e71691206c63a3deaf7ce653d0f44640a795b70f58ad3111c2d112e0b0b1` matches; all eight current files matched manifest postimages before this documentation diff. |
| Portable integrity patch | Approved SHA-256 `41b43a8c5c51d90567fac515e1c8b2092c40062dcfac62ff1f4a777b6173f486`; current evaluator blob `6bed444174c88c36451f895557ce440666e6e05b` matches the proposed identity; reverse applicability check exited 0. |
| Portable CI patch | Approved SHA-256 `820a17f21dacb8e4ed21a68c664064b2887e13fc401039fac8e6e64d71bbdc4a`; current workflow blob `2b04f43182ecb56be3d786a46d56abf919ccc51f` matches the proposed identity; reverse applicability check exited 0. |

The runner patch, approval manifest and REVIEW.md remain unchanged under
`diagnostics/source-recovery/protected/`; reconstructed hashes and provenance
remain under `diagnostics/source-recovery/reconstructed/`. The latest supplied
recovery report checked 229 original files: 227 unchanged, authorised concurrent
AGENTS.md and ROADMAP.md edits, zero unexpected changes. The earlier saved
recovery summary reported its own unchanged starting-state comparison. These
are historical snapshots, not a new whole-checkout integrity assertion.

The correction uses `tools/ConfluxorHost/projects/PortableEntryPoint.csproj`
and disposable outputs for the two Python runners. Never recommend SDK
conversion against checkout source. The earlier deletion mechanism was not
independently confirmed. The separate database CLI and container publish path
retain their documented file-based entry points; the isolated runner result
does not certify those paths.

## Evidence ledger and limits

| Evidence / provenance | Recorded result and scope |
| --- | --- |
| [Milestone A final](verification/milestone-a-final.md), 2026-12-02 | Nine solution projects, zero compiler warnings/errors; 392 offline passes. Operator live run: 48 security checks and 11 persistence groups passed, zero failures/skips, live/logging exit 0. Legacy test migrations 1 and 2 only; production metadata preserved. |
| [Foundation](verification/orchestrix-foundation.md), 2026-12-03 | 392 existing plus 30 governance = 422 historical offline passes. Local integrity and Core checks passed at that checkpoint. Not a current recovered-tree baseline. |
| [P](verification/milestone-p.md) and [P.2](verification/milestone-p2.md), 2026-12-03 | Historical offline results and exact commands remain in those records: P reported 447 passes; P.2 reported 447 existing plus 18 new. These preceded recovery and retain their original byte-provenance limitations. Static Compose validation did not run a container. |
| Isolated recovery REVIEW.md | ARM64 macOS, SDK 10.0.404; seven final successful builds of four distinct SDK projects, zero warnings/errors; 43 cases (25 P, 15 P.2, 3 runner-safety), zero failures/skips and recorded exit 0. Disposable checkout only; no full-product or live acceptance claim. |
| Later `diagnostics/recovery-acceptance-20261203-114042-*.log` captures | Offline-regression log reports nine solution build outputs, zero warnings/errors, 231 application, 87 persistence and 74 script passes, zero failures/skips, and both legacy migration hashes verified. Separate governance, P, P.2, schema and runner-safety logs report 30, 25, 15, 3 and 3 passes respectively. Architecture log reports the Core check passed. Four profile logs report static validation, including disabled reference Codex. |
| Missing consolidated acceptance | The later log captures report successful summaries but do not store each outer process exit code or a final current trusted-base Git integrity verdict. No new pass gate or combined total is inferred. Recover that evidence or perform separately scoped follow-up verification. |

The isolated run initially failed two mounted-credential cases beneath
world-writable `/private/tmp`; the same source, assertions and patch passed
under the native private temporary base. No independent final original P.2 suite
hash was found. Do not combine the 43 isolated cases with 422 offline, 48 live
security or 11 live persistence historical counts into a new baseline.

## Reconciled decisions and unresolved details

| Apparent conflict | Resolution |
| --- | --- |
| Earlier subscription-first and Mac-only wording | ADRs 0015/0016 preserve those reference preferences while making providers, hardware and host adapters optional/configurable. Required security and financial controls still apply everywhere. |
| Foundation reports say the source rename is pending | The recorded exact rebrand approval and commit `1365ce3` are newer. Solution/projects use Confluxor. Historical commands and deliberate legacy identities remain; `EngineeringOrchestrator.DatabaseMigrator` is also still present in the CLI source and is not silently renamed by this docs task. |
| Original P record cannot activate alternative identities | ADR 0019 and P.2 implement explicit `portableV1` for fresh targets. Existing legacy deployments retain their own names, markers and migration history. Live portable acceptance is still missing. |
| Recovery and P.2 reviews ask for approval | Later explicit approvals supersede those historical requests. Hash/postimage comparisons establish application. Keep protected evidence unchanged and link current status here. |
| Local protection versus GitHub activation | Local integrity/CI patches are present. Hosted execution and publisher-bound remote merge enforcement are not established; H retains all release enforcement criteria. |
| Earlier README demanded many inline diagrams | Current AGENTS and foundation direction require concise onboarding with detailed linked diagrams. Keep meaningful diagrams in the architecture catalogue. |
| `observability` schema versus observability platform | Existing typed lifecycle, completion and quota tables are evidence storage. G's basic UI and final I's integrated platform are separate planned deliverables. |
| Observability selection and thresholds | No backend-selection ADR exists. Grafana, OpenObserve and Prometheus remain candidates. Retention, sample minima, thresholds, alert delivery deadlines and Mac mini resource budgets must be explicitly agreed before acceptance runs. |
| Cryptographic direction versus verified security | ADR 0020 and existing AGENTS/ROADMAP requirements remain intact. PQ/hybrid capability and end-to-end compatibility are unverified. Immutable integrity hashes are not migration targets. |

Licensing and attribution remain unchanged. The resolved dependency inventory
is historical; actual container/self-contained release artifacts, upstream notices
and redistribution obligations need review before release. Cross-platform runtime,
Windows credential-store support, Linux mounted-file enforcement, unattended
credentials, same-user isolation and clean-install provisioning remain open.
The original default behaviour is preserved in configuration; no runtime default,
provider/platform dependency or production code is changed by this patch.
Recorded independence checks passed only in their stated offline scope.

## Latest documentation reconciliation

This update adds final I requirements, repairs roadmap/audit navigation, labels
current and target diagrams, aligns provider planning and records applied recovery
and governance decisions. Historical evidence and all protected source/test/CI,
licensing and migration artifacts are preserved. No new architecture backend,
provider contract, database lineage or cryptographic algorithm was selected.

The session only inspected local files and prepared an in-memory unified diff.
No repository files were written, builds/tests or SDK conversion executed,
providers contacted, credentials retrieved, databases mutated, infrastructure
provisioned, commits/pushes made or external spending incurred. Build/test exit
codes and compiler/test counts for this session are **not run / not assessed**.
Read-only documentation validation checked 689 local link/fragment occurrences
across the 92 proposed repository Markdown files with no unresolved targets.
The in-memory diff passed `git apply --check --whitespace=error-all` (exit 0).
Current documentation bytes still match the files read at the start; no patch was
applied. Mermaid blocks were structurally reviewed, not rendered or certified by
a parser. These checks are not product tests or milestone acceptance.

## Documentation coverage

The residual V06 coverage includes the current enforcement map, receipt and shutdown diagrams, cryptographic inventory, ADR 0046, recovery and troubleshooting. The qualification ledger distinguishes approved post-images, unapplied proposals, managed execution and native/independent acceptance. [Residual V06 evidence](verification/v06-residual-closure.md)

For the DOCS draft use the [per-file coverage ledger](team-platform/document-coverage.json).
The reconciliation tables below describe prior documentation checkpoints.
The [current architecture diagrams](architecture/diagrams.md#planned-end-state)
supersede the older root concept image for pilot execution and approval.
T05 owns checking that the publisher can only open the exact approved draft
and has no merge/deploy grant. The [governance guidance](governance.md#team-platform-acceptance)
also supersedes the old closure-pending wording in the protected
[platform acceptance summary](verification/platform-acceptance.md).
Integration reviewers should use exact P/B closure records and verify C–I
against their own integrated revisions.

H updates the roadmap, changelog, README, context, technical index, architecture
overview and diagram catalogue, governance proposal, troubleshooting, hosting
and notices. New records cover H implementation, recovery and transport
inventories and the draft receipt. ADRs 0016, 0017, 0020, 0021 and 0023 govern
the proposed scope and retain their decisions. [H implementation](implementation/milestone-h.md)

The inventory includes all 91 current non-generated repository Markdown files,
including untracked documentation, plus this new context: 36 existing files
updated, 55 unchanged with reasons, one context added. There is one applicable
AGENTS.md and no PLAN or alternative durable context document. All 20 ADRs were
reviewed; ADR 0020 is preserved. JSON deployment examples and source entry points
were inspected as evidence and are unchanged. U = updated in this proposed diff;
R = unchanged with the stated reason. Open acceptance items are unresolved as
listed above, not silently treated as completed documentation.

| File | Result | Reason |
| --- | --- | --- |
| `AGENTS.md` | U | Canonical handoff and preserved milestone order. |
| `CHANGELOG.md` | U | Documentation reconciliation and applied rebrand status. |
| `CONTRIBUTING.md` | U | Canonical context in contributor entry points. |
| `README.md` | U | Product intent, safe onboarding and current/target navigation. |
| `ROADMAP.md` | U | Applied foundation/P status, restored audit anchor and final I criteria. |
| `SECURITY.md` | U | Crypto and planned telemetry boundaries without new authority. |
| `THIRD-PARTY-NOTICES.md` | R | Existing attribution inventory preserved; release-artifact obligations remain open. |
| `docs/README.md` | U | Canonical index, historical scope and final observability. |
| `docs/adr/0001-dotnet-and-postgresql.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0002-subscription-first-providers.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0003-codex-discovery-and-execution.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0004-quota-and-cost-accounting.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0005-security-and-spending.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0006-provider-independent-context.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0007-evidence-based-routing.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0008-explicit-tool-authorisation.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0009-context-orchestration.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0010-execution-modes.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0011-provider-registry.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0012-budget-policy.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0013-execution-coordinator.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0014-postgresql-persistence.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0015-hardware-and-platform-independence.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0016-opinionated-defaults-and-architectural-independence.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0017-protected-test-integrity.md` | U | Local application versus H remote enforcement. |
| `docs/adr/0018-portable-composition-and-database-lineage.md` | U | Applied recovery reference; original decisions retained. |
| `docs/adr/0019-fresh-portable-postgresql-lineage.md` | R | Existing decision retained; current applicability and supersession reviewed. |
| `docs/adr/0020-cryptographic-agility-and-post-quantum-readiness.md` | R | Accepted crypto requirements preserved verbatim; verification pending. |
| `docs/architecture/database-security.md` | U | Legacy/live versus portable scope and crypto reference. |
| `docs/architecture/diagrams.md` | U | Current/target flows, final I and mounted-secret status. |
| `docs/architecture/overview.md` | U | Stable boundaries, ADR 0020 and future capabilities. |
| `docs/architecture/platform-portability.md` | U | Recorded evidence and remaining platform gates. |
| `docs/architecture/providers.md` | U | Planned categories and explicit capability/accounting evidence. |
| `docs/configuration.md` | U | Preserved typed schema; explicit future data and telemetry requirements. |
| `docs/deployment/default-profile.md` | U | Preserved default plus planned resource measurements. |
| `docs/deployment/confluxor-identifier-transition.md` | U | Applied source rename; legacy compatibility and conditional folder move. |
| `docs/deployment/portable-hosting.md` | U | Applied CI integration and planned observability operations. |
| `docs/deployment/portable-postgresql.md` | U | Open live gates and distinct database CLI build scope. |
| `docs/getting-started.md` | U | Canonical status entry point. |
| `docs/governance.md` | U | Granted/applied patches versus missing final/remote acceptance. |
| `docs/implementation/01-environment.md` | R | Detailed historical phase contract retained; current status lives here. |
| `docs/implementation/02-authentication.md` | R | Detailed historical phase contract retained; current status lives here. |
| `docs/implementation/03-discovery.md` | R | Detailed historical phase contract retained; current status lives here. |
| `docs/implementation/04-codex-adapter.md` | U | Historical scope and later direct/coordinated evidence. |
| `docs/implementation/05-documentation.md` | R | Detailed historical phase contract retained; current status lives here. |
| `docs/implementation/06-live-verification.md` | R | Detailed historical phase contract retained; current status lives here. |
| `docs/implementation/07.1-execution-contracts.md` | R | Detailed historical phase contract retained; current status lives here. |
| `docs/implementation/07.2-provider-registry.md` | R | Detailed historical phase contract retained; current status lives here. |
| `docs/implementation/07.3-execution-policy.md` | R | Detailed historical phase contract retained; current status lives here. |
| `docs/implementation/07.4-budget-policy.md` | R | Detailed historical phase contract retained; current status lives here. |
| `docs/implementation/07.5-execution-coordinator.md` | R | Detailed historical phase contract retained; current status lives here. |
| `docs/implementation/07.6-codex-coordinator.md` | R | Detailed historical phase contract retained; current status lives here. |
| `docs/implementation/07.7.2-policy-clarification.md` | R | Detailed historical phase contract retained; current status lives here. |
| `docs/implementation/08-milestone-a.md` | R | Detailed historical phase contract retained; current status lives here. |
| `docs/implementation/08.1-persistence-contracts.md` | U | Historical namespaces/Phase 9 and current A/B/P mapping. |
| `docs/implementation/08.2-database-security.md` | R | Detailed historical phase contract retained; current status lives here. |
| `docs/implementation/08.3.1-npgsql-infrastructure.md` | U | Historical identity/verification scope. |
| `docs/implementation/08.3.2-migration-infrastructure.md` | U | Current source location and separate lineage reference. |
| `docs/implementation/08.3.3-initial-schemas.md` | U | Historical clean-target plan versus accepted legacy test. |
| `docs/implementation/08.3.4-live-verification.md` | U | Subsequent A acceptance without portable claims. |
| `docs/implementation/milestone-p.md` | U | Applied recovery/governance and remaining P gates. |
| `docs/installation.md` | U | SDK-project runner guidance; verification remains separate. |
| `docs/providers/codex.md` | U | Eligible subscription scope and explicit funding. |
| `docs/troubleshooting.md` | U | Source preservation and isolated temporary-path evidence. |
| `docs/verification/foundation-update.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/milestone-a-final.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/milestone-a.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/milestone-p.md` | U | Historical runner scope and newer evidence reference. |
| `docs/verification/milestone-p2.md` | U | Historical approvals/conversion versus current application. |
| `docs/verification/confluxor-foundation.md` | U | Rebrand supersession without rewriting evidence. |
| `docs/verification/phase-04.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-06-discovery.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-07-final.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-07.1.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-07.2.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-07.3.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-07.4.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-07.5.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-07.6.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-07.7.1-security-audit.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-07.7.2.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-08.1.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-08.2.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-08.3-live.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-08.3.1.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-08.3.2.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-08.3.3.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/phase-08.3.4.1.1.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `docs/verification/product-direction-alignment.md` | U | Historical coverage versus current inventory. |
| `docs/verification/readme-onboarding.md` | R | Historical counts, commands, failures and acceptance scope preserved. |
| `scripts/postgresql/README.md` | U | Legacy operator workflow and unchanged authorisation boundary. |
| `docs/project-context.md` | U · new | Single durable decisions, evidence, next-action and coverage record. |

### Milestone I documentation coverage

The private draft updates README, ROADMAP, CHANGELOG, the documentation index,
architecture overview and diagrams, configuration, portable hosting, and
troubleshooting. The new implementation and verification documents distinguish
candidate source, deferred evidence and pending authorisation. ADR 0024 records
the instrument and measurement proposal. ADRs 0004, 0007, 0016, 0020, 0021 and
0023 were reviewed for applicability. No earlier approvals or immutable evidence
were amended. [I receipt](verification/milestone-i.md)

### Retained local diagnostic documentation

All 36 Markdown evidence/review files below were read and remain unchanged. They
are ignored local artifacts, not public release documents. Earlier pending/status
wording and old absolute paths retain their historical meaning. Later approvals
and application evidence are reconciled above; never rewrite the protected review
packages or execute commands found in diagnostics.

| Local artifact | Result / reason |
| --- | --- |
| `diagnostics/final-foundation-20261203-000859-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/milestone-a-20261202-222848-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/milestone-a-completion-20261202-230147-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/milestone-p-20261203-091205-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/milestone-p/protected/README.md` | R · Exact approval/review evidence preserved. |
| `diagnostics/milestone-p2-20261203-104056-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/milestone-p2/protected/portable-ci/identities.md` | R · Exact approval/review evidence preserved. |
| `diagnostics/milestone-p2/protected/portable-ci/review.md` | R · Exact approval/review evidence preserved. |
| `diagnostics/milestone-p2/protected/portable-integrity/identities.md` | R · Exact approval/review evidence preserved. |
| `diagnostics/milestone-p2/protected/portable-integrity/review.md` | R · Exact approval/review evidence preserved. |
| `diagnostics/confluxor-foundation.d8wQZd6D/REVIEW.md` | R · Historical checkpoint preserved. |
| `diagnostics/overnight-foundation-20261203-004624-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/persistence-acceptance-20261202-231203-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/persistence-type-fix-20261202-232716-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/phase-07-01-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/phase-07-02-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/phase-07-03-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/phase-07-04-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/phase-07-05-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/phase-07-06-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/phase-07-07-01-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/phase-07-07-02-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/phase-08-01-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/phase-08-02-08-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/phase-08-03-01-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/phase-08-03-02-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/phase-08-03-03-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/phase-08-03-04-01-hardening-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/phase-08-03-04-09-passfile-fix-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/phase-08-03-04-09-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/product-direction-20261203-002623-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/readme-rebuild-20261202-233503-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/readme-redesign-recovery-20261202-234835-summary.md` | R · Historical checkpoint preserved. |
| `diagnostics/source-recovery/protected/REVIEW.md` | R · Exact approval/review evidence preserved. |
| `diagnostics/source-recovery/reconstructed/RECOVERY-EVIDENCE.md` | R · Recovery provenance preserved. |
| `diagnostics/source-recovery/recovery-summary.md` | R · Recovery provenance preserved. |

## T07 offline rehearsal checkpoint

The review-only pilot planner, optional stop controls and isolated PostgreSQL recovery
journey passed integrated offline checks (17 wrapper tests; 36 control and 35 journey
checks, plus source revision compatibility). Cumulative regression: 416 passed,
15 projects, 2 existing warnings in the final incremental build, no errors. The real GitHub adapter exposed a
reflection-dependent revision hash; generated metadata preserves the exact original
bytes/digest. [Commands, failures and limits](verification/t07-pilot.md).

The package never provisions or loads secrets. All eleven live readiness gates remain
open, including production engineering composition and remote ingress implementation.
T07 offline acceptance does not establish production deployment acceptance. No live
inference or spending occurred. Existing product approval/financial boundaries remain
active; private governance still requires strict restoration before release.

## Current continuation: T08

T07 integrated at `a8554611bd68c4ec48938707aa3c3bc109d9e01b`; feature and remote main
matched, clean working tree, remote verification workflows disabled. T08 is now being
implemented on `feature/t08-outcome-reporting`. It adds optional rebuildable reporting,
explicit human outcomes, disclosure controls and client parity; it must not become
execution authority or a second ledger. [Decision](adr/0034-rebuildable-outcome-reporting.md)
records metric, attribution, retention and fixed-release disclosure choices.

## T08 acceptance and final handoff preparation

Mandatory scoped T08 acceptance passed on the current candidate: reporting runner
exit 0 (10 wrapper tests; 24 Core scenarios, 64 server/aggregate checks, 33 client
checks, 50 PostgreSQL reporting assertions and 14 browser checks separately counted).
Final cumulative regression: 416 passed, 15 projects, 2 existing warnings, 0 errors.
Affected existing clients and exact approval catalog regression passed. Integration
is the remaining routine step; then stop at the pre-release boundary per the latest
operator instruction. Do not activate CI or restore strict governance yet.

[Complete evidence and failed-check ledger](verification/t08-outcomes.md) ·
[Consolidated readiness and open release/deployment gates](verification/v1-readiness.md).
No live inference or external spending occurred. Existing product controls and all
historical SQL hashes remain unchanged. New reporting is optional and provider-neutral.

Documentation coverage: README, ROADMAP, CHANGELOG, configuration, CLI guidance,
architecture overview/diagrams/cryptographic inventory, troubleshooting, private V1
progress, T07 integration receipt, T08 implementation/verification, ADR 0034, reporting
configuration and V1 readiness were reviewed or updated. Canonical supplied target
assets remain unchanged; historical acceptance remains scoped to its recorded revision.


### T08 final integration

Accepted source `f5a9bd9e785335dd48d9ae89d8ac249a8fddab32` is integrated in private
main without rewriting history. Feature/main push and remote verification exited 0;
all three verification workflows remained disabled. No inference, external spending,
production action or public release occurred. Consolidated V1 readiness is complete;
stop at this boundary with the listed release/deployment gates still open.

V04 implementation `402e790313271e1e26858ee162f358eab4ce0a7a` remains a private candidate. The exact-revision run passed 50 of 58 applicable suites. Six PostgreSQL and two browser suites stopped at native setup. The [candidate receipt](verification/v04-runtime-acceptance.md) and [29 updated requirement records](audit/v1-requirements-matrix.csv) govern handoff.

V05 candidate work is stacked over V04.1. The 37-row crosswalk and execution ledger cover trust, scoped workspace authority, UTC dispatch fencing, unknown exposure, operator recovery, exact drafts and diagnostic redaction. Architecture review included ADRs 0016, 0020, 0021, 0031 and 0038–0041. The authentication and funding choices remain configurable. [V05 status](implementation/milestone-v05.md) · [Execution ledger](implementation/v04-1-v05-ledger.md)

V04.1 and V05 are integrated for private development. Mandatory performance qualification and complete exact-revision V05 cumulative qualification remain outstanding before public release. [Owner disposition and revision-specific evidence](verification/overnight-performance.md#v05-private-integration-decision)

## Historical V11 conditional roadmap decision

On 8 December 2026, the owner approved V11, Extended Independent
Cybersecurity Assurance, as a conditional milestone normally
following public V1.

ChatGPT recommended evaluating OpenAI Daybreak after authorised
Confluxor regression and security verification encountered a
Codex cybersecurity restriction.

The application is postponed until the owner obtains the required
hardware security key. Approval and availability remain external
dependencies and are not assumed.

V11 may be brought forward if appropriate access becomes available.
It does not modify the 248 canonical V1 requirements, existing
acceptance contracts or private integration authority.

The assessment capability does not constitute independent
certification or official OpenAI endorsement.

This plan was superseded when the owner confirmed Daybreak access and selected
mandatory independent cybersecurity assurance as the final milestone before
public V1. Under the current numbering V11 freezes the private candidate and supplies its independently
verified deterministic governance evidence. V12 assesses the complete exact
candidate and requires independent findings validation, remediation, affected
correctness and performance regression and re-verification. Both existing
custody exceptions and every unresolved Critical, High or foundational
governance finding block release. Medium and Low findings require independently
reviewed disposition. The owner gives separate explicit release authority.
The current decision changes neither the canonical inventory nor V06
dispositions. [V12 specification](../milestones/milestone-v12-execution.md)

## V06 approved mechanisms candidate

The adopted product started at `dcf70bbb828b9ea9cdd0004fffb6576071ab81de` and the approved
qualification branch remains at `d256661154c1ef012ac050afb3b926667e336571`. The
checkpoint receipts and protection approvals remain exact. The phase was
limited to private V06 source development and disposable synthetic evidence.
The candidate records the legacy migration role correction, optional transport,
privileged operation eligibility, disclosure/delivery journals and recovery
epochs. R-GOV-003 moves to implemented with independent verification outstanding. The current tally is 1 independently verified, 34 implemented with verification outstanding and 4 partial.
[Exact native workload findings](verification/v06-final-candidate.md)

Documentation coverage includes the root README status and existing onboarding
entry points, roadmap, changelog, product architecture and diagrams, deployment
settings, ADRs 0046 through 0048, enforcement map, troubleshooting and
transport/attribution inventory. The original deployment preferences and
eight independent selection axes remain configurable. New native dependencies
are optional infrastructure. Provider/platform dependencies in Core stay
outside the product boundary. Npgsql, Envoy, libcurl/OpenSSL, platform custody
and OpenSSH remain replaceable adapter dependencies. V11 and R-OBS-026 retain
their existing independent gates.

### V06 native remediation follow-up

The exact starting product is `8457a7cf3b8e8937305360e79d012862259555f0`.
Native T07 failed at reflection-dependent scratch ticket creation. The new
code preserves the v1 receipt and uses generated JSON on creation and
recovery. The archive comparison crosses snapshot schemas and requires a
separate protected fixture approval. Publication and installed verification
have narrower failure boundaries and remain open pending matched native
receipts. Four requirement dispositions remain partial. The original
reference profile is preserved. No change expands V06 into portal
administration or release. [Sources, limits and verification](verification/v06-native-closure-progress.md)

### V09.1 committed subscription reservation

An explicitly qualified route can require a persisted reservation binding independent
of its late-outcome authority. The scheduler reads back the precise dispatch and
reservation before passing it to the adapter. The subscription PostgreSQL handoff
rechecks the exact binding under current authority before transport. The dedicated
sender service identity, effective egress, real grant custody and hosted provider
requirements retain separate qualification gates.
### Issue #50 pilot qualification custody, 20 December 2026

The isolated pilot's original author output is completed and settled; its
original reviewer remains an uncertain dispatch with full unknown-usage holds.
The installed qualification deferred before provider dispatch because the
Core quarantine recognized only historical authors, although Host had already
accepted the reviewer-inclusive pinned history. The private candidate adds a
reviewer guard that requires the same-run settled author and unchanged review
holds. Pilot qualification and review-only continuation remain open pending
the exact revised runtime.
The follow-on rebind revealed one expired, no-effect `Deferred` qualification
outside the nine-entry history manifest. The Host correction treats only that
exact inert state as nonblocking; the original uncertain review and all holds
remain protected. The read-only native mixed-history regression passes at the
new candidate, while live qualification is still open.
