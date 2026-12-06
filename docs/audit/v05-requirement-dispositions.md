# V05 requirement evidence and outstanding gates

This register records the starting position for all 37 requirements. Entries preserve the acceptance wording in the original matrix and link each requirement to its original gap. The source baseline is private main `008cf2482a19a285f591667ead21a1d1c29afc4f`. The local evidence column identifies a related suite that passed in the V04 native regression on `c80903ea4e4c30c9cb37896f344d09450667bdac`. Those historical suites do not establish complete V05 acceptance. V05 requires an exact candidate, outcome for each outstanding scenario and complete registered regression, after V04.1 acceptance. Every row remains release-blocking at this checkpoint. [Gap register](v1-gap-register.md) · [Native receipt](../verification/v04-runtime-acceptance.md) · [External gates](../verification/v03-live-acceptance-register.md)

## Identity and workspace API

### R-T01-001 / G-T01-001

Cognito and Auth0 fixture tokens each resolve to the correct principal with issuer-specific checks. Reject ID tokens, expired tokens, wrong issuer/client/resource, disallowed algorithm, invalid signature and insufficient scope; no token contents in logs.

- **Implemented and reachable.** Pinned RS256 verification, token-use or header-type filter, client binding and resource/scope checks. Runtime path: ManagementIdentity → CognitoApiIssuer/Auth0ApiIssuer → ScopedApiIdentity.
- **Existing verification.** `portable-T01Identity` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T01IdentityChecks.cs`.
- **Local V05 gate.** Open. Drive rejected tokens through the API and inspect sanitized worker output and zero authorized effects.
- **External qualification.** Qualify each provider tenant, token profile and client registration.

- **Candidate disposition.** Signed synthetic Cognito/Auth0 tokens exercised issuer-specific verification and management route denial. Pending: Stock HTTPS startup and real issuer profiles. Release-blocking. [Verification](../verification/v05-identity-policy.md)

### R-T01-002 / G-T01-002

verified links let the same engineer see the same workspace through two clients; two identities sharing an email do not merge. Revocation prevents a queued action despite a previously valid token.

- **Implemented and reachable.** Issuer/subject links map portal and CLI identities. Sharing an email conveys no link. Runtime path: ManagementIdentity verified links → workspace member record.
- **Existing verification.** `portable-T01Identity` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T01IdentityChecks.cs`.
- **Local V05 gate.** Open. Test stale links in the execution watcher and workspace endpoints after a member is disabled.
- **External qualification.** Verify operational provisioning and revocation latency.

- **Candidate disposition.** Two-tenant HTTP checks used already issued tokens after a membership change. Signed-token fixtures keep issuer and subject identities distinct. Pending: Queued and active revocation in installed workers, and live linked identities. Release-blocking. [Verification](../verification/v05-membership.md)

### R-T01-003 / G-T01-003

a custom provider passes the same interface tests. Mixed classical/PQ evidence cannot pass a strict both-required policy; a rotation succeeds only with allowed keys and algorithms. Unknown or degraded crypto support has a visible status.

- **Implemented and reachable.** Custom adapter fixtures supply evidence. Overlapping pinned keys permit controlled rotation. Runtime path: IApiIssuerAdapter → ScopedApiIdentity.Authorize.
- **Existing verification.** `portable-T01Identity` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T01IdentityChecks.cs`.
- **Local V05 gate.** Open. Exercise policy versions, unknown keys, issuer withdrawal and partial evidence through configured management routes.
- **External qualification.** Approve target transport and token trust profiles.

- **Candidate disposition.** Portable policy tests covered custom evidence, overlapping pins, unsupported versions and independently required signature and transport dimensions. Pending: Target key distribution and negotiated transport. Release-blocking. [Verification](../verification/v05-identity-policy.md)

### R-T01-004 / G-T01-004

one admin invites/disables a member; an engineer cannot administer membership or use cross-workspace identifiers. Role changes are auditable; admin scope alone cannot answer owner questions.

- **Implemented and reachable.** Bootstrap, invitation, revisioned role change and disablement enforce actor role within the workspace. Runtime path: WorkspaceApi → SchedulingTransaction membership and clarification.
- **Existing verification.** `portable-T01Membership` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T01IdentityChecks.cs`.
- **Local V05 gate.** Open. Exercise invitation, disabling and stale ownership via the API in two tenants, including publication-ready work.
- **External qualification.** Verify tenant bootstrap, organization administration and real directory mapping.

