# V06.1 frontend progress ledger

Baseline dcf70bbb828b9ea9cdd0004fffb6576071ab81de in feature/v06-1-production-frontend. Local and remotely observed main c4088d84b8ce9f28846b138abba3ae5d2a51d727. Remote identity mmeshref/orchestrix, PRIVATE. Tracked verification workflows are disabled. GitHub reported an active Copilot workflow, which is outside the tracked verification workflows.

The baseline has independently authenticated loopback instance operations and workspace OIDC. There is no workspace directory or global browser configuration API. Workspace invitation links and in-memory reviewed workspace shortcuts bridge directory discovery. Instance credentials are in-memory only and cannot grant tenant access. Configuration unavailable from the baseline is described in the integration proposal. Browser designs use local CSS and native SVG. No external generation or inference is needed.

| Areas | Evidence at baseline |
| --- | --- |
| A, M | TeamPortal issuer and PKCE popup flow, ManagementHost headers, ManagementIdentity and WorkspaceApi membership checks |
| B, E, G | Dashboard readiness, task diagnostics, runtime history, provider qualification observations and timings, ADR 0039 |
| C, D | BacklogApi, WorkspaceClientApi, EngineeringWorkflowApi, ClarificationApi, WorkspaceObservabilityApi run and evidence contracts |
| F, H | Workspace balance and activity, workspace finance/comparison projections, optional OutcomeReportingApi |
| I, J, K | ConfiguredGuardrailExceptionApi, WorkspaceApi, BacklogApi, OperationalIncidentApi, ReconciliationApi |
| L | RuntimeTelemetryConfiguration and export configuration, deployment observability guidance |
| N, O, P | Original browser suites under tests/independent/clients, reporting/clients and engineering, with exact data, authority and publication predicates |
| Q, R, S | Shared-file revisions are frozen at the baseline for this workstream. Static delivery and protected-registration proposals must remain separately reviewable. |

Exact contract address inventory is in baseline-routes.json. No protected changes are authorized here. Docker socket is unavailable. PostgreSQL 17 binaries and .NET 10.0.404 are present. Browser plugin skill is absent. The Playwright version is shared with the tracked browser infrastructure.

## Implemented candidate

The three independent route areas are implemented with shared accessible components, verified public PKCE registration, session and scope aborts, runtime polling, native SVG graphs and chart alternatives. Baseline-bound modules include engineer execution and clarification, exact review/approval/publication/reconciliation, finance/activity, comparison and technical quality, optional outcome reports, workspace administration and incident recovery. Configuration beyond the available APIs remains blocked from production use and is shown with its actual operational source and authority.

The initial typecheck found typed DAG tuple inference and unused imports. The initial component test used the wrong Testing Library label query. Both were corrected. Coverage initially missed issuer and PKCE branches. Added positive and negative issuer, state, token and callback tests now meet the transport and auth thresholds. Broader coverage remains open. Branch checks and documentation remain isolated from Core, Worker and all shared protected paths.

Playwright Chromium stopped at Mach rendezvous registration with permission denied. Firefox and WebKit launch exited before any page assertion. The UI automation tool reported Chrome app access was not approved. No visual baseline or accessibility pass was recorded. PostgreSQL 17 fixture setup stopped on restricted `kern.sysv.shmmni` inspection before entering any test. The separately applied Worker patch built six projects. Its HTTP verification could not start on this host. A canonical disposable path fixed the initial invalid-state setup error. A diagnostic build in the separate temporary tree isolated the subsequent startup error to .NET AppleCrypto temporary Keychain creation. Neither diagnostic source nor logs enter the branch.

A developer-only local HTTPS fixture and a dedicated baseline Worker bridge exercise the same production frontend distribution. The browser suite is authored separately from the protected legacy runners. The exact-candidate Environment C gate remains mandatory.

## Packaging and publication disposition

The original isolated checkout kept the requested branch and baseline. The repository is still private and the tracked verification workflows are disabled. The managed filesystem denied creation of `.git/index.lock`; staging and committing in the original checkout were unavailable. The authorised fallback is a separate local packaging clone and a thin Git bundle with the exact frontend commits. The fallback uses the same baseline ancestry. No remote write, merge, active V06 checkout mutation or configuration change is part of this delivery.

Full verification correctly returns a failing gate status while the browser, native Worker/PostgreSQL and final integrated lanes are blocked. Local deterministic verification includes OAuth issuer and callback validation, in-memory lifecycle, permission revalidation, query scope discard, exact candidate approval and publication separation, chart suppression, time and monetary handling. Code and assertions for additional browser journeys exist but remain unentered. Source coverage and capability-level counts are in the local receipt.

