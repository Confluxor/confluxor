# V06 governance event coverage

Configured diagnostic guardrail replay denials now have a second durable route when the unique lifecycle event already exists. The operational security archive records the original request, actor, binding and attempted action in the same transaction. The closure did not introduce a stock eligible rule. Full exact-candidate and independent event coverage remain pending. [Closure evidence](../verification/v06-implementation-closure.md)

Scope is the installed Worker and its portable PostgreSQL authority. The inventory follows the management mutating and privileged-review routes, the scheduling mutations and provider effect boundaries, the optional operations APIs, and the external infrastructure authorities in the enforcement map. An observed refusal without an established identity has no actor. A masked tenant refusal carries a verified actor only in the global stream. The installed Worker never records caller-supplied policy text, issue bodies, secrets or an unverified submitted digest as approval evidence.

Migration 18/1018 adds typed attribution to the existing journal and transactional archive. The operational view retains its existing shape. The custody export projects only approved metadata fields. The row's workspace and sequence remain the durable key; the attribution request ID groups evaluations when the same request is carried through multiple commits. Policy digest and exact artifact digest differ. A prior value can be absent on first activation or when the caller has no authority to learn it.

**Covered** means the stated product path has retained attribution and evidence. **Partial** identifies the exact unresolved branch or missing test. **External** requires a separately administered authority. **Conditional** is outside the preventive journal unless the deployment makes the auxiliary policy mandatory.

