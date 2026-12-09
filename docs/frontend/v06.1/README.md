# V06.1 Orchestrix portal

The integrated candidate serves the optional production assets and has a separate native acceptance profile. [Worker and CLI contracts](integrated-management.md)

[Start here](#start-here) · [Synthetic preview](preview.md) · [Admin and User modes](#admin-and-user-modes) · [Verification](verification.md) · [Current evidence](progress.md) · [Backend requirements](backend-contracts.md)

## Start here

V06.1 provides one optional React application with Admin and User modes. A single identity can administer a provisioned workspace and do its own engineering work. An installation can add members later through the same workspace authority model. The current backend requires an existing canonical principal and a provisioned workspace. The frontend can open a workspace supplied in the installation link. Automatic first-owner setup and a discoverable personal workspace require the [proposed bootstrap and directory contracts](backend-contracts.md#identity-and-onboarding).

- **With the portal.** In `frontend/portal` use Node 24 or 26, `npm ci --ignore-scripts` and `npm run build`. The reviewed static Worker integration will serve `dist` under `/console`. This branch keeps hosting as a [review-only Worker patch](proposals/worker-static-assets.patch).
- **Headless.** Configure the Worker with the existing validated profiles. Use the [engineer CLI](../../../tools/OrchestrixCli/README.md) and scoped management API. Disable the portal to omit static routes and assets. Node is a build and verification dependency for the portal.
- **Identity.** Use an externally configured OIDC provider. Amazon Cognito is the reference setup. Auth0 is the second baseline Worker adapter. The application sign-in uses a public OAuth registration and authorization code with S256 PKCE. Application identity, workspace authority and provider credentials have separate contracts. [Identity setup and qualification](identity.md)

## Admin and User modes

| Mode | Implemented against baseline contracts | Needs backend integration |
| --- | --- | --- |
| **Admin** | Workspace activity, backlog assignment, members and membership revisions, credits, work sources, workspace funding allowances, model comparisons, quality, policies, incidents, and exact recovery. System settings describes configuration ownership and provides a personal setup checklist. | Current canonical installation authority, onboarding, directory, provider and model configuration, provider credential status, routing and agent roles, execution profile control, global financial and governance operations, installation observability and recovery. |
| **User** | Assigned and delegated work, Analyze, Assist and Build, clarification, execution timing and history, exact candidate review and approval, separate draft publication and reconciliation, personal finances, reviewed outcomes and quality. | Personal incident and governance evidence, provider and drift observations where the baseline lacks authorized personal projections. |
| **Headless** | Existing Worker, validated deployment profiles, engineer CLI and management API. Protected queue and instance observation endpoints retain their existing service credentials. | A shared runtime configuration lifecycle and first-owner bootstrap for all clients. |

One shell and client manage both modes. A switch aborts previous requests, clears cached results and revalidates current membership under the same in-memory session. Admin mounting also verifies the bounded workspace administration read. Individual resources and operations are still authorized by the Worker. The retained installation views await the authoritative grants in the backend proposal.

```mermaid
flowchart LR
  P[Optional portal Admin and User] --> S[Verified Orchestrix identity]
  C[CLI and scoped integrations] --> S
  I[Configured OIDC provider] --> S
  S --> A[Worker authorization and current membership]
  M[Protected service clients] --> B[Existing machine-scoped API]
  A --> W[Workspace operations and evidence]
  A -. Proposed installation grants .-> G[Installation operations]
  W --> D[PostgreSQL durable state]
  B --> D
  G -.-> D
  K[Validated deployment config and secret references] --> W
```

Charts use retained timestamped evidence with scope, units, coverage, unknown and suppressed values and freshness. The portal uses native SVG and accessible data tables. ADR 0039 continues to govern collection and configured exports. [Observability deployment](../../../deploy/observability/README.md)

The original macOS subscription-first workflow remains a deployment option. No dependency was added. The Worker, CLI, frontend build, accepted backend and provider qualification are tracked independently. [Architecture decision](ADR-frontend-boundaries.md) · [Acceptance inventory](acceptance.json) · [Control inventory](control-inventory.json) · [Static and shared integration proposals](integration-proposal.md)
