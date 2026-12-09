# V06.1 Orchestrix portal

The integrated candidate serves the optional production assets and has a separate native acceptance profile. [Worker and CLI contracts](integrated-management.md)

[Start here](#start-here) · [Synthetic preview](preview.md) · [Admin and User modes](#admin-and-user-modes) · [Verification](verification.md) · [Current evidence](progress.md) · [Backend requirements](backend-contracts.md)

## Start here

V06.1 provides one optional React application with Admin and User modes. An individual can claim a fresh installation with a separately enrolled owner identity, open the resulting personal workspace and later invite other users. Existing installations use the current membership directory or an explicit workspace link. Every workspace entry checks the current membership.

- **With the portal.** In `frontend/portal`, use Node 24 or 26, `npm ci --ignore-scripts` and `npm run build`. Configure the Worker’s `ORCHESTRIX_MANAGEMENT_CONSOLE_ASSETS` with the absolute `dist` path and `ORCHESTRIX_MANAGEMENT_CONSOLE_REGISTRATION` with the public registration file. The Worker serves the optional static application at `/console`. First-owner setup additionally requires the owner registration described in the identity guide.
- **Headless.** Configure the Worker with the existing validated profiles. Use the [engineer CLI](../../../tools/OrchestrixCli/README.md) and scoped management API. Disable the portal to omit static routes and assets. Node is a build and verification dependency for the portal.
- **Identity.** Use an externally configured OIDC provider. Amazon Cognito is the reference setup. Auth0 is the second baseline Worker adapter. The application sign-in uses a public OAuth registration and authorization code with S256 PKCE. Application identity, workspace authority and provider credentials have separate contracts. [Identity setup and qualification](identity.md)

## Admin and User modes

| Mode | Implemented in the integrated candidate | Outstanding management contracts |
| --- | --- | --- |
| **Admin** | Workspace activity, backlog assignment, members and membership revisions, credits, work sources, workspace funding allowances, model comparisons, quality, policies, incidents, and exact recovery. Separate installation grants expose the startup policy, provider registry, host measurements, [local diagnostic queue totals](installation-queue.md), [Worker trust and sampled HTTP responses](installation-trust.md), recent retained installation governance decisions and paged global capacity accounts with exact per-resource balances. With both configuration read and planning grants the operator can preview a typed policy change against the exact current revision. The preview reports changed fields and the restart requirement. | New provider enrollment and independent model authoring, provider credential lifecycle, routing and agent roles, execution profile updates, global financial administration, governance, installation incident and recovery management, and configuration activation and rollback. |
| **User** | Assigned and delegated work, Analyze, Assist and Build, clarification, execution timing and history, exact candidate review and approval, separate draft publication and reconciliation, personal finances, reviewed outcomes and quality. | Personal incident and governance evidence, provider and drift observations where the baseline lacks authorized personal projections. |
| **Headless** | Worker, validated deployment profiles, engineer CLI, personal workspace bootstrap and management API. Protected queue and instance observation endpoints retain their existing service credentials. | Two-way versioned configuration writes, activation, restart and rollback for the remaining management families. |

One shell and client manage both modes. A switch aborts previous requests, clears cached results and revalidates current membership under the same in-memory session. Admin mounting also verifies the bounded workspace administration read. Individual resources and operations are still authorized by the Worker. The installation views read independently granted installation projections. Admin can select the already approved provider and model configuration for the next Worker start. [Enrolled provider lifecycle](provider-configuration.md) Each operation requires its own backing OAuth scope and deployment grant.

```mermaid
flowchart LR
  P[Optional portal Admin and User] --> S[Verified Orchestrix identity]
  C[CLI and scoped integrations] --> S
  I[Configured OIDC provider] --> S
  S --> A[Worker authorization and current membership]
  M[Protected service clients] --> B[Existing machine-scoped API]
  A --> W[Workspace operations and evidence]
  S --> G[Worker installation grants and scoped projections]
  O[Separately authenticated owner] --> F[One-time personal workspace bootstrap]
  F --> D[PostgreSQL durable state]
  W --> D[PostgreSQL durable state]
  B --> D
  G --> D
  B --> Q[Worker-local diagnostic queue]
  G --> Q
  G --> T[Worker policy, request transport and optional access counters]
  K[Validated deployment config and secret references] --> W
```

Charts use retained timestamped evidence with scope, units, coverage, unknown and suppressed values and freshness. The portal uses native SVG and accessible data tables. ADR 0039 continues to govern collection and configured exports. [Observability deployment](../../../deploy/observability/README.md)

The original macOS subscription-first workflow remains a deployment option. No dependency was added. The Worker, CLI, frontend build, accepted backend and provider qualification are tracked independently. [Architecture decision](ADR-frontend-boundaries.md) · [Acceptance inventory](acceptance.json) · [Control inventory](control-inventory.json) · [Static and shared integration proposals](integration-proposal.md)