- **Candidate disposition.** Twenty-one HTTP operations covered invitation, acceptance, role change, stale revision, cross-tenant denial, disabling and history. Pending: Installed stock HTTPS, native storage and target directory. Release-blocking. [Verification](../verification/v05-membership.md)

## Member allowances

### R-T03-001 / G-T03-001

enrol twice, top up USD 10 and reserve USD 20 against a USD 50 grant: available is USD 40. Settle USD 12 once and release USD 8: available is USD 48. Revoke USD 5 of unused credit: USD 43 remains. Redelivery leaves the figures unchanged.

- **Implemented and reachable.** Arithmetic fixture verifies grant, top-up, reservation, settlement, release, revocation and redelivery. Runtime path: WorkspaceClientApi → MemberCredits → DurableScheduling.
- **Existing verification.** `sdk-MemberCredits` passed (exit 0) in the V04 native receipt. Source: `tests/Orchestrix.MemberCredits.Tests`.
- **Local V05 gate.** Open. Repeat with independent DB connections and reconciled reports after restart.
- **External qualification.** Qualify configured allowance operations and identities at deployment.

- **Candidate disposition.** MemberCredits exercised USD 50 + 10, hold 20, settle 12, release 8 and revoke 5, ending at USD 43 after replay. Pending: Native concurrent financial ledger and reports. Release-blocking. [Verification](../verification/v05-financial-recovery.md)

### R-T03-002 / G-T03-002

two simultaneous USD 30 requests against USD 50 admit at most one. Revocation cannot consume held or spent funds. Restart after dispatch with a lost response cannot double-charge or re-dispatch blindly.

- **Implemented and reachable.** ConcurrentRecovery exercises two USD 30 requests against USD 50, held exposure and late settlement. Runtime path: Acquire → Dispatch → Recover → Reconcile.
- **Existing verification.** `sdk-MemberCredits` passed (exit 0) in the V04 native receipt. Source: `tests/Orchestrix.MemberCredits.Tests`.
- **Local V05 gate.** Open. Prove distributed competing admissions and commit-acknowledgement loss between separate processes.
- **External qualification.** Qualify upstream limits and attributed billing evidence.

- **Candidate disposition.** Synthetic competition admitted at most one USD 30 claim against USD 50. Foreign lease replay is denied; unknown exposure remains held. Pending: Registered independent-process crash fixture. Release-blocking. [Verification](../verification/v05-financial-recovery.md)

### R-T03-003 / G-T03-003

an unavailable price or price bound blocks paid dispatch. Reports distinguish unrated, subscription and settled USD; billing scope excludes EC2, storage and unrelated account costs.

- **Implemented and reachable.** Missing and expired prices block the rated path. PricingAndReports distinguishes subscription, unrated and settled costs. Runtime path: Dispatch admission → MemberUsageQuote → financial reports.
- **Existing verification.** `sdk-MemberCredits` passed (exit 0) in the V04 native receipt. Source: `tests/Orchestrix.MemberCredits.Tests`.
- **Local V05 gate.** Open. Test unavailable bounds and unsupported currencies in the installed worker and management response.
- **External qualification.** Verify actual price validity and provider-specific charge scope.

- **Candidate disposition.** MemberCredits exercised unenforceable, expired and missing prices plus unrated, local and subscription usage. Pending: Qualified external pricing and attributable billing receipts. Release-blocking. [Verification](../verification/v05-financial-recovery.md)

### R-T03-004 / G-T03-004

two attempts against one ticket produce one distinct work item and two attempts. Member totals reconcile to the ledger; one engineer cannot query another's activity without scoped admin permission.