| Path | Status | Concrete producer | Attribution and coverage | Focused evidence or remaining gap |
| --- | --- | --- | --- | --- |
| 01 | Covered | Management listener and shared route refusal boundary | A verified principal survives missing scope. Failed authentication has no actor. The versioned route seal covers the registered route template and method. | Native x64 exercised valid wrong-scope and unauthenticated requests, with distinct actor handling. |
| 02 | Covered | Shared protected-route refusal boundary and `WorkspaceApi.HiddenDenial` | Masked workspace denials use the global stream with no unverified target ID. Specialized handlers suppress duplicate common records when marked. | Native x64 exercised an authenticated outsider on the workspace questions route and asserted one global event. |
| 03 Membership state changes | Covered | `ChangeMembership`, `SchedulingEventProjection` | Committed actor, member, revision, previous/new status and role, and workspace. Authenticated revision conflicts remain unscoped to an unverified target. | Native membership fixture verifies invitation, acceptance, role change, disablement and a stale revision. |
| 04 | Covered | `ConfigureWorkSources`, `SetSourceMapping`, `SetTaskAssignment` | Committed connection, task when applicable, verified mapping or assignment actor, and prior/current source enablement. Process configuration records its control identity without asserting a human actor. | Prior native mapping and startup cases plus ARM64 exact-task assignment. |
| 05 | Covered | `BacklogApi`, `WorkSourceBacklog.SyncAsync` | One scoped request links committed permission and the result of each connector read. An interrupted read retains the authorized intent. Installed management requires the journal to start. | ARM64 synthetic connector read and linked outcome; prior native stale mapping refusal. |
| 06 | Covered | `ManagementOperationalConfiguration.Apply`, `RecordControlProfileAsync`, custody export | Each startup records the applied bits, provider-disablement digest and process identity. Set `ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID` to a stable operator-assigned UUID to export the immediately preceding confirmed profile for that deployment. | ARM64 restart changed controls under the same deployment identity and verified the prior bits and digest. |
| 07 | Covered | `SubmitAsync`, `EngineeringWorkflowAdmission`, shared route refusal boundary | Versioned route attribution for malformed wire requests; classified verified actor for authority, plan, stop and admission refusals. | Prior native authority denial; ARM64 malformed mode and disabled admission. |
| 08 Engineering admission and prepared work | Covered | `RegisterEngineering`, registered clarification projection | Committed registered actor, job/task/workspace, policy digest and immutable event identifier. | Native policy attribution fixture. Outcomes rejected during capacity/quote validation retain decision codes, with additional quote/manifests evidence in the accounting ledger. |
| 09 | Covered | `ClarificationApi.Mutate`, `ClarificationEvent` | Committed events retain verified actor, scope, version and kind. Conflict or denial retains the verified actor. | Native x64 verified assignment, supersession, stale supersession and an outsider answer refusal. Existing answer qualification retained. |
| 10 | Covered | `ContinueAsync` | Preflight retains attributed authority or stop denial. Accepted work uses the existing lease and dispatch boundary. | ARM64 verified an existing pending run refused after restart with dispatch stopped; earlier workspace revocation remains evidenced. |
| 11 | Covered | `CheckPrerequisitesAsync`, `Acquire`, `Recover` | A pure evaluation retains trusted registration, requester, boundary and result even when the job does not change. Existing lease and recovery evidence remains. | Native x64 verified a successful pure evaluation for a generated stage. Prior deadline and launcher evidence retained. |
| 12 | Covered | `ScheduledExecution`, scheduler acquisition, invocation watcher and receipt reconciliation | Provider capacity and financial allowance denials carry the trusted requester, policy, resource and applicable capacity scope. An authority withdrawal during invocation carries the exact dispatch. The archive links uncertain outcomes, preserved holds and terminal reconciliation to that dispatch. | Linux x64 PostgreSQL fixture confirmed a provider token limit, a member financial limit, timed membership withdrawal after actual synthetic invocation entry, restart without retry, rejection of an uncertain receipt and attributed reconciliation of a separate terminal receipt. |
| 13 | Covered | Stock trusted Git reader, scoped dispatch and provider adapter outcomes | Filesystem path refusal, Git execution unavailability and denied indirect Git storage have closed adapter codes and trusted scope. Credential and network refusal outcomes retain the same dispatch, with external outcome kept uncertain where evidence is incomplete. Managed-tool sessions, arbitrary process execution and task egress remain inactive in the stock Worker. | Installed Linux ARM64 verified filesystem, process and Git denials with archive failure injection. Linux x64 verified durable correlation from synthetic credential/network refusal outcomes. macOS ARM64 verified the existing gateway credential and loopback TLS peer guards independently. |
| 14 | Covered | Engineering cancellation scheduler mutation | A committed transition retains actor and job state. Cancellation after dispatch retains reconciliation-required state. | Native x64 forced a retained provider receipt after settlement persistence failure, restarted, and asserted dispatching to reconciliation-required with the cancelling actor. |
| 15 | Covered | Workspace and team credit routes, accounting projector | Member credit changes retain the exact operation and applicable actor. Refusals and stale-version conflicts retain the request operation UUID and verified actor without labelling an unverified target. | Native x64 verified a version conflict and denied member adjustment. A separate native x64 case verified the exact refusal IDs. Earlier committed funding grant evidence retained. |
| 16 Provider actual effect, usage and unknown outcome | Covered | `ScheduledExecution`, `ExecutionRecord`, `SettlementEvidence` | Archived job/lease/dispatch, numeric held and actual amounts, terminal versus uncertain state. | Earlier native interrupted provider and replay evidence. A post-provider signal cannot authorize an effect. Provider-side outcome ownership remains external. |
| 17 | Covered | `WorkspaceReconciliation.ResolveAsync`, terminal settlement projection | The terminal settlement carries the same request as the authorized receipt evaluation, the resolving actor and before/after state. Replays leave one committed settlement. | Native x64 verified reconciliation-required to completed, matching request IDs, admin actor and replay. |
| 18 Candidate evidence and review | Covered | Candidate review endpoints and `PresentDraftReviewAsync` | Exact review seal, policy digest, reviewer principal and run scope after authority validation. Denial records no unverified requested digest. | Native draft-attribution fixture. Ordinary read-only diff access still uses the general access boundary. |
| 19 | Covered | `ApproveDraftAsync`, `SchedulingMutation.ApproveDraft` | Canonical seal, policy digest, reviewer, explicit decision or replay and fresh request identifier. | Native x64 verified committed approval, exact replay and an attributed denial when identity was withdrawn while the approval waited for the scheduling transaction. Prior stale-approval evidence retained. |
| 20 Draft publication policy and transactional effect claim | Covered | `PublishApprovedAsync`, `ClaimDraft`, `GitHubDraftPublisher` | Attributed requested/replayed/denied decisions. Claim ties to the same request, exact digest and reviewer before branch or draft mutation. | Prior installed write-failure coverage is preserved. The native effect fixture verifies the exact seal and request linkage from publication to claim and unknown acknowledgement. |
| 21 Draft unknown outcome and reconciliation | Covered | Publisher result, `ReconcilePublicationAsync`, durable receipt | Stable seal, reviewer, request, qualified outcome and persisted receipt. Exact claim remains unresolved through restart before a matching result. | Native effect fixture verifies the same exact seal after restart, links reconciliation request to outcome, and preserves a distinct request from publication. |
| 22 Foundation policy and exception rejection | Covered | Stock guardrail GET/POST, configured policy malformed/wrong-scope branch | Verified actor, policy/known warning digest and version; unknown rule is classified without storing submitted text. | Native policy fixture checks known foundation preview and refusal. Unauthorized attempts retain general authentication evidence. |
| 23 Configured exception activation, use, replay and automatic expiry/restoration | Covered | `GuardrailExceptionPolicy`, PostgreSQL exception journal and expiry sweeper | Already retained actor, rule, operation, scope, binding, policy version, timestamp and expiry. Export explicitly interprets versioned warning acknowledgement for approved activation/use. | Prior native activation/replay/expiry and restart restoration; no general production rule is configured. |
| 24 | Conditional, inactive | `OperationalIncidentApi`, `incident_policies`, incident transitions | Stock policy controls local inbox/log monitoring. It grants no execution, spending or publication authority. Accepted edits retain their actor and version in the monitoring ledger. | Mandatory route refusals use the common boundary. A deployment that designates monitoring policy as a preventive gate must add typed custody and qualification for that policy. |
| 25 | Conditional, inactive | `OutcomeReportingApi`, reporting events and redaction storage | Stock reporting and redaction do not grant workflow effects. The optional outbound delivery contract has no installed Worker activation. | Mandatory route refusals use the common boundary. An installed outbound adapter or mandatory disclosure policy needs exact delivery and redaction evidence before activation. |
| 26 Development policy, host administration and external identity/credential configuration | External | Development integrity, migration verifier, host-provisioning and identity authorities | External authority. The Worker cannot attest the operator, exact admin action or the durability of its evidence solely from process configuration. | Require independently administered records if these actions change runtime policy, permissions or custody. Host-admin actions outside the product are not contained by its journal. |


