# V08 exact-candidate native acceptance and integration reconciliation

This record applies to private V08 candidate `3baa73ce9001ee24b9ffacfd5bd50cd9dd5b876b`
(tree `6f81a3a815f1dfedb7ddc382b901d0f47e912f5e`) and the subsequent
correction candidate identified in the private execution journal. The original
native batch is `evidence/native-final-gates/candidate-3baa73ce.../receipt-hxa_ttmg`
in the authorized private evidence directory. Its `batch.json` SHA-256 is
`106921ffa6e8649da722c057abe2a3a7d223eab1191b82647c3e8f1ad255dde0`.
The Admission, ExecutionBoundary and Recovery log digests match that manifest.
The batch exited 1; individual case success is retained independently.

## Native case dispositions

| Case | Disposition and scope |
| --- | --- |
| AT01 | Accepted at its earlier exact native revision `f6cf1c3423ce3eeda63a02923b8fd35a102f4f92`; no repeat. |
| AT02 | Accepted at `58f4a141e35ea11d019e9def3441c3be2a8bfe02`, including the separately accepted controlled manifest exercise; no repeat. |
| AT03 | Accepted at `5c1b53fb` for deterministic remote SCM, CLI disconnect, exact draft and replay; no repeat. |
| AT04 | **Accepted at `3baa73ce` for the deterministic installed portal case.** One pass marker, zero case fixture startup failures, and pinned Worker/CLI artifacts. The actual Chromium driver uses Worker served `/console`, PKCE and signed fixture identity; it proves fresh server intent, stale revision and foreign intent denial before effects, protected Build, exact approval and one reconciled draft. Real provider and deployment gates remain V09. |
| AT05 | **Accepted at `b047322c8602daa7e82d306f49c7b03f3eae72a4`.** The complete installed GitHub trigger and replay case exited 0 with one pass marker and zero failures, errors or skips. Pinned source sync, invalid-event and read-only denials, changed-revision denial, one authorized Build, concurrent and restart replay, sealed source, protected review, zero-cost settlement, tampered-policy refusal and no SCM publication effect all completed. |
| AT06 | Accepted at `57382645` for concurrent same-repository work and stale base denial; no repeat. |
| AT07 | **Accepted at `27aff207629c18961d04848fe336cbae8361ac2b` for deterministic one-host two-repository isolation.** The individually selected native case exited 0 with one pass marker and zero failures, errors or skips. Its isolated fixture had three ready Worker launches and no startup failure. After two protected candidates existed, the case denied foreign source, execution, review, candidate, candidate-review and publication-manifest reads, as well as foreign publication approval; no foreign SCM write occurred. The earlier independent `v08-cross-workspace-builds/run.log` adds cross-profile selection/source denial, separate member reservations and settlements, and cross-workspace graph/run denial. Actual EC2 tenant isolation remains V09.2. |
| AT08 | **Accepted at `4c2c964542b7d9bbf78a8a39392a28bc2b41294e` for the full deterministic parallel-author and protected-regression case.** One pass marker, exit 0, zero failures/errors/skips and no fixture startup failure. Disjoint authors, integration, protected verification, accounting, failed-regression hold release and candidate identity predicates all completed. |
| AT09 | **Accepted at `4c2c9645` for the full deterministic interruption matrix.** One pass marker, exit 0, zero failures/errors/skips and no fixture startup failure. The case includes cancellation, idempotency, authority and recovery predicates. |
| AT10 | **Accepted at `4c2c9645` for the full deterministic unauthorized-effect denial case.** One pass marker, exit 0, zero failures/errors/skips and no fixture startup failure. Host/credential/SCM containment, active network denial and no-effect predicates completed. |
| AT11 | **Accepted at `9ab7b8b7375cc9626d06c3b89be6c131e8b022d5` for the full deterministic restore and operations case.** The ledger snapshot now selects immutable settlement `observations`. One pass marker, exit 0, zero failures/errors/skips and no fixture startup failure. Restore equivalence, retained artifact custody, scratch cleanup, bounded telemetry, scoped trace, authority and denial predicates completed. |
| AT12 | Assigned to later installed/live/hosted qualification; no V08 pass claim. |