- **Implemented and reachable.** PricingAndReports checks one ticket with two attempts, scoped totals and denial to another member. Runtime path: WorkspaceClientApi → member report service.
- **Existing verification.** `sdk-MemberCredits` passed (exit 0) in the V04 native receipt. Source: `tests/Orchestrix.MemberCredits.Tests`.
- **Local V05 gate.** Open. Compare two independent tenants after concurrent jobs and partial usage.
- **External qualification.** Verify reporting cutoffs, principal mappings and authorized operations.

- **Candidate disposition.** Member activity reports exercised scope, retries, deduplicated ticket cohorts and underlying paid/unknown values. Pending: Native ledger-to-report agreement after restart. Release-blocking. [Verification](../verification/v05-financial-recovery.md)

## Exact publication

### R-T05-001 / G-T05-001

no branch or PR before independent human publication approval. Answering a clarification, completing a build or being an admin does not authorise publication.

- **Implemented and reachable.** Direct API fixture binds a human actor and seal and counts publication calls. Runtime path: EngineeringWorkflowApi → scheduling draft approval and claim.
- **Existing verification.** `portable-T05ExactApproval` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs`.
- **Local V05 gate.** Open. Verify each denial after review, clarification, role changes and prior valid approval in two workspaces.
- **External qualification.** Qualify real human authentication and repository permissions.

- **Candidate disposition.** Synthetic direct routes bind fresh human approval, exact review and current target authority before creation. Pending: Target authenticated human approval and durable native claims. Release-blocking. [Verification](../verification/v05-candidate-publication.md)

### R-T05-002 / G-T05-002

candidate, base, check evidence or repo changed after approval: invalidate, return conflict, require review. Reject mismatched cross-workspace credentials and disallowed targets.

- **Implemented and reachable.** Tampered or stale manifest, wrong principal or changed plan conflicts at approval or dispatch. Runtime path: DraftReviewManifest → scheduling approval → configured review target.
- **Existing verification.** `portable-T05ExactApproval` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs`.
- **Local V05 gate.** Open. Systematically change each approved field after approval and record zero external effects.
- **External qualification.** Validate configured repository identity and hosted target policies.

- **Candidate disposition.** Candidate bytes, repository, base, verification, reviewer and destination are checked again at publication. Pending: Native claim races and live target repository controls. Release-blocking. [Verification](../verification/v05-candidate-publication.md)

### R-T05-003 / G-T05-003

duplicate approvals and recovery after a lost GitHub response yield one branch for the expected SHA and one draft PR. A branch-name collision or different content stops without force-pushing.

- **Implemented and reachable.** Controlled Git/HTTP checks exercise collision, interrupted POST and lookup recovery with one PR. Runtime path: GitHubDraftPublisher → branch creation and durable create claim.
- **Existing verification.** `portable-T05DraftPublisher` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs`.
- **Local V05 gate.** Open. Exercise a process crash and accepted-but-unacknowledged write against durable claims. Reconcile a missing matching PR without a blind POST.
- **External qualification.** Verify hosted ref races and draft identity on approved repository.

- **Candidate disposition.** Lost claim and lost receipt fixtures preserve uncertainty and recover by lookup. Git and HTTP fixtures enforce one branch and one draft. Pending: Native claim races and qualified hosted response-loss recovery. Release-blocking. [Verification](../verification/v05-recovery.md)

### R-T05-004 / G-T05-004

local fake remote and HTTP fixtures exercise the publisher contract; errors never disclose credentials. Show one approved and one rejected publication through the direct API with no bundled portal.

- **Implemented and reachable.** Endpoint test asserts conflict, success, replay and one publisher call. Separate Git and HTTP fixture exercises the adapter. Runtime path: Direct management publish route → IDraftPublisher.
- **Existing verification.** `portable-T05ExactApproval` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs`.
- **Local V05 gate.** Open. Prove both direct API outcomes using persistent storage and the complete controlled adapter path. Check redaction on all failure classes.
- **External qualification.** Obtain separate hosted publication acceptance.

- **Candidate disposition.** Direct HTTP handlers exercised approval, rejection and lookup-only recovery. Local Git and fake HTTP verified both object formats. Pending: Native persistent stock host and separately authorized hosted draft. Release-blocking. [Verification](../verification/v05-candidate-publication.md)

## Security, financial and recovery controls

### R-SEC-001 / G-SEC-001

Verify issuer, signature, resource and token type

