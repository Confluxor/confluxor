# T06 · Optional clients of the shared API

Status: scoped local acceptance passed; private integration next. Live issuer and deployment gates remain open.
Baseline: locally and remotely verified T05 merge
`70c5eff3cc8305b417b6aff78d6224d2276b5ffa` on 4 December 2026.

## Contract and gap map

| Requirement | Existing seam | Bounded extension / evidence still needed |
| --- | --- | --- |
| Public sign-in | T01 `PublicClientSignIn`, `ScopedApiIdentity` | Package the CLI with linked PKCE implementation; browser public-client PKCE with pinned issuer registration. Live issuer/CORS evidence remains separate. |
| Assigned work and actions | `BacklogApi`, `EngineeringWorkflowApi` | Clients use existing routes; server read projections for runs/history/current questions. Preserve membership and owner/delegate checks. |
| Credit and usage | `WorkspaceApi`, `MemberActivityReports`, T03 ledger | Authorized balance and admin member views; versioned adjustment returning before/after without another ledger. |
| Review and publication | T05 exact manifest API | Render evidence, explicit digest confirmation, separate approve/publish. Machine approval rejected. |
| Optional assets | G `Dashboard`, `ManagementHost` | Configurable operations/team/disabled web assets, API unchanged. |
| Standalone CLI | T01 file-app sign-in probe | Dependency-free .NET tool, no server/database/web-asset dependency; clean local package installation test. |
| Isolation | Server token and workspace authority | No bearer persistence; clear state on workspace/logout and fence in-flight results; revoked calls denied by API. |
| Accessibility | G semantic HTML | Labeled native controls, keyboard actions, tables and readable chart alternatives; actual browser acceptance required. |

## Design boundaries

Clients collect intent and display evidence. Only the server decides permissions,
revision eligibility, funding, execution and publication. User authentication never
becomes a GitHub/Jira/model credential. No client can choose a model or funding rule.

The CLI uses an ephemeral interactive login session and a distinct machine mode
with a bearer on standard input. It never writes a token to disk or receives one
as a command-line argument. Interactive publication approval requires the current
exact digest; noninteractive approval is unavailable. Waiting, stale/conflict,
denied and transport outcomes have explicit nonzero statuses.

The optional team portal uses a pinned public registration and Authorization Code
Flow with PKCE S256 through a full-page redirect. State and verifier are kept in
tab-scoped session storage and consumed at the callback; the access token stays
in memory. Owner reauthentication also stores its non-secret pending request: the
expected principal, workspace name and operation ID, or the exception grant and
cursor. The callback continues that request with the in-memory owner proof. The
ordinary session ends at the redirect, so the user signs in again afterwards.
The callback returns only to a same-origin portal path. Browser sign-in
requires deployment-specific issuer CORS and approved callback registration.
Configuring public endpoints does not establish live acceptance. Issue #85 replaces
the popup callback relay while preserving normal, owner-bootstrap and owner-exception
sign-in contracts. Native local identity and CLI sign-in are unchanged.

Protocol references: [OAuth security BCP](https://www.rfc-editor.org/rfc/rfc9700.html)
and [PKCE](https://www.rfc-editor.org/rfc/rfc7636.html). Existing T01 and product crypto
requirements remain authoritative; no new cryptographic algorithm or vendor SDK.

## Verification plan

Focused server authorization and concurrency checks precede client route/format
checks. Package/install the CLI into a disposable directory without web assets.
Use synthetic identities/transports only. Exercise the portal in Chromium with
keyboard interaction, status states, no stale workspace results and no console
errors. Cross-client acceptance must use the same server state and exact review
manifest. Then run affected regressions and the cumulative offline gate; record
actual counts, failures, exit codes and unverified targets in the acceptance receipt.

## Review consistency

The review response adds `reportDigest`, computed by the existing v1 Core report
function. Clients compare it with the manifest alongside workspace/task/run, revision,
base and diff digest before enabling explicit approval. The additive metadata does
not change v1 seals, persisted JSON or publication authority.

[Current verification and failures](../verification/t06-clients.md).
