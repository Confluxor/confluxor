# V06 native remediation and implementation evidence

## P39 engineering graph and adapter attribution

The disposable native qualification at `773dd8317dd1` confirmed that the
post-restart graph changes consisted only of reordered resource rows. It also
confirmed that executable custody refusal retained the actor and Unavailable
outcome but was attributed to Git instead of Process.

The in-process probe built the production Worker and projected unchanged
Analyze and Build graph snapshots with reversed reservations and accounts. It
also exercised the installed Git reader's POSIX executable preflight, linked
source, indirect object store and unavailable object store using a synthetic
journal. The baseline build succeeded and the probe exited 1 with five failed
and three passed assertions. The corrected build succeeded and the probe
exited 0 with eight passed assertions. The corrected Worker and probe build
produced seven projects, four warnings and zero errors. The warnings were
existing Worker platform/package analysis and one POSIX-only probe
analysis warning. The build ran with NuGet audit enabled. The probe ran without
PostgreSQL or inference. The affected native fixtures still require exact
reverification.

The graph sorts by lease epoch and account identity before projecting visible
resource rows. The Git reader distinguishes executable verification failure
from generic Git I/O before the program can launch. The existing actor, outcome,
request and zero-admission predicates remain in the native fixture. No new
provider, platform dependency, configuration or migration was required. The
existing graph and trust-boundary diagrams continue to describe the same flows.

Starting product `8457a7cf3b8e8937305360e79d012862259555f0` has tree
`127bbd4e2ff83bc37c067772d152512ef89a55f8`. The canonical manifest was generated
with `git ls-tree -r -z --full-tree REVISION` and its SHA-256 was
`6e5a222519707e717edbff28e8efe69c9496bf75c0290d56bfc2d97c96dfb495`.
The native evidence belongs to `d256661154c1ef012ac050afb3b926667e336571`.
Its runtime setup passed and its four diagnostic workloads exited 1. Cleanup
and the original IPC allocation were confirmed. The local delivery records the
new exact product, bundle and unapplied qualification projections.

## Native findings

| Workload | Recorded result | Correction and remaining evidence |
| --- | --- | --- |
| T07 restart and restore | Initial phase exited 0. Resumed threw at `GitScratchScope.Create` before the ticket could be created. The retained and starting source used reflection-based JSON for the v1 string-array operation ticket. The driver explicitly disabled JSON reflection. The additive test reproduced the same exception at the same production call. | Use generated serialization for the existing array format at ticket creation, launch recording, launch cleanup and ticket recovery. Private handles, locks, required ownership, immutable artifact replay and bounded helper ownership are part of the same path. Rerun the complete selected native body. |
| Encrypted archive | Separate driver projects compile the predecessor's archived journey and Worker source and the current journey and Worker source. Both drivers disable JSON reflection. The first two phases used the former layout. Archive encryption, decryption, dump and restore, credential denials, migration and the runtime boundary succeeded. The current restored driver stopped at the complete fingerprint. | The current snapshot serializes a new `DraftContinuations` field even for an empty collection. The historical schema has no continuation table. Migration 1019 creates it without synthesizing rows. That explains why identical original fields can produce a different fingerprint. The retained assembly files, source/restored snapshots and database dump were deleted during fixture cleanup. Exact executed assembly hashes, full field equivalence and absence of further differences are unverified. Unapplied proposal 07 captures the full current projection on the original cluster before the dump, compares every field and its complete digest after upgrade, requires the historical claim to carry no continuation authority and preserves the independently verified old fingerprint for rollback. |
| Publication acknowledgement | All five Workers became ready. Each armed case transmitted POST and the Worker received it. The claim and receipt windows recorded 84 and 90 transaction admissions, respectively, across two proxy channels each. The observer recorded zero exact selected backend INSERT completions, zero selected COMMIT completions, zero selected idle ReadyForQuery events, and zero acknowledgement-withholding events. Both client requests timed out near six seconds. Each Worker recorded 499 and no response start. Only the pre-request empty publication rows were observed. | The exact fault boundary was never observed, so commits, reconciliation and external mutation counts in these attempts are undetermined. Remove one redundant source/plan resolution per manifest preparation while preserving accepted-candidate, fresh authority, committed policy digest and exact Git checks. Whether repeated preparation caused the native timeouts remains unverified. Rerun the unchanged two native cases, keep all 14 selector predicates, and capture exact committed acknowledgement loss and external effects. |
| Installed seed | The first four Build profiles completed. In the fifth, the fixture expected `Completed` and got `Leased` with reason `None`. The author and review stages were completed, had one claim each and confirmed terminal state. The parent verification stage had one claim and no terminal confirmation. The affected seventh Worker ran the local/local reviewed-author feedback follow-up, using the preceding local candidate approval and synthetic local qualification for both children. A separate later metered uncertainty case used launches eight and nine. The feedback run first became leased 11.221 seconds after the answer and still held the lease at 14.123 seconds after 100 polls. The regular local run first became leased at 6.785 seconds and completed at 11.051 seconds. The observer sampled Git and the configured Python launcher in the feedback Worker. | The parent was past provider completion and at local verification or candidate acceptance. The retained graph lacks exact holds, charges and the individual checkpoint or helper that delayed completion. The full closing-ledger and workflow assertions therefore remain due. Use a scoped repeatable-read PostgreSQL lease/checkpoint lookup for Build checkpoints and retain atomic acceptance. Native timing evidence is still required to confirm the reason the parent stayed leased. T07's reflection-disabled exception is established only for its separate trigger. |