- **Implemented and reachable.** Issuer-scoped RSA keys, signature, type and singleton audience are checked. Runtime path: Bearer endpoint → OfflineRsaApiIssuer.VerifyAccessToken.
- **Existing verification.** `portable-T01Identity` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T01IdentityChecks.cs`.
- **Local V05 gate.** Open. Verify resource and type rejection before a workspace response or disclosure.
- **External qualification.** Qualify issuer signing profiles and TLS.

- **Candidate disposition.** Negative signed-token checks include issuer, subject, resource, type, signature, algorithm and key binding. Pending: Native TLS and target issuer interoperability. Release-blocking. [Verification](../verification/v05-identity-policy.md)

### R-SEC-002 / G-SEC-002

Bind approved client and scope to resource

- **Implemented and reachable.** Configured approved clients and scopes constrain access to resource. Runtime path: ManagementIdentity → ScopedApiIdentity.Authorize.
- **Existing verification.** `portable-T01Identity` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T01IdentityChecks.cs`.
- **Local V05 gate.** Open. Test wrong resource, app client and scope together through real management routing.
- **External qualification.** Verify deployed client registrations and callback permissions.

- **Candidate disposition.** Issuer-specific client binding and scopes are checked on signed management requests. Pending: Native HTTPS and external registration. Release-blocking. [Verification](../verification/v05-identity-policy.md)

### R-SEC-003 / G-SEC-003

Bound lifetime, expiry and session authorisation

- **Implemented and reachable.** The API compares token start, issue, expiration and effective lifetime with its clock. Runtime path: VerifiedApiToken → ScopedApiIdentity.Authorize.
- **Existing verification.** `portable-T01Identity` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T01IdentityChecks.cs`.
- **Local V05 gate.** Open. Exercise the configured skew and lifetime boundaries with a controlled clock and stale sessions.
- **External qualification.** Measure deployed session policy and host clock drift.

- **Candidate disposition.** Fixture checks apply expiry, premature use, explicit maximum lifetime and skew. Pending: Target clock, supervisor and session qualification. Release-blocking. [Verification](../verification/v05-identity-policy.md)

### R-SEC-004 / G-SEC-004

Separate human and service identities

- **Implemented and reachable.** User and service identity requests select a required identity kind. Runtime path: ScopedApiIdentity → verified principal-kind binding.
- **Existing verification.** `portable-T01Identity` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T01IdentityChecks.cs`.
- **Local V05 gate.** Open. Exercise a service token on human approval and a human token on a service-only effect.
- **External qualification.** Verify real issuer grants, subjects and lifecycle.

- **Candidate disposition.** Identity profiles restrict actor kind and permission. Scoped publication requires an independent human. Pending: Deployed human and service credential provisioning. Release-blocking. [Verification](../verification/v05-identity-policy.md)

### R-SEC-005 / G-SEC-005

Issuer revocation and key rotation

- **Implemented and reachable.** An issuer accepts only configured keys. Alternate fixtures demonstrate staging and removing keys. Runtime path: ManagementIdentity.Load → issuer and pinned key set.
- **Existing verification.** `portable-T01Identity` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T01IdentityChecks.cs`.
- **Local V05 gate.** Open. Qualify replacement and revocation of issuer/key trust, including an already running worker.
- **External qualification.** Rehearse revocation latency and rollover in each deployment.

- **Candidate disposition.** New requests reload the trusted withdrawal policy. Synthetic rotation, key/issuer/principal withdrawal and invalid policy deny as configured. Pending: Live trust distribution and propagation evidence. Release-blocking. [Verification](../verification/v05-identity-policy.md)

### R-SEC-006 / G-SEC-006

Membership lifecycle and resource isolation

- **Implemented and reachable.** Membership revisions guard change and reactivation. Different-workspace admin cannot read member history. Runtime path: WorkspaceApi → workspace-scoped membership history.
- **Existing verification.** `portable-T01Membership` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T01MembershipChecks.cs`.
- **Local V05 gate.** Open. Run role and disable transitions concurrently through authenticated routes.
- **External qualification.** Qualify organization administration and membership lifecycle.

