# Orchestrix V06.1 production frontend candidate

V06.1 adds independent platform, workspace administration, and engineering experiences ahead of V07 packaging and V08 integrated verification. The source is under [frontend/portal](../../../frontend/portal). The baseline is `dcf70bbb828b9ea9cdd0004fffb6576071ab81de`. The replacement is an isolated candidate pending native browser verification, authoritative contract reconciliation and approval of the static Worker patch. Both reference portals remain available.

- [Milestone specification](milestone.md) and [frontend architecture decision](ADR-frontend-boundaries.md)
- [Functional acceptance inventory](acceptance.json) and [baseline API declarations](baseline-routes.json) and [control inventory](control-inventory.json)
- [Legacy migration and parity](migration.md)
- [Integration proposal and exact procedure](integration-proposal.md)
- [Verification and troubleshooting](verification.md)
- [Dependency inventory](dependency-inventory.json) and [frontend third-party notices](../../../frontend/portal/THIRD-PARTY-NOTICES.md)
- [Progress ledger](progress.md)

## Three authority boundaries

| Interface | Routes | Authority and data |
| --- | --- | --- |
| Platform administration | `/console/platform/{page}` | Independent current management reader or submitter. Instance readiness, scheduler health, qualification, operational resource observations, transport evidence and queue diagnostics. Global configuration availability reflects the baseline. |
| Workspace administration | `/console/workspace/{workspace}/{page}` | Verified OAuth access token and active workspace administrator. Resource-specific grants govern members, sources, versioned allowances, reports, incidents and recovery. |
| Engineer | `/console/engineer/{workspace}/{page}` | Verified OAuth access token, active membership, and task or run authority. Personal work and execution, usage, reviewed outcomes and draft recovery. Reports may independently grant aggregate or named review. |

Platform credentials live in a separately mounted scope. Selecting a workspace never gives platform authority. Selecting another interface or workspace triggers current membership verification. Workspace links and this session's previously verified workspace IDs provide selection. The baseline has no authorized directory or workspace display-name response. Source tickets, runs, receipts and principals use names or proven associations where the API supplies them.

```mermaid
flowchart LR
  P[Platform operator] --> PS[Instance management credential]
  A[Workspace administrator] --> O[Public OAuth client and verified issuer]
  E[Engineer] --> O
  PS --> CP[Platform route and request scope]
  O --> M[Current identity and membership]
  M --> CA[Workspace administrator route and request scope]
  M --> CE[Engineer route and request scope]
  CP --> I[Instance Management API]
  CA --> W[Workspace Management API]
  CE --> W
  I --> T[Worker observations and PostgreSQL evidence]
  W --> T
  S[Optional static assets] --> CP
  S --> CA
  S --> CE
```

## Implementation

- `src/app.tsx` handles route layout, in-memory session transitions, workspace revalidation and access states. `auth.ts` implements exact origin-bound OAuth authorization code with S256. `api.ts` exposes bounded typed request decoding. `session.tsx` provides generation-scoped TanStack Query, current-grant verification, aborts and mutation interlocks.
- `src/pages` contains independent lazy route entries and feature components. Platform data uses instance endpoints. Workspace and personal data use distinct scoped paths and projections. `proposed.ts` gives configuration contract shapes and the deployed control paths. Proposed APIs are never called from the app.
- `src/ui.tsx` and `style.css` supply native form controls, semantic lists and tables, keyboard focus, live status, responsive layouts, per-tab themes, locally defined icons and charts. Charts and stage graphs use native SVG presentation attributes, CSS and accessible data tables. This avoids extra runtime visualization and graph dependencies and supports the baseline CSP without inline styles, scripts or evaluation.
- External source URLs and fetched content render literally. Candidate file versions retain exact encodings. Separate approval and draft publication bind the current selection and receipt. Unknown draft effects open reconciliation. No credentials are written to browser storage or rendered by configuration pages.
- Instance polling defaults to 60 seconds with user-selectable intervals. Incident polling starts at 120 seconds. Requests use no-store, refusal of redirects, 15-second deadline, 1 MiB decoded byte limit and four concurrent requests plus a bounded queue per scope. Hiding the page cancels active polling queries. Denied reads stop polling. Scope aborts block use of late data. Current membership revalidates on visible focus, 60-second intervals, sensitive mutation and scoped permission failures. The owning server remains authoritative.

## Observability and accounting

ADR 0039 remains the governing topology. The portal requires only the Worker and its configured evidence stores. It charts retained authoritative sample times, known values and missing intervals. CPU utilisation uses `processCpuCores`. Stage waterfall coordinates use individual database timestamps. Parent elapsed comes from `elapsedMs`. Provider comparisons come from the matched cohort API and carry both model and model revision. Charts and tables expose independent funding dimensions, coverage, suppression, exact receipt and run identifiers where available. Financial authority and settlement remain with the original ledger.

The optional Prometheus endpoint is `GET /api/v1/observability/metrics` under instance management authority. Scope telemetry export independently using the existing destination configuration. Grafana can visualize a separately authorized Prometheus scrape. A configured OTLP receiver can forward to an authorized OpenObserve or other backend. The portal contains no collector or external telemetry requests. Use the existing [telemetry deployment guidance](../../../deploy/observability/README.md) for controls, retention and export configuration.

## Build and packaging

Use Node 24 or 26 and npm. `npm ci --ignore-scripts` restores the exact graph. `npm run build` produces `dist/index.html` and hashed assets under `dist/assets`. Node and npm are needed for development, build and local verification. The Worker serves the finished browser files. Distribution should retain the built asset manifest, frontend lockfile identity and corresponding runtime [license notices](../../../frontend/portal/licenses). Copy only the entry and hashed application resources to the static asset root. Attach notices to the surrounding release package.

The standalone frontend development server has no production APIs. A local deterministic synthetic instance can run with `npm run build` and `node tools/synthetic-server.mjs`. It listens on HTTPS loopback and uses a disposable self-signed test certificate. Use the automated Playwright fixture profile for synthetic sign-in and business operations. Keep production identity, application state and any real work records out of browser test artifacts.
