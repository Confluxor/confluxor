# Legacy portal migration and retained predicates

The [machine-readable functional inventory](acceptance.json) binds each capability to an access mode, endpoint, request, response, scope, visible effect, durable outcome and acceptance status. [Baseline route declarations](baseline-routes.json) retain file and line anchors for all discovered management routes at the starting revision. The current implementation uses the starting contracts. Provider registration, configuration and delegated administration opportunities without authority appear in the integration proposal.

| Reference operation | V06.1 location | Retained acceptance obligation |
| --- | --- | --- |
| Worker readiness, queue submit/status, optional task telemetry | Existing headless API. Admin binding requires canonical installation grants. | Unauthenticated readiness, separately granted diagnostic submission, same ID status, exact optional measurements |
| Latest runtime data | Retained installation components and existing headless API | CPU cores, readiness, scheduler, network, database, freshness, export failure and retained latency values |
| PKCE, sign-out, workspace selection | Shared portal sign-in and mode/workspace selection | Exact configured issuer and callback, memory-only auth, current membership, out-of-order response discard |
| Assigned work, team backlog, detail and mode selection | My work and team backlog | Searchable scoped lists, source provenance, stable IDs, Analyze/Assist/Build and current authority |
| Run status/history, graph/output and continuation | User runs | Same authorized stage roles, dependencies, planned/actual provider and funding, output/verification and parent elapsed |
| Outstanding clarification | User clarification | Keyboard-visible scoped version and exact answer values, no automatic answer |
| Review, approve, publish, reconcile | User runs, Candidate & publication | Exact artifact and report binding, confirmation, approval separate from publication, stale conflict, single effect and existing draft recovery |
| Personal balance, self usage, workspace and member usage | User Usage and credits, workspace Budgets and usage, member detail | Exact balance and same mode counts, preserving scope, missing values and units |
| Work sources and mappings | Workspace Work sources | Cursor-bounded source/mapping lists, verified principal, exact version update |
| Members, credit load and credit adjustment | Workspace Members and access | Current member role and version, correct before/after receipt and named authority |
| Unresolved receipt administration | Workspace Recovery | Original exact job, dispatch and version. Existing receipt only |
| Operational dashboards and model attribution | Workspace overview, finance, providers, quality, incidents, governance. Personal finance and runs in engineering. | API chart parity, comparison cohort, baseline provenance, exact incident acknowledgement |
| Four weekly reporting windows, self cost, reviewed outcome/correction | Quality pages and task detail | Same four disjoint weeks, exact authorized values and denominator, no suppression leak, role-specific report denial, exact correction with no publication |
| Independently authorized named or aggregate reports | Quality scope selection | Separate reporting grants even when a workspace administrator is active. Named controls still need a discovery contract for names and subjects |

The protected original browser predicates are retained in `tests/independent/clients/PortalBrowserChecks.mjs`, `tests/independent/reporting/clients/ReportingPortalBrowserChecks.mjs`, and the installed browser journey in `tests/independent/engineering`. No edits to their selectors or assertions are proposed here. The isolated V06.1 suites add business operations and existing use-case coverage. They require DOM/browser execution and exact server verification before an original predicate can be accepted for the replacement. Each mapped baseline capability has an authored scenario. Complete role, control, failure and durable-state coverage still requires execution and reconciliation against the accepted backend.

Future migration of a protected runner or fixture requires exact proposed base, candidate, complete diff, patch SHA-256 and post-image Git hashes. A review must establish preservation of each original behavioral predicate before changing the fallback.

Canonical links use `/console/admin/{workspace}/{page}` and `/console/user/{workspace}/{page}`. Old workspace and engineering links map to equivalent scoped pages. Old platform links lead to the shared Admin entry. The backend proposal serves legacy clients only in their existing selected profiles when the unified portal is absent.