- **Candidate disposition.** Actual membership API handlers exercised cross-tenant resource denial and stale revisions. PostgreSQL SQL-only checks covered current member selection. Pending: Native database races and target tenant operations. Release-blocking. [Verification](../verification/v05-membership.md)

### R-SEC-007 / G-SEC-007

Owner and delegate authority

- **Implemented and reachable.** An administrator needs current owner or delegate authority to answer or assign a question. Runtime path: ClarificationApi → ResolveBacklogAuthority → scheduling.
- **Existing verification.** `portable-T01Membership` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T01MembershipChecks.cs`.
- **Local V05 gate.** Open. Revoke source ownership at queued, leased, executing, reviewed and ready-to-publish boundaries.
- **External qualification.** Qualify source mapping freshness and real external races.

- **Candidate disposition.** Source and membership authority remain independently required for owner/delegate decisions. Scope probes and HTTP fixtures cover foreign principals. Pending: Installed worker revocation at each execution stage and live source mapping. Release-blocking. [Verification](../verification/v05-membership.md)

### R-SEC-008 / G-SEC-008

Reserve all applicable capacity atomically under concurrency

- **Implemented and reachable.** One scheduling transaction admits reservations against relevant capacity accounts. Runtime path: DurableScheduling.AcquireAsync → scheduling reservations.
- **Existing verification.** `portable-MilestoneB` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/MilestoneBChecks.cs`.
- **Local V05 gate.** Open. Race separate workers across tenants for global/provider capacity and member allowance in the same operation.
- **External qualification.** Qualify externally enforced shared provider capacity.

- **Candidate disposition.** Synthetic races exercised the shared global prepaid, provider monetary and member ceilings across separate workspaces. Pending: Native simultaneous process claims, lock waits and crash fixture. Release-blocking. [Verification](../verification/v05-financial-recovery.md)

### R-SEC-009 / G-SEC-009

Settlement and reconciliation idempotency

- **Implemented and reachable.** Durable evidence and dispatch identity protect settlement. Unknown exposure remains held. Runtime path: DurableScheduling.ReconcileAsync → settlement and reservation ledger.
- **Existing verification.** `portable-MilestoneB` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/MilestoneBChecks.cs`.
- **Local V05 gate.** Open. Inject duplicate, conflicting, partial and late evidence across connections and compare all resulting ledger balances.
- **External qualification.** Reconcile actual upstream receipts under separate authority.

- **Candidate disposition.** The operator endpoint binds resolution to an exact dispatch, version, principal and stored receipt. Duplicate delivery is idempotent. Pending: Native competing sessions and externally attributable late usage. Release-blocking. [Verification](../verification/v05-recovery.md)

### R-SEC-010 / G-SEC-010

Crash and lease recovery

- **Implemented and reachable.** The domain separates expired undispatched and dispatched leases. Dispatched exposure survives recovery. Runtime path: Worker recovery → RecoverAsync → reconciliation.
- **Existing verification.** `portable-MilestoneB` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/MilestoneBChecks.cs`.
- **Local V05 gate.** Open. Kill and restart on both sides of every intent, acknowledgement and settlement boundary. Verify operator resolution end to end.
- **External qualification.** Test recovery under actual storage and worker failure modes.

- **Candidate disposition.** Durable intent, receipt lookup, unresolved exposure and worker fence are implemented. Crash injection covers scheduler, settlement and draft acknowledgement. Pending: Independent native kill/restart gate, installed stage interruptions and external effect recovery. Release-blocking. [Verification](../verification/v05-recovery.md)

### R-SEC-011 / G-SEC-011

Funding type, reset windows and cross-scope ceilings

