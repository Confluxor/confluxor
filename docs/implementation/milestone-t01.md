# T01 · Workspace identity and membership draft

The operator handoff identifies CORE as accepted at
`b9d1505937bf7baaaee69539355d2f9b61ca3fc5`. Its integration receipt supersedes
the CORE draft status. CORE established synthetic-token HTTPS, with PostgreSQL
persistence and concurrency checked separately from HTTP question operations.

## Management and operator provisioning

Apply forward schema 5 (legacy) or 1005 (portable) through the existing,
separately authorised migrator. Enable `ORCHESTRIX_MANAGEMENT_WORKSPACES=enabled`
with the CORE identity file and atomic scheduler store. Supply each built-in
issuer's exact `Clients` allowlist. Keep the identity file under deployment
operator control. Its unique issuer and subject mapping resolves only to the
configured principal. To link a second issuer or subject, verify control of
that identity through the operator's enrolment process and explicitly set the
same principal. An invitation targets an existing verified user link.

To provision a workspace, the operator explicitly sets
`ORCHESTRIX_MANAGEMENT_BOOTSTRAP_WORKSPACE` and
`ORCHESTRIX_MANAGEMENT_BOOTSTRAP_ADMIN` to the intended workspace and
verified-user principal UUIDs and starts the host with the authorised runtime
database. Clear the two bootstrap settings after successful provisioning.
The storage transaction writes the initial administrator and records operator
provenance. Repeating the same pair returns the original outcome without
restoring any role. A different principal cannot replace the bootstrap entry.
Review persistence and credentials before any production bootstrap.

All routes below start at `/api/v1/workspaces/{workspace}`. Every request uses
a bearer for the Orchestrix API resource. Mutation parameters are in the query
and requests carry an empty body.

| Method and suffix | Required scope | Rule |
| --- | --- | --- |
| GET `/membership` | `workspace:read` | The caller sees their own pending or active membership. |
| GET `/membership-history` | `workspace:admin` | An active administrator sees that workspace's membership revisions, roles, status, actors and timestamps. |
| PUT `/members/{principal}/invitation?revision=0` | `workspace:admin` | Invite a verified linked principal as an engineer. Re-invitation uses the current disabled revision. |
| POST `/invitations/accept?revision=…` | `workspace:join` | The verified invitee accepts their own pending revision. |
| PUT `/members/{principal}/disabled?revision=…` | `workspace:admin` | Disable a pending or active member, while preserving at least one active admin. |
| PUT `/members/{principal}/role?revision=…&role=Administrator` | `workspace:admin` | Grant or remove the admin role on an active membership. `Engineer` removes it. |

Mutation responses are 204 on success, 401 for failed bearer authorisation,
404 for unavailable membership or insufficient workspace authority, and 409
for a conflicting revision or transition. Each applied transition appends an
audit event. Invitation acceptance conveys workspace membership. Task answers
still require the owner or an explicitly assigned delegate for the exact task
revision. Assignment also requires the new owner and delegates to be active
in the same workspace.

## Queued and resumed work

Team callers submit through `DurableScheduling.EnqueueWorkspaceAsync` with
the trusted workspace UUID, requester and exact task revision. Admission
records the requesting membership revision in the governed checkpoint. The B
transaction checks it on eligibility, lease acquisition, resumption and
dispatch. The coordinator checks current storage again before provider
acquisition and invocation. Durable dispatch is the admission boundary. A
disable that commits before a check denies the effect. In-flight effects
remain subject to cancellation and reconciliation. Reinvitation or role
change requires newly authorised work at the new revision. A legacy
checkpoint in a newly provisioned workspace requires new admission.
Team-managed tool and publication effects require their own reviewed
composition at T04 and T05. The direct managed-tool entry point denies
membership-stamped checkpoints while that composition is pending.

## Client and crypto policy

The built-in adapters use CORE's pinned RS256 verifier and the maintained
.NET cryptography provider. Cognito requires `token_use=access`,
`client_id` and the configured resource audience. Auth0 requires the
`at+jwt` access-token profile and a permitted `client_id` or `azp`;
if both are present they must agree. An issuer must also provide the exact
resource and scope and meet CORE time and crypto policy. Unsupported
profiles, missing client claims, invalid signatures and unknown keys fail
closed. Administrator scopes must be granted by the issuer separately from
workspace roles.

Rotate by reviewing the issuer and new public keys, publishing a bounded
configuration with old and new pins, restarting with that configuration, then
removing retired pins and restarting again. Each issuer accepts at most 32
keys and 32 permitted clients. There is no request-triggered discovery,
network lookup or retry on key miss in the verifier. The CLI validates
discovery issuer and endpoint metadata against its explicit HTTPS pins,
requires S256, launches the browser, verifies callback state and redeems one
code on the pinned token endpoint. It uses only the API access token with its
configured management origin for a membership lookup, then exits. Configure a
loopback callback at `http://127.0.0.1:<registered-port>/callback/` and trust
the management certificate through the normal platform trust store. A portal
may use a distinct public PKCE registration, or a confidential registration
whose credentials stay in a server-side backend. Portal session integration
is part of T06. User tokens never enter the scheduler or vendor adapters.

`GET /health/identity-crypto` reports listener key-establishment evidence
separately from token-signature status. Signature evidence is unverified on
this unauthenticated health route. Unknown evidence and degraded evidence
cannot satisfy stricter requirements. Both-required policy evaluates transport
and signature independently. Current listener evidence is classical and the
built-in signatures are classical. Any future strict deployment must supply
evidence for each applicable hop, including discovery and token exchange,
client to API, internal service hops and PostgreSQL. Do not infer that result
from fixture annotations or TLS version alone.

## Verification and limitations

No build, test or live sign-in ran in this draft. At integration,
run these file applications from the repository root with the .NET 10 SDK.

```bash
dotnet run --file tools/OrchestrixHost/tests/T01IdentityChecks.cs
dotnet run --file tools/OrchestrixHost/tests/T01MembershipChecks.cs
```

Then verify both disposable PostgreSQL lineages, concurrent
disable versus acquire and dispatch, a restart with pending invitations and
audit history, and the actual HTTPS routes. Review the exact catalogue and migration-event expectations for the additive
migration in `tools/OrchestrixHost/tests/MilestoneP2Checks.cs`,
`tools/OrchestrixHost/tests/MilestoneBDatabaseChecks.cs` and
`tests/Orchestrix.Persistence.Tests/PostgreSqlRepositoryTests.cs`.
Their current assertions end at migration 4 or 1004.
Separate live gates cover tenant client grants and claim compatibility,
browser callback support, reviewed rotation and revocation procedures, and
per-hop positive PQ evidence. Production deployment and notification delivery
remain open.

No new concrete issuer, platform, package or inference dependency was added.
PostgreSQL is used behind the existing optional atomic storage interface.
CLI browser launch, callback support and trust-store behaviour require
platform evidence. New settings are opt-in and the subscription-first macOS
reference remains the default. Provider and platform independence checks
remain pending. Review the [architecture diagrams](../architecture/diagrams.md#t01-draft-boundaries),
[configuration](../configuration.md#workspace-identity-draft) and
[workspace decision](../adr/0026-workspace-membership-authority.md).

Membership mutations recheck the current requesting identity and, for invitations, the verified recipient link under the existing PostgreSQL scheduler writer before commit. A withdrawn request receives an empty 404 and the attempted revision remains unapplied. [Commit authority evidence](../verification/v06-workspace-mutation-commit.md)