## Self-identity route coverage

The direct user and service self-identity routes use the existing RouteScope
journal record for their governed profile. An acknowledged intent and exact
pending receipt precede body handoff. The Worker appends a denial after a
withdrawal detected before handoff, or records an observed local result after
a completed handoff. The route retains pending evidence when local delivery is
uncertain. Loopback Kestrel and an injected journal confirm this slice.
Physical PostgreSQL acknowledgment, retention and custody still require
qualification. [Self-identity verification](../verification/v06-self-identity-disclosure.md)

## Focused continuation evidence

Before the final focused continuation, this matrix recorded 21 covered paths. The continuation qualifies paths 12 and 13, for 23 covered, 2 conditional paths inactive as preventive gates in the stock deployment, and 1 external authority. The other 21 covered dispositions are unchanged.

The installed fixtures run disposable PostgreSQL and the published Worker with optional telemetry at its disabled default. Run each native case through `python3 -I -B scripts/run-postgres-tests.py discover -v -s tests/independent/engineering -p '<fixture>'`. The evidence belongs to the tested revisions.

| Revision | Platform | Focused check | Result |
| --- | --- | --- | --- |
| `901542dafaa7690aea0864a2285c1cc30536abe5` | Linux x64 | `test_v06_refusal_receipt_postgresql.py` | Exit 0, 1 passed. |
| `11e580ca28f7605c46c9c7c4d10b4e540dcf1471` | Linux x64 | `test_v06_clarification_credit_attribution_postgresql.py` | Exit 0, 1 passed for clarification and financial refusal attribution before adding exact financial operation assertions. |
| `c735af6220f9c029f5bd02f4438b8034b3b44140` | Linux x64 | `test_v06_approval_prerequisite_attribution_postgresql.py` | Exit 0, 1 passed for exact replay and pure prerequisites before adding the identity withdrawal case. |
| `c735af6220f9c029f5bd02f4438b8034b3b44140` | macOS ARM64 | Worker build and `ManagedToolGovernance` | Exit 0, two existing build warnings, zero errors, 3 tool checks passed. |
| `b6446eec54090456e31b54f170f581c3128114ee` | Linux x64 | `test_v06_dispatch_preparation_attribution_postgresql.py` | Exit 0, 1 passed. |
| `cd921add8b56ae570c39114346f54a9bb3eca7cf` | Linux ARM64 | `test_v06_deployment_source_attribution_postgresql.py` | Exit 0, 1 passed. |
| `f86e3314e9bf3a241b367f8032b406e2ce7e103a` | Linux x64 | `test_v06_approval_prerequisite_attribution_postgresql.py` | Exit 0, 1 passed including serialized identity withdrawal. A prior setup attempt timed out during Worker publish before executing a test. |
| `cd921add8b56ae570c39114346f54a9bb3eca7cf` | macOS ARM64 | Worker incremental build | Exit 0, 6 project outputs, 2 existing warnings and 0 errors. |
| `9165ebbe442cc9fd41b4b764389860e8f5b9cb97` | Linux x64 | `test_v06_clarification_credit_attribution_postgresql.py -k test_exact_credit_refusals` | Exit 0, 1 passed; setup timed out before the successful retry. |