- **Implemented and reachable.** Resource types and scope identify the relevant windows and ceilings. Runtime path: DurableScheduling → capacity scopes and calendar windows.
- **Existing verification.** `portable-MilestoneB` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/MilestoneBChecks.cs`.
- **Local V05 gate.** Open. Test cross-tenant admissions at both calendar boundaries with evidence arriving after reset.
- **External qualification.** Qualify actual provider calendars, limits and authoritative observations.

- **Candidate disposition.** A new dispatch compares the active UTC windows to the original reservation epoch. Exact replay preserves the committed prior period. Pending: Native two-process reset race and external reset semantics. Release-blocking. [Verification](../verification/v05-calendar-accounting.md)

### R-SEC-014 / G-SEC-014

Separate prepaid debit and direct monetary spending

- **Implemented and reachable.** Metered spending and prepaid credit decisions use distinct route funding evidence. Runtime path: Execution coordinator → BudgetPolicyEngine.
- **Existing verification.** `portable-MilestoneBDispatch` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/MilestoneBDispatchChecks.cs`.
- **Local V05 gate.** Open. Simulate provider overrun, stale price, partial settlement and uncertain consumption independently for each funding type.
- **External qualification.** Qualify upstream ceilings, currency and billing evidence per provider.

- **Candidate disposition.** Global prepaid debit and direct monetary ceilings are separately exercised in the synthetic ledger. Pending: Qualified prepaid debit and external direct-billing controls. Release-blocking. [Verification](../verification/v05-financial-recovery.md)

### R-SEC-015 / G-SEC-015

Paid fallback requires separate authority

- **Implemented and reachable.** A fallback requires authorization for its funded execution policy. Runtime path: BudgetPolicyEngine → authorized funded route.
- **Existing verification.** `portable-MilestoneBDispatch` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/MilestoneBDispatchChecks.cs`.
- **Local V05 gate.** Open. Attempt fallback on quota exhaustion before and after explicit fallback authority. Inspect reservations and calls.
- **External qualification.** Verify funded fallback eligibility under separate authority.

- **Candidate disposition.** Existing configured fallback checks require attributable, effect-free predecessor and explicit authorization for the new funding class. Pending: Qualified paid fallback with separate external authority. Release-blocking. [Verification](../verification/v05-financial-recovery.md)

### R-SEC-016 / G-SEC-016

Enrol, top up, revoke, ceiling and per-member balance

- **Implemented and reachable.** Member ledger covers enrolment, top-up, unused credit revocation, ceiling and replay. Runtime path: Workspace credit endpoints → ChangeMemberCredit and ReadMemberCredit.
- **Existing verification.** `sdk-MemberCredits` passed (exit 0) in the V04 native receipt. Source: `tests/Orchestrix.MemberCredits.Tests/Program.cs`.
- **Local V05 gate.** Open. Race revoke, concurrent grant, acquisition and settlement from different connections.
- **External qualification.** Qualify operator privileges and actual workspace policy.

- **Candidate disposition.** Grant, top-up, revoke, lower ceiling, reserved/spent protection and repeat delivery exercised in Core and member reports. Pending: Native cross-process accounting and independent external charges. Release-blocking. [Verification](../verification/v05-financial-recovery.md)

### R-SEC-028 / G-SEC-028

Cancellation, output limits and crash cleanup

- **Implemented and reachable.** The launch contract bounds named checks and describes network, output and resource controls. Runtime path: Configured Build backend → DockerBuildBackend.LaunchArguments and RemoveAsync.
- **Existing verification.** `sdk-Workflows` passed (exit 0) in the V04 native receipt. Source: `tests/Orchestrix.Workflows.Tests/DockerContainment.cs`.
- **Local V05 gate.** Open. Test synthetic launcher cancellation, timeout and interrupted cleanup. Prove preventive enforcement on a separately authorized backend.
- **External qualification.** Docker daemon and platform-specific containment qualification remain separately gated.

- **Candidate disposition.** Bounded check policies, evidence limits, cancellation and synthetic Docker launch controls have local coverage. Pending: Real preventive filesystem, process, tool, egress, cleanup and resource limits remain target-specific. Release-blocking. [Verification](../verification/v05-candidate-publication.md)

### R-SEC-029 / G-SEC-029

Exact candidate and explicit approval binding

- **Implemented and reachable.** Approval is tied to review manifest, candidate identity, destination and actor. Runtime path: Exact review and approval API → scheduling draft claim.
- **Existing verification.** `portable-T05ExactApproval` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs`.
- **Local V05 gate.** Open. Invalidate approval after changed verification evidence, repository, principal grant or candidate.
- **External qualification.** Qualify independent human approval and actual hosted target.

