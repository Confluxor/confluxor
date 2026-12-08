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