The proposed archive comparison covers all persisted fields of Accounts, Jobs,
Reservations, Settlements, Clarifications, MembershipEvents, WorkSources,
DraftEvents, DraftIntents and MemberCreditEvents, plus the current
DraftContinuations collection. It compares stored authority, exact scope,
versions, amounts, ownership, answers, decisions and claim or receipt state.
The comparison reports field names and fingerprints while keeping full synthetic
records in the fixture private directory.

## Requirement dispositions

| ID | Production mechanism added | Production implementation still due |
| --- | --- | --- |
| R-GOV-001 | PostgreSQL continuation admission records a versioned actor, workspace, task/run/checkpoint seal and policy digest under the scheduling authority lock. Separate decisions cover final output disclosure. Incident policy and acknowledgement mutations journal their exact resource and input in the transaction that applies the local effect. | Complete the executable coverage mapping for all enabled effects, including administrative reconciliation, scoped operational reads and delegated adapters. Independently review rule semantics and the exact effect inventory. |
| R-GOV-002 | The direct HTTP and delegated pump paths share the same continuation admission. Scoped Build checkpoints reapply the same lease, membership and accounting predicates. Registered aggregate delivery requires its journal, and incident cancellation records an unconfirmed attempt when the sink was entered. | Add serialized effect-time grants for the remaining delegated and administrative paths, independently verify withdrawal and unavailable journals, and persist replay-safe external delivery reconciliation. |
| R-SEC-036 | Git HTTPS can use an exact per-URL SPKI pin alongside certificate and hostname validation. Git transport policy rejects strict HTTPS and all SSH transfer profiles before credential acquisition on the stock publisher. | Install a maintained Git HTTPS owner that can attest the actual selected group before protected bytes and establish a separate supported Git SSH integration. Npgsql keeps strict refusal pending a maintained same-connection pre-authentication facility. |
| R-SEC-040 | A private NTFS CMS set tracks inventory, gates its writer, stages and independently confirms each replacement, atomically advances the writer and fences normal old access. OIDC and management TLS activate from exact public bytes and PostgreSQL VerifyFull uses pinned root material directly in Npgsql. Epoch withdrawal clears the local pool and initiates Worker shutdown. | Native NTFS/custody and interrupted backend qualification are outstanding. PostgreSQL server-side login activation, authentication fencing and physical session revocation require a backend cutover command. OIDC issuer-side revocation, ingress-side TLS trust rollover and provider-specific backend activation/revocation still require concrete integration. |

R-GOV-003 retains its implemented status and separate installed two-lineage
lifecycle acceptance. No production diagnostic exception was used. The tally
remains **1 independently verified, 34 implemented with verification
outstanding, 4 partially implemented, 39 total**. A native preflight does
not transfer prior native passing credit to the new candidate.