- **Candidate disposition.** Exact candidate/manifest seal and distinct human approval are enforced by authenticated management routes. Pending: Native exact replay and target human identity. Release-blocking. [Verification](../verification/v05-candidate-publication.md)

### R-SEC-030 / G-SEC-030

Prevent overwriting a pre-existing destination branch

- **Implemented and reachable.** Tests exercise an existing destination with different content and verify its ref is preserved. Runtime path: GitCreateDraftBranch → remote branch creation.
- **Existing verification.** `portable-T05DraftPublisher` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs`.
- **Local V05 gate.** Open. Exercise create/inspect race with conflicting branch content under concurrent publication.
- **External qualification.** Qualify server-side branch protection and remote permissions.

- **Candidate disposition.** Local Git tests reject pre-existing or conflicting destination refs in both SHA-1 and SHA-256 repositories. Pending: Hosted branch races and platform protection. Release-blocking. [Verification](../verification/v05-candidate-publication.md)

### R-SEC-031 / G-SEC-031

Isolate repository-local Git configuration and publication credential

- **Implemented and reachable.** Local bare remotes exercise repository-local configuration isolation and intended branch/base behavior. Runtime path: GitHubDraftPublisher → isolated Git metadata and scoped credential.
- **Existing verification.** `portable-T05DraftPublisher` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs`.
- **Local V05 gate.** Open. Verify failures involving secrets reveal only safe classifications across all effects.
- **External qualification.** Qualify actual repository credential scope and rotation.

- **Candidate disposition.** Git fixture checks isolate source repository configuration and enforce the configured publication identity. Pending: Hosted credential custody and platform integration. Release-blocking. [Verification](../verification/v05-candidate-publication.md)

### R-SEC-032 / G-SEC-032

Claim once, recover lost PR acknowledgement and handle concurrency

- **Implemented and reachable.** Claim blocks a second POST. A lost response prompts lookup using exact external identity. Runtime path: ClaimDraftCreate → publisher lookup and create → durable receipt.
- **Existing verification.** `portable-T05DraftPublisher` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs`.
- **Local V05 gate.** Open. Exercise durable human resolution of claim-without-matching-receipt across restart without a second external creation.
- **External qualification.** Rehearse operator resolution and hosted ambiguous result.

- **Candidate disposition.** Durable single-create claim survives unknown response. The CLI/API and portal can inspect a matching draft through a lookup-only operation. Pending: Native concurrent durable claim and authorized hosted lookup. Release-blocking. [Verification](../verification/v05-recovery.md)

### R-SEC-033 / G-SEC-033

Ref identity at time of external publication

- **Implemented and reachable.** Ref checks bind the observed candidate and base. Hosted branch-name POST has a check/use interval. Runtime path: GitHubDraftPublisher.PublishAsync → approved base/head → draft POST.
- **Existing verification.** `portable-T05DraftPublisher` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs`.
- **Local V05 gate.** Open. Exercise movement between check and creation and fail safely on conflicting evidence.
- **External qualification.** Verify target ref protection and privileged-writer policy.

- **Candidate disposition.** Controlled Git and HTTP fixtures compare the exact branch target before attributing a draft. Pending: Hosted time-of-effect ref identity. Release-blocking. [Verification](../verification/v05-candidate-publication.md)

### R-SEC-034 / G-SEC-034

Draft-only authority, separate merge/deployment

- **Implemented and reachable.** Publisher can create the approved branch and a draft PR. Merge and deployment require different authority. Runtime path: Exact approval → IDraftPublisher → GitHub draft request.
- **Existing verification.** `portable-T05DraftPublisher` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T05ExactApprovalChecks.cs`.
- **Local V05 gate.** Open. Verify all accepted synthetic creation requests specify draft and access controls deny extra operations.
- **External qualification.** Qualify actual token privileges and branch restrictions.

- **Candidate disposition.** Only the draft permission is exercised. Exact recovery produces no merge or deployment effect. Pending: Hosted permissions and draft semantics. Release-blocking. [Verification](../verification/v05-candidate-publication.md)

### R-SEC-037 / G-SEC-037

Versioned formats, algorithm agility and maintained libraries

- **Implemented and reachable.** Current token verification uses platform RSA. Crypto inventory identifies trust boundaries. Runtime path: ScopedApiIdentity → crypto evidence and issuer adapter.
- **Existing verification.** `portable-CoreApiIdentity` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/CoreApiIdentityChecks.cs`.
- **Local V05 gate.** Open. Test version identifiers, allowlisted mechanisms, unsupported versions, explicit key identities and rotation.
- **External qualification.** Qualify target libraries, compatibility and migration.