AT04 and AT07 retain separate exact tested trees. Later edits do not turn
either receipt into evidence for a newer tree. Both are accepted for their
approved deterministic predicates. The Admission suite's original overall
failure and its later AT05 failure remain intact.
AT07's accepted tree is `46b4c59e197b9bc1905505f71a92bb179d16ed19`;
its native log SHA-256 is
`39b1777dc38c3f4e3de340e7ffb0c3e88ed380233fe9af84ec9a935d4d735246`.
The complete six-case receipt is `receipt-6e2lactp` in the private
`native-final-gates/candidate-27aff207...` directory. All six log hashes
match the recorded batch manifest. The five failed bodies entered and ran;
none was skipped or reported an unhandled test error.
The later five-case receipt `receipt-qnam8xi6` is bound to tree
`b3996ccf23763813a593bb1d6a43be045648de6f`. Its AT08, AT09 and AT10
log SHA-256 values are respectively `43f338d23118bd5aca4ee83f227e35f2c92e6a471806af455963944560ce2576`,
`254e45f10d09874de2c70d3e2a088523f49daebcb2e37e45c39ed7bedfd8d783` and
`0f9aa8eb70729e4d53508e5b2faac61434bad09ebcd42776c194cece12709e7b`.
All three individual fixture summaries report the exact committed source, no
uncommitted inputs and no startup failures. Their accepted results are retained
even though AT05 and AT11 failed in the same batch.
The later `receipt-np20d0m_` is bound to tree
`333a7ff5eca22d9105b6346f31200bab2688c15a`. AT11's log SHA-256 is
`e34d8f3bd4cb97b78f929cc2979e0a84d90f5507afc0eeef5ccf41d58e33a6a6`;
its four Worker launches were ready and its fixture had no failure, startup
failure or uncommitted input. AT05's log SHA-256 is
`17a26d3b8d9b665404b264bb23b0d72c01665807a60ae6c983d63b4d887fec7f`.
All ten successful journey results remain bound to their original revisions.
The AT05-only `receipt-z2k9jry4` is bound to tree
`08ced0ce444261a35d82ef49f1d2cb77b16fc4b2`; its log SHA-256 is
`4613411689f03e6182bc4e149e39b1e0c50cf42165947e4d4929b5158cf971e1`.
That receipt proves a transport-classified failure after the first repository
read, but does not identify the socket exception. The classical source adapter
had left its socket nonblocking for subsequent TLS and HTTP reads after arming
physical writes. Its correction scopes nonblocking mode to each fenced send;
read behavior uses the blocking socket state. The registered physical-write,
withdrawal and partial-send contracts still pass. A repeated complete
source-sync and signed read-only observation exercised 100 rounds and 600 GETs
under macOS Network.framework TLS, with delayed fixture headers and bodies;
all passed. The same repeated probe also passed before the correction, so it
does not by itself prove this defect caused the native intermittence. At that checkpoint, the delayed probe did not establish native causality.
The `22481b8894d4666395466fb1feb5f2b3be1134cc` receipt
`receipt-yzjjmn_a` is bound to tree
`0e5b9691e4c8a1e43fa6436f93014e6ab3d6f4d2`; its AT05 log SHA-256 is
`77186e92fa51690d15d43bb3951a6f799d4e1be67ee6d952c88e3320712799bd`.
Its bounded marker is `io`, with the same one repository read and zero
issue-list reads as the prior `transport` failure. The categories differ, so
the old receipt alone cannot prove that its header-stage failure has the
same exception. The immediate-response deterministic fixture reproduced
the new failure before the receive correction: round 0, one repository GET,
`io-body-read` and `io-http-response-ended`. The earlier 600-GET probe had
set `delayWorkSource=true`, delaying both headers and body; removing that
delay exposed the failure without PostgreSQL or an installed Worker.
The source stream now uses the existing Worker macOS Network.framework
pending-TLS-record handling while preserving pinned TLS, per-record
physical-write authority and the original request deadline. The same
immediate-response sequence then passed 100 complete rounds and 600 GETs.
A short length-framed TLS reply was withheld after one GET with no retry.
The sanitized red/green probe observations are retained privately as
`evidence/v08-at05-fast-eof-before.json` and
`evidence/v08-at05-fast-eof-after.json`; they identify the tested parent
and exact local probe without retaining credentials or response bodies.
The five affected registered gates passed offline. At that checkpoint, AT05
still required its corrected exact-candidate native run.

The final AT05-only `receipt-pejo990s` is bound to clean commit
`b047322c8602daa7e82d306f49c7b03f3eae72a4` and tree
`298f0062d7ac5409ae82242222729650e78e4e9c`. Its log SHA-256 is
`5fa7c0bb9195052e7f69e8045f77d225fa507e1d5f4a553ebbcedcc42491f125`.
The harness records one selected and passing body, no remaining cases,
no uncommitted inputs, five ready Worker launches, no startup or fixture
failures, an empty sanitized Worker log and confirmed PostgreSQL/Worker
cleanup. Inspection of the complete test body confirms that passing reaches
all source, authorization, replay, protected verification, accounting and
no-publication assertions. AT05 is formally accepted for the deterministic
installed scope at that revision. All eleven AT01–AT11 journeys are now
accepted at their individual tested revisions.