The confirmed frontend dependencies are provider-neutral and platform-neutral. Routing, funding, deployment and provider configuration remain operator-selected through existing mechanisms. There is no change to the original macOS reference workflow, ADR 0039, trusted CLI, protected browser checks, migrations or immutable files. Shared documentation and runner registration remain explicit review proposals.

## Owner-directed two-mode continuation

The preceding sections record the delivered candidate's historical state. The continuation verified the delivered commit, tree, prior bundle digest and canonical tree manifest before applying the owner-approved refinement. It retains the same branch ancestry and the frozen V06 backend.

- The portal now has Admin and User modes and one sign-in. Mode changes clear scoped caches and revalidate both membership and the bounded Admin read. Legacy entry links resolve within the same shell. The Admin settings guide explains declarative setup and existing supported routes. Canonical installation grants, first-owner provisioning and mutable configuration remain backend obligations. The previous installation views are retained for integration and the protected machine API stays available.
- Local full profile source checks passed. The suite has 71 passed, 0 failed and 0 skipped cases. Aggregate coverage rose from 50.00% lines / 34.08% branches to 75.17% / 60.53%. Transport, auth, route and execution-evidence modules exceed 90% lines and 85% branches. Mode orchestration, session actions, finance, publication and remaining feature modules have branch or line gaps. See the per-module receipt.
- Three isolated intentionally incorrect variants proved detection of unauthorized Admin access, an unchecked change to the exact approval manifest, and coercion of unknown financial evidence to zero.
- The inventory tracks 66 groups. There are 39 baseline-bound groups, 21 backend-blocked groups, five API-only groups and one read-only guidance group. The previous 62 groups and their underlying acceptance obligations carry forward. Six previously browser-bound installation groups await a canonical user-grant contract. The control inventory tracks 154 templates including retained installation components.
- The current build has 365,119 raw asset bytes, 113,045 compressed bytes, and 91,379 compressed initial bytes. Both preserved transport budgets passed. No frontend or backend dependency versions changed. The isolated static Worker proposal compiled six projects with no compiler errors or warnings and one baseline package-pruning warning, NU1510.
- Three baseline browser journeys and one headless journey are authored. They cover single-owner operation on a provisioned workspace, native Worker policy and funding effects, same-principal mode changes, team invitation and withdrawal, three workflow modes, exact approval, synthetic draft recovery and CLI comparison. They have zero entered runs on this host. Real provider calls, spending, and external deployment were outside this session's acceptance.
- Reviewed the frontend ADR, deployment, migration and identity documentation against ADR 0016 and ADR 0039. The shared README, changelog, roadmap, canonical context and architecture updates are review-only patches. The original native subscription-first reference workflow remains configurable through the existing backend, with no Core, provider or platform dependency introduced.

Completion requires the native browser/database/static lanes, integrated configuration and onboarding authority, branch coverage improvement and independent exact-candidate acceptance. [Native procedure](verification.md) · [Backend requirements](backend-contracts.md) · [Private bundle procedure](publication.md)

## Accepted architecture checkpoint and native handoff

The owner accepted the architecture at `2e747525b7b4f45e4e1a2d73ad8a4699477485c3`. Its exact product tree is `d005525459388fb043a863682012d961281cc29f`. The verification follow-up retains it in ancestry and compares production inputs and built asset hashes independently.

- Managed verification discovers browser cases without launching Chromium, Firefox or WebKit. The owner-native entry point performs pinned prerequisite inspection once and stops later browser workloads after a startup failure. Independent headless and static checks retain their own prerequisites. Teardown is exercised in a non-browser timeout test.
- The baseline acceptance suite adds an actual Admin terminal receipt journey that verifies a synthetic dispatch, exact job/receipt/version, durable first actor and idempotent recovery. It is authored and unrun here. Added browser assertions for clearing an unsubmitted Admin funding form on a mode switch.
- Deterministic checks cover expiry, cancellation before requests, polling denial and backoff, public readiness, stale/unknown publication outcomes, invitations, source mapping, financial view scope, reconciliation, and incident acknowledgement. Security-sensitive API, OAuth, routes, session scope, exact review, execution evidence and read-only settings and financial presentation modules enforce 90% line and 85% branch minimums. Other module gaps are explicit in the receipt.
- The incident fixture initially failed when acknowledgement came before the first history fetch completed. The stable regression waits for the original recorded transition, then checks the fresh acknowledgement, exact payload and duplicate prevention. A mutation concurrent with the first incident or membership history read can leave that detail history stale until a later fetch. The focused checks wait for the current evidence before confirming the mutation. The accepted product bytes are preserved.
- The synthetic preview returned the exact built HTML over verified loopback TLS for both mode URLs. It provided the selected fixture identity and cleaned up the preview listener and generated certificate. Rendered preview qualification remains native work.

[Synthetic preview](preview.md) · [Owner-native verification](verification.md) · [Backend implementation specification](backend-contracts.md) · [Private publication and custody](publication.md)