- **Candidate disposition.** Versioned policies bind key IDs and allowed RSA signing algorithms through maintained platform cryptography. Pending: Selected deployment interoperability and trust review. Release-blocking. [Verification](../verification/v05-identity-policy.md)

### R-SEC-038 / G-SEC-038

Downgrade prevention and strict profile rejection

- **Implemented and reachable.** Strict checks compare the evidence supplied for each required dimension. Runtime path: ScopedApiIdentity.Meets → identity and transport policy.
- **Existing verification.** `portable-CoreApiIdentity` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/CoreApiIdentityChecks.cs`.
- **Local V05 gate.** Open. Provide mixed, missing or degraded evidence under both-required policy. Verify denial before effects.
- **External qualification.** Prove negotiated target transport and identity algorithms.

- **Candidate disposition.** Unknown policy and incomplete strict requirements deny use. Partial/mixed evidence cannot satisfy both required dimensions. Pending: Target transport and signature capability evidence. Release-blocking. [Verification](../verification/v05-identity-policy.md)

### R-SEC-039 / G-SEC-039

Hybrid, PQ and harvest-now exposure

- **Implemented and reachable.** Hybrid/PQ requirements can be represented. The inventory records long-lived disclosure risk. Runtime path: Management identity policy → token and transport evidence.
- **Existing verification.** `portable-CoreApiIdentity` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/CoreApiIdentityChecks.cs`.
- **Local V05 gate.** Open. Expose unknown or unsupported capability and test fail-closed deployment behavior.
- **External qualification.** Verify peer capabilities, confidentiality lifetime and negotiated algorithms.

- **Candidate disposition.** Hybrid and post-quantum requirements are represented. Unknown negotiation remains visible and restrictive. Pending: Real negotiated groups, peer authentication, signature profiles and archival confidentiality. Release-blocking. [Verification](../verification/v05-identity-policy.md)

### R-SEC-046 / G-SEC-046

Prevent traversal and verify stored candidate integrity

- **Implemented and reachable.** Candidate files and review manifests are bound to digest and accepted job identity. Runtime path: FileEngineeringCandidateStore → StageReviewAsync and ReadAcceptedAsync.
- **Existing verification.** `portable-T05BuildReview` passed (exit 0) in the V04 native receipt. Source: `tools/OrchestrixHost/tests/T05BuildReviewChecks.cs`.
- **Local V05 gate.** Open. Test traversal, symlink and alias ancestors, corrupted bytes and base/repository mismatch through the stored-review path.
- **External qualification.** Qualify privileged path replacement controls and each supported filesystem.

- **Candidate disposition.** Candidate reads use path containment, digest verification, immutable base and exact source object binding in local fixtures. Pending: Target filesystem alias, ownership and preventive execution qualification. Release-blocking. [Verification](../verification/v05-candidate-publication.md)

## Exact-candidate closure

All 37 requirements above retain their individual release dispositions. The V05 candidate incorporates the V04.1 remediation at `55a2d242138adc26ef5de572a070e4a9e8cd2913`. Native acceptance still requires the stock HTTPS issuer and withdrawal tests, two-tenant isolation, concurrent financial ceilings, period boundaries, lost acknowledgements, all nine crash and restart boundaries, idempotent settlement, exact publication, candidate integrity, historical growth and both ordered throughput measurements. The registered growth scorer requires the tenant-scoped audit insert and zero financial writes on replay. The fault journal must be linked to the exact originating suite log. [Native procedure](../verification/native-closure.md)

Identity-provider tenants, real hosted draft semantics, isolated daemon containment, target capacity and real provider accounting each keep their separate qualification gate. The sandbox and synthetic receiver cannot attest those properties.
