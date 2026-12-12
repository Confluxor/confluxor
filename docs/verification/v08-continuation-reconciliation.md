# V08 interrupted native batch reconciliation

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
| AT05 | Open. At `27aff207` mapped sync returned HTTP 200 but its parsed body differed from `{more:false,unavailable:false}` at line 1075. The receipt omitted both actual booleans and source request counts, so pagination, committed availability and upstream transport cannot be distinguished. The unchanged oracle now emits bounded values; complete signed trigger still needs native execution. |
| AT06 | Accepted at `57382645` for concurrent same-repository work and stale base denial; no repeat. |
| AT07 | **Accepted at `27aff207629c18961d04848fe336cbae8361ac2b` for deterministic one-host two-repository isolation.** The individually selected native case exited 0 with one pass marker and zero failures, errors or skips. Its isolated fixture had three ready Worker launches and no startup failure. After two protected candidates existed, the case denied foreign source, execution, review, candidate, candidate-review and publication-manifest reads, as well as foreign publication approval; no foreign SCM write occurred. The earlier independent `v08-cross-workspace-builds/run.log` adds cross-profile selection/source denial, separate member reservations and settlements, and cross-workspace graph/run denial. Actual EC2 tenant isolation remains V09.2. |
| AT08 | Open. The original `42703` query was corrected before `27aff207`. The latest case reached protected regression refusal (HTTP 422 and no candidate), then found a nonzero held reservation count at line 479. The receipt omitted the count and held job roles. Parent settlement normally clears holds; a pre-settlement denial can retain a parent hold. The unchanged zero-hold oracle now emits bounded count and role classifications; exact cause and full native acceptance remain pending. |
| AT09 | Open. The latest case reached outsider CLI cancellation. The outsider lacks selected-workspace membership, so CLI preflight returns exit 5, HTTP status 0 and `workspace-denied` before a request; the fixture expected server 404. The corrected case asserts that CLI denial and separately requires direct server 404. The interruption matrix needs native continuation. |
| AT10 | Open. The latest case reached a local execution CLI exit outside the fixture's accepted set at line 469. The pinned image under `--network none` exposes inert tunnel interface names, contradicting the fixture's only-`lo` assertion. A no-active-interface and denied-egress probe passed in the exact pinned container. The latest receipt omitted CLI exit and HTTP status, so full attribution and native containment acceptance remain pending. |
| AT11 | Open. The latest case reached outsider CLI observation. The same selected-workspace preflight returned exit 5, HTTP status 0 and `workspace-denied`; the fixture expected server 404. The corrected case also retains a direct server 404 check. Restore, ledger, retention and scoped trace need native continuation. |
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

## Requirement and contract reconciliation

Status words below distinguish source implementation and scoped checks from
the still-open joined native gates. The [V08 execution contract](../../milestones/milestone-v08-execution.md)
and [implementation record](../implementation/milestone-v08.md) define the
full predicates.

| Reusable boundary | V08 disposition |
| --- | --- |
| E1 identity | Preserved; scoped member, project and tenant authority exercised in AT04/07. |
| E2 ticket sources | GitHub/Jira sync retained; AT05 signed trigger remains open. |
| E3 admission | Server-created exact intent, CLI and portal reached; AT04 accepted. |
| E4 source selection | Multi-profile resolver and exact source policy reached; AT07 accepted in deterministic scope. |
| E5 source bytes/context | Sealed local and remote manifests, including dirty Git, retain AT01–03 evidence. |
| E6 execution/verification | Parallel author and protected checks implemented with focused evidence; AT08/10 open. |
| E7 scheduling/finance | Atomic holds, settlement and uncertain exposure retained; AT07 attribution accepted, AT09 open. |
| E8 publication | Exact approval and draft reconciliation retain AT03/06/04 evidence; AT09 interruption open. |
| E9 recovery/operations | Focused custody and recovery evidence retained; AT09/11 open. |
| E10 trust/containment | Existing policy, preimage and Docker boundaries retained; AT10 open. |