## Requirement and contract reconciliation

Status words below distinguish accepted deterministic scope from later
live-provider and hosted qualification. The [V08 execution contract](../../milestones/milestone-v08-execution.md)
and [implementation record](../implementation/milestone-v08.md) define the
full predicates.

| Reusable boundary | V08 disposition |
| --- | --- |
| E1 identity | Preserved; scoped member, project and tenant authority exercised in AT04/07. |
| E2 ticket sources | GitHub/Jira sync retained; AT05 signed GitHub trigger and replay accepted in deterministic scope. |
| E3 admission | Server-created exact intent, CLI and portal reached; AT04 accepted. |
| E4 source selection | Multi-profile resolver and exact source policy reached; AT07 accepted in deterministic scope. |
| E5 source bytes/context | Sealed local and remote manifests, including dirty Git, retain AT01–03 evidence. |
| E6 execution/verification | Parallel authors, protected regression and effect denial accepted in AT08/10. |
| E7 scheduling/finance | Atomic holds, settlement and interruption accepted in AT07/08/09; real provider later. |
| E8 publication | Exact approval and draft reconciliation retain AT03/04/06 evidence; AT09 interruption accepted. |
| E9 recovery/operations | Interruption and restore/operations accepted in AT09/11. |
| E10 trust/containment | Policy, preimage and Docker denial accepted in AT10; target assurance later. |

| Finding | Current V08 disposition |
| --- | --- |
| A01 | Scoped identity, delegation and revocation preserved; AT04/07 accepted, hosted identity later. |
| A02 | Personal/shared project lifecycle and visibility implemented; AT07 accepted, installed onboarding later. |
| A03 | Multiple exact profiles and authorized binding implemented; AT07 accepted. |
| A04 | Concurrent repositories and tenant denials implemented; AT07 accepted, hosted isolation later. |
| A05 | Direct prompt and unified server intent exercised by AT01/04. |
| A06 | Existing GitHub/Jira import and dedup preserved; AT05 sync/trigger completion accepted. |
| A07 | Signed trigger, refusal and replay accepted in AT05. |
| A08 | Empty-cache remote acquisition and no-workstation execution retain AT03 evidence; real GitHub later. |
| A09 | Local directory and dirty Git capture retain AT01/02 evidence. |
| A10 | Distinct task, profile and source versions retain AT01–04/07/08 integrated-byte evidence. |
| A11 | Selected isolated backend and protected project check accepted in AT08/10; target executor later. |
| A12 | Parallel fan-in and dependency gates accepted in AT08. |
| A13 | General edits and conflict handling accepted in AT08/10. |
| A14 | Guarded local delivery retains AT01/02 and controlled manifest evidence. |
| A15 | Exact draft approval and reconciliation retain AT03/04/06 evidence; real PR later. |
| A16 | Effect-aware recovery/cancellation accepted in AT09; provider/hosted recovery later. |
| A17 | Programmatic containment accepted in AT10; target assurance later. |
| A18 | Attributed settlement and uncertain holds have AT06–09 evidence; real provider later. |
| A19 | Custody and restore accepted in AT11. |
| A20 | Scoped trace and pressure controls accepted in AT11; hosted observation later. |
| A21 | Unified portal creates a fresh server-authorized intent; AT04 accepted. |
| A22 | Expected task revision race denial; AT04 accepted. |
| A23 | CLI cancellation parity accepted in AT09; remote CLI later. |
| A24 | Bounded mixed backlog and member attribution have AT07/11 evidence. |
| A25 | Canonical V08 status is recorded here; repository-wide README and onboarding correction remains assigned to V10. |
| A26 | Target qualification remains V09/V09.1/V09.2/V09.3 and V11/V12; AT12 is later. |