## Independence and scope

The changes preserve the personal subscription-first default and existing
funding and provider choices. Generated JSON, workflow policy and continuation
contracts add no concrete provider or platform dependency to Core. NTFS and
OpenSSL remain in the Worker archive adapter, Git selection stays in the Git
adapter and Npgsql pooling and CA ownership stay in PostgreSQL infrastructure.
No dependency version, migration SQL or release policy changed. Native
platform qualification and installed performance under R-OBS-026 are separate
gates. The exact delivery lists managed outcomes and applicable receipts.

[Implementation](../implementation/milestone-v06.md) · [Enforcement map](../audit/v06-enforcement-map.md) · [Deployment controls](../deployment/v06-approved-mechanisms.md)

## Stock publication remediation

The adopted `b597d9fae3e1` native claim case entered the publish request and recorded 105 transaction admissions before its six-second HTTP deadline. The selector saw no matching bind or commit. The separate receipt case stopped during the run-status poll before it armed the fault. A disposable PostgreSQL 17.5 WASM wire probe then completed 105 read transactions and withheld the exact backend-confirmed claim or receipt using stock Npgsql 10.0.4 and the original proxy. Each probe observed precisely one matching Bind, INSERT, COMMIT and idle boundary and independently read the committed row.

A local stock one-path v2 source-digest benchmark used the normal Git supervisor and the qualification companion's synthetic recipient. With in-memory scheduling, the original path spent about one second per full proof. It reached the first claim in 10.3 seconds and draft confirmation in 35.0 seconds. The revised actual Kestrel publication route returned 503 in 1.8 seconds after an injected durable claim acknowledgement loss and in 4.5 seconds after an injected durable receipt acknowledgement loss. The claim retained its exact branch intent and recorded zero remote mutations. The receipt retained all four continuation stages, one branch and one draft. Reconciliation and repeated publish returned the canonical receipt on the receipt case. Withdrawal and substitution denied effects. Restoring a missing Git object after a failed proof before draft intent allowed authorized branch-only continuation without a second branch creation.

Each fast stock check reads the exact candidate and current assignment, recalculates the plan and checks the local head and source ref. It verifies only the scheduler rows needed for the approved run at the writer fence. It reuses validated source bytes for one request when Git metadata can be fingerprinted within 64 KiB. Larger readable configurations continue through normal source verification. Full Git checks still run at each durable authorization or external mutation. The PostgreSQL WASM and in-memory route probes have separate scope. Fresh installed PostgreSQL, Windows custody, remote transport and exact-candidate timing evidence are pending.

## Reference Mac qualification c42e456

Application `ce9a83c645da93c8c880f864bce311f6cab62fd6` ran with the approved disposable verification tree at `c42e456cdc779d0eb39c9b993eb62a8376658781`. PostgreSQL preflight, both publication acknowledgement-loss cases, refusal receipt, workspace delegation and installed operations evaluation passed. The eight-stage receipt has SHA-256 `fd9facf3409757c119cff82d437aaeb6031685fbd5e13318bd9ff5c6e1b50d96`.

Effect attribution stopped after publication returned 503 and reconciliation returned 200. Its fixture expected the first reconciliation to emit the event used for a later replay. Portal verification passed 834 unit, 11 runner and 20 security cases. The browser lane entered 42 of 106 cases and stopped on insufficient hover contrast. Eleven of 13 installed journeys passed and the headless journey was held. All 20 visual comparisons passed against the approved references. Cumulative verification remains outstanding.

The follow-up keeps the primary portal button's accent background on hover and records successful operational response delivery in the original workspace stream under the existing bounded database deadline. The offline transaction probe reproduced loss of completion evidence when the request token was cancelled after a full write. The installed billing case did not retain enough detail to attribute its missing event to that cause. The directory case retained a failed quality/drift assertion without its exact value. The proposed fixture preserves both simultaneous reads and distinguishes response, coverage and rendering failures. Both installed cases require fresh native evidence.