| Finding | Current V08 disposition |
| --- | --- |
| A01 | Scoped identity, delegation and revocation preserved; AT04/07 accepted, hosted identity later. |
| A02 | Personal/shared project lifecycle and visibility implemented; AT07 accepted, installed onboarding later. |
| A03 | Multiple exact profiles and authorized binding implemented; AT07 accepted. |
| A04 | Concurrent repositories and tenant denials implemented; AT07 accepted, hosted isolation later. |
| A05 | Direct prompt and unified server intent exercised by AT01/04. |
| A06 | Existing GitHub/Jira import and dedup preserved; AT05 sync/trigger completion open. |
| A07 | Signed trigger implementation present; AT05 open. |
| A08 | Empty-cache remote acquisition and no-workstation execution retain AT03 evidence; real GitHub later. |
| A09 | Local directory and dirty Git capture retain AT01/02 evidence. |
| A10 | Distinct task, profile and source versions retain AT01–04 and AT07 evidence; AT08 still checks integrated bytes. |
| A11 | Selected isolated backend and real project check have scoped evidence; AT08/10 open, target executor later. |
| A12 | Parallel fan-in and dependency gates have focused evidence; AT08 open. |
| A13 | General edits and conflict handling have focused evidence; AT08/10 open. |
| A14 | Guarded local delivery retains AT01/02 and controlled manifest evidence. |
| A15 | Exact draft approval and reconciliation retain AT03/04/06 evidence; real PR later. |
| A16 | Effect-aware recovery/cancellation has scoped checks; AT09 open, provider/hosted recovery later. |
| A17 | Programmatic containment has scoped checks; AT10 open, target assurance later. |
| A18 | Attributed settlement and uncertain holds have AT06/07 and scoped checks; AT09 and real provider later. |
| A19 | Custody and restore have focused checks; AT11 open. |
| A20 | Scoped trace and pressure controls have focused checks; AT11 open, hosted observation later. |
| A21 | Unified portal creates a fresh server-authorized intent; AT04 accepted. |
| A22 | Expected task revision race denial; AT04 accepted. |
| A23 | CLI cancellation parity implemented with focused checks; AT09 open, remote CLI later. |
| A24 | Bounded mixed backlog and member attribution have focused evidence; AT07 accepted, AT11 lifecycle open. |
| A25 | Canonical V08 status is recorded here; repository-wide README and onboarding correction remains assigned to V10. |
| A26 | Target qualification remains V09/V09.1/V09.2/V09.3 and V11/V12; AT12 is later. |

| Decision / contract | Disposition |
| --- | --- |
| D01 | Personal/shared project and separate SCM authority implemented; AT07 accepted in deterministic scope. |
| D02 | Directory/dirty Git capture and guarded apply retain AT01/02 evidence. |
| D03 | Configured issue trigger implemented; AT05 open, Jira/manual sync retained. |
| D04 | Exact server-created run intent and replay retain AT01/04/07 evidence. |
| D05 | Governed general edits, protected builds and parallel integration are implemented with focused checks; AT08/10 are pending. |
| D06 | Configured custody pressure and protected/uncertain retention have scoped checks; AT09/11 are pending. |
| C1 | Identity, authorization and configuration reached by AT01–07. |
| C2 | Exact intent, atomic admission and state reached by AT01/04/07; AT05 trigger pending. |
| C3 | Sealed source/workspace manifests retain AT01–03/07 evidence. |
| C4 | Candidate/evidence contract has focused parallel checks; AT08/10/11 pending. |
| C5 | Durable effects and reconciliation have focused checks; AT09/11 pending. |
| Workstream A | Project/profile resolver implemented; AT07 accepted. |
| Workstream B | Unified clients and admission implemented; AT04 accepted, AT05 pending. |
| Workstream C | Remote acquisition retains AT03 acceptance. |
| Workstream D | Local capture retains AT01/02 acceptance. |
| Workstream E | Project executor and protected check implemented; AT08/10 pending. |
| Workstream F | Parallel fan-in and proposal controls implemented; AT08/10 pending. |
| Workstream G | Local and remote delivery retain AT01–04/06/07 deterministic acceptance. |
| Workstream H | Recovery/finance/observability implemented in scoped components; AT09/11 pending. |
| Workstream I | Exact candidate reconciliation is in progress; cannot close before AT05/08–11. |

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
