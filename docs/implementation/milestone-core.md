# CORE · Shared prerequisites and identity draft

The [gap map](../team-platform/core-gap-map.md) records the accepted C–I baseline
and the draft and acceptance scope for each CORE scenario. See the
[draft decision](../adr/0025-governed-step-clarification.md).

## Governed work

Trusted server composition supplies version 1 step definitions, owned workspace,
task and revision scope, a checkpoint identifier and typed evidence. Coverage
requires approved sources, fresh observations and consistent values. Raw ticket
text, HTTP payloads and model output cannot set prerequisite definitions or
claim evidence provenance. Explicitly declared owner-answer requirements use
the `OwnerDecision` origin and `question-answer` source. Accepted values still
come from the definition.

`DurableScheduling.EnqueueGovernedAsync` checks eligibility to queue before a
governed job becomes visible. `ScheduledExecution` resolves the immutable
checkpoint then checks dispatch and retry against the current scheduler
transaction before writing a B dispatch intent. The ordinary dispatch method
rejects governed jobs. Delegated provider calls also take a bounded storage lease at acquisition, invocation and staged transport handoffs after dispatch intent. The lease checks current prerequisites and authorization against the durable state and releases before waiting on a provider. Coordinator and managed-tool entry points evaluate a
supplied step contract before touching their providers or tools. Existing
reference calls retain their previous entry points and policy checks. Supplying
a trusted contract to native and managed effect callers is a composition
obligation. The repository still has no real-work HTTP submission flow.

The B transaction compares job version, releases undispatched reservations and
lease, writes `AwaitingClarification`, and appends a checkpoint and event in one
commit. Open and follow-up events are the notification outbox records. Consumers
must deduplicate on event ID. Delivery and a durable consumer cursor are future
integration. Recovery skips paused jobs. Repeated triggers leave the same
question open. Answers and assignments compare the version and current owner or
delegate. Only the current owner can transfer ownership. The HTTP assignment path
requires verified user links for the new owner and delegates. A partial answer
affects the open question and preserves history. An accepted answer reruns
the B capacity rules and queues once. Actual capacity is checked again on lease
acquisition. An ambiguous dispatch stays under B reconciliation.

Supersession fences the old revision. A completed outcome remains historical
and the old revision cannot pass publication preparation. The preflight
requires a matching completed job version, current authority and fresh
prerequisites with the same evidence values and source content versions as dispatch. External artifact and exact-draft approval integration belongs
to the subsequent publication workflow. Legacy rows have no assumed owner.

## Direct management API

Set `ORCHESTRIX_MANAGEMENT_IDENTITY_FILE` to an absolute operator-controlled
JSON file. Its fields are `Resource`, `MaximumLifetimeSeconds` (1–900),
`Transport`, `Signature`, `Issuers` and `Links`. Crypto requirements accept
`Classical` and `PostQuantumRequired`, with `HybridRequired` added in V05. See [version, skew and revocation settings](../configuration.md#identity-policy-and-trust-withdrawal). Each issuer supplies `Issuer`, `Keys`
(`Id` and `PublicKeyPem`) and optional `Provider` (`cognito` by default or
`auth0`). Each link supplies `Issuer`, `Subject`, `PrincipalId` and `Kind`
(`User` or `Service`). Pin public keys and mappings in deployment-owned
configuration. Cognito tokens require `token_use=access` and a resource
audience. Auth0 requires the RFC 9068 access-token type `at+jwt`. The built-ins
support RS256 by default and explicitly pinned PS256 with an exact audience. An in-house host
composition can supply implementations of `IApiIssuerAdapter` and
`IApiIdentityLinks` through `ManagementHost.RunAsync`. The same entry point accepts an existing
atomic scheduler store for deployment-specific composition.

Use `GET /api/v1/identity` with `identity:read` for a linked user or
`GET /api/v1/service-identity` with `service:identify` for a linked service.
Transport evidence comes from the certificate-backed listener handshake with
TLS session resumption disabled for identity-enabled hosting. Signature evidence
comes from the issuer adapter. Strict PQ denies on the current classical listener, and
independently denies classical signatures. The host passes only the resolved
internal principal into question operations. User bearers are scoped to the
HTTP request.

These two GETs return the verified caller's own internal principal ID and
numeric identity kind. Each rechecks its original bearer, current issuer and
link trust, transport and any configured credential epoch before the bounded
HTTP body handoff. A profile with an atomic scheduler store or an explicit
governance deployment ID requires the existing governance decision journal.
A missing or unconfirmed pre-write receipt returns HTTP 503 before disclosure.
A withdrawn bearer returns HTTP 401 when caught before response start.
Standalone identity can operate without a scheduler or governance deployment ID.
This mode performs the same current-authority check for the self identity
projection. [Evidence and scope](../verification/v06-self-identity-disclosure.md)

With `ORCHESTRIX_MANAGEMENT_CLARIFICATION_DB=portable`, the host composes the
portable production runtime profile with verified PostgreSQL TLS. Set
`ORCHESTRIX_MANAGEMENT_DB_HOST`, `ORCHESTRIX_MANAGEMENT_DB_PORT` and the
purpose-bound `ORCHESTRIX_MANAGEMENT_DB_PASSWORD` through deployment
configuration and credential injection. Apply the appropriate schema separately.
The host has no migration authority. This optional database profile uses the
Orchestrix runtime identity. Both embedded lineages include additive schema,
with the legacy database retaining its established roles.

Read `GET /api/v1/runs/{id}/clarification` with workspace, task and revision
query fields and `question:read`. Use that route's `/answer`, `/assignment`
or `/supersede` suffix with POST and the respective `question:answer`,
`question:assign` or `question:supersede` scope. Each operation takes the
current question/run version and exact scope. The existing G synthetic queue
and telemetry retain their established operations.

## Integration and live gates

Use the .NET 10 file applications in `tools/OrchestrixHost/tests/` named
`CoreStepInputChecks.cs`, `CoreClarificationChecks.cs`,
`CoreScheduledExecutionChecks.cs` and `CoreApiIdentityChecks.cs` for offline
acceptance. Independently exercise real PostgreSQL restart and concurrent
mutation on both lineages, verify HTTP routes and body limits through Kestrel
and run native, managed and delegated regression. Review the protected
changes in `MilestoneP2Checks.cs`, `MilestoneBDatabaseChecks.cs` and
`tests/Orchestrix.Persistence.Tests/PostgreSqlRepositoryTests.cs` separately.
Their expected lists and commit events include migrations 4 and 1004. Historical
SQL, checksums and rollback assertions retain their prior bytes and checks.

No build or test ran during drafting. Live HTTPS, issuer reconfiguration,
tenant sign-in, key rotation, notification delivery, observability projection,
workspace membership and production deployment have separate acceptance gates.
The shared contracts use no platform or concrete provider dependency. Worker
uses the existing PostgreSQL adapter for the optional management profile.
Cognito selection and that profile are configurable. The original native macOS
subscription-first profile remains the reference. Independence verification is
pending.