The initial refusal-and-receipt fixture attempted a cancellation after the Worker stopped on the injected archive failure. The passing revision waits for a persisted provider receipt and restarts with dispatch disabled. Earlier ARM64 credit assertions counted seeded financial events along with new refusals. The passing credit case measures only new scoped refusal evidence. The initial ARM64 deployment fixture needed the installed fixture root, valid pending work established before stops, and the source assignment verified independently of the seeded assignment and subsequent sync.


## Paths 12 and 13 final focused evidence

| Revision | Platform | Command or fixture | Result |
| --- | --- | --- | --- |
| `5145e25e1b3e9615a9385f1eff6bb142a3f0d7ec` | Linux ARM64 | `test_v06_adapter_refusals_postgresql.py` | Exit 0. The installed adapter case verified denied paths, unavailable Git executable, denied alternate object storage and fail-closed archive write failure. Discovery also ran four inherited installed Worker cases successfully. Registration now selects only the new case. |
| `442dcfe968127a04448c0d3f386ae6e81ae66030` | Linux x64 | `test_v06_invocation_boundaries_postgresql.py` | Exit 0, 1 passed. Six cases used real PostgreSQL and controlled providers. The gate and unknown outcome share the same dispatch. Recovery kept unknown reservations, rejected an uncertain receipt and resolved a different persisted terminal receipt once. |
| `5145e25e1b3e9615a9385f1eff6bb142a3f0d7ec` | macOS ARM64 | Worker and invocation fixture build, `--native-provider-contracts` | Exit 0. Worker build had two existing warnings, fixture build zero warnings and both zero errors. Provider contracts included credential target mismatch before transport. |
| `30d380c2ae8afc0e959a2155494c58544f2dd321` | macOS ARM64 | `test_qualified_tls.py` | Exit 0, 1 passed, including wrong leaf and wrong root against real loopback TLS. |

### Adapter boundaries

| Adapter | Disposition in the tested composition |
| --- | --- |
| Filesystem | Verified denial of an indirect repository root before Git execution. Arbitrary task filesystem access is inactive. |
| Process | Verified unavailable trusted Git executable. Arbitrary process execution is inactive. The recorded boundary is the Git process launcher, with no general process adapter claimed. |
| Network | Verified loopback gateway peer enforcement. Separately verified dispatch-correlated persistence of a controlled transport refusal. General task network egress remains inactive. Optional live provider endpoints were outside the test. |
| Credentials | Verified a mismatched gateway credential is rejected before transport. Separately verified dispatch-correlated persistence of a controlled credential refusal. Production identity and credential material were outside the test. |
| Git | Verified alternate-object storage refusal. Forced archive append rejection blocked admission with no scheduled job. Repository publication remains governed by the separately covered exact approval and effect paths. |
| Managed tools | The installed Worker exposes no managed-tool session adapter. Existing immutable-read contract evidence remains scoped to the synthetic fixture. |

Earlier attempts exposed a microsecond precision mismatch and Python single-row unpacking errors in the new fixture. Their logs remain preserved. The prospective lease hold remains deliberately conservative after a credential or transport refusal if the coordinator recorded an attempt without a trusted terminal receipt.


## Early owner restoration

The configured diagnostic uses an append-only kind-5 record with the original expiry and the database-recorded restoration time. A time before expiry records early owner revocation. Automatic expiry records a time at or after expiry. Both share the same grant key. The durable restoration is written before a successful response. The additive PostgreSQL fixture covers exact actor, workspace and policy binding, concurrent revocation, use denial and the requirement for a new preview. The managed macOS sandbox refused PostgreSQL fixture setup, leaving native verification open.


## Independent launcher recovery

The rootless Linux launcher recovery continues past an unknown or mismatched local receipt and only reconciles acknowledged containers under the receipt's full ID and expected launcher name. Any unresolved receipt still fails the restart prerequisite. An additive synthetic test verifies preservation of both unknown receipts and unrelated containers across repeated recovery. Installed daemon and supervisor verification remain separate.