| Decision / contract | Disposition |
| --- | --- |
| D01 | Personal/shared project and separate SCM authority implemented; AT07 accepted in deterministic scope. |
| D02 | Directory/dirty Git capture and guarded apply retain AT01/02 evidence. |
| D03 | Configured signed GitHub issue trigger accepted in AT05; Jira/manual sync retained. |
| D04 | Exact server-created run intent and replay retain AT01/04/07 evidence. |
| D05 | Governed general edits, protected builds and parallel integration accepted in AT08/10. |
| D06 | Interruption, uncertain retention and full restore accepted in AT09/11. |
| C1 | Identity, authorization and configuration reached by AT01–07. |
| C2 | Exact intent, atomic admission and state accepted by AT01/04/05/07. |
| C3 | Sealed source/workspace manifests retain AT01–03/07 evidence. |
| C4 | Parallel candidate, protected evidence and scoped trace accepted in AT08/10/11. |
| C5 | Durable effects, interruption and restore accepted in AT09/11. |
| Workstream A | Project/profile resolver implemented; AT07 accepted. |
| Workstream B | Unified clients and admission accepted in AT04/05. |
| Workstream C | Remote acquisition retains AT03 acceptance. |
| Workstream D | Local capture retains AT01/02 acceptance. |
| Workstream E | Project executor and protected check accepted in AT08/10. |
| Workstream F | Parallel fan-in and proposal controls accepted in AT08/10. |
| Workstream G | Local and remote delivery retain AT01–04/06/07 deterministic acceptance. |
| Workstream H | Recovery, finance and restore/observability accepted in AT09/11. |
| Workstream I | Exact candidate and eleven native journeys reconciled; private integration awaits owner authorization. |

All six approved V08 registrations remain present: local-source-delivery,
remote-source-delivery, admission, execution-boundary, recovery and
registration-contract. The independent registration test verifies 252 historical,
260 default and 262 total definitions, eleven journey bodies, one registry body,
and preservation of the two explicit V07 selectors. The registered
`core-dependencies` and `immutable-migrations` checks both exited 0 on the
continuation worktree. The 24 tracked paths whose names contain `readme`
are frozen: no such path differs from `main` in this V08 branch or current
worktree. No README was edited for this reconciliation.
Five new V08 links resolve. A broad relative-link probe also found the
pre-existing `confluxor-foundation.md` references in `ROADMAP.md` and
`docs/project-context.md` have no target in this tree; the historical
`orchestrix-foundation.md` remains present. This is an A25/V10 documentation
item, not a newly accepted V08 link result.

The AT04 V08 case used pinned Chromium. The admission registration also
inherits the [existing desktop/mobile WebKit portal coverage](../frontend/v06.1/verification.md)
prerequisite;
that separate existing coverage is retained at its original scope and was
not rerun by this interrupted V08 batch. Dedicated Firefox remains withdrawn.

No new provider or platform dependency or default was introduced by the
continuation corrections. Core project references remain empty; source
transport and stock execution remain Worker adapters. The original
configurable subscription-first reference profile is preserved. ADR 0016,
the V08 execution contract, project context, architecture overview and
implementation record were reviewed. A25's existing README/diagram mismatch
is deliberately recorded as a V10 gate.

## Final candidate and integration boundary

The final accepted V08 candidate is clean commit
`b047322c8602daa7e82d306f49c7b03f3eae72a4`, tree
`298f0062d7ac5409ae82242222729650e78e4e9c`, on the private
`v08-architecture-reconciliation` branch. It descends from the accepted
V07 main commit `d92fba253d40f572b744f7c01939f014d105e733`.
The final receive change is confined to the Worker transport and its
deterministic fixture. It does not change accepted AT01–04 or AT06–11
implementation paths or their test oracles. Their receipts remain bound
to their original tested revisions; no accepted journey was rerun.
The separate accepted six-file guarded delivery receipt remains intact.

Read-only inspection found the network upstream `main` at
`2a9b97c421ea59fea55d2864591268b7d8dfa373`, tree
`bb74b39d9f34af48de7d60a966585727c4ce0cab`, while this checkout's
local `main` remains `d92fba25`. The two tips share that V07 commit as
merge base. Upstream has ten independent commits affecting prospective
milestone/roadmap and website files. Six paths touched on both branches
have identical final blobs; the other 28 upstream paths do not touch
Worker, Core, CLI, V08 fixtures, governance scripts or migrations.
An isolated `git merge-tree --write-tree` completed without conflict and
produced combined tree `57e503f34b39571ba89f8ee990c46767650e884e`
for the native-tested candidate. The final documentation-only patch and
its combined integration tree are pinned separately in the private
`evidence/v08-final-acceptance-docs-manifest.json`. These are integration
projections, not commits, merges or verification receipts. Recheck the upstream tip and combined tree immediately before
any authorized integration. The private
`evidence/v08-final-remote-main-reconciliation.json` retains the path and
blob comparison without a remote URL or credentials.

AT12 remains assigned to later qualification. V09 installed reference-Mac,
V09.1 live provider/funding, V09.2 hosted EC2 and remote CLI, V09.3 defect
remediation, and V11 release-candidate qualification retain their distinct
future gates. V08 acceptance grants no live inference, spending, deployment,
publication or public-release authority.
