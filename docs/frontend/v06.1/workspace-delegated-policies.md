# Delegated workspace routing and governance evidence

A linked workspace Administrator holding the current workspace-specific
`installation.workspace-providers.manage` installation grant can select a
narrower routing policy. The token also needs `platform:workspace-providers:manage`,
`workspace:admin`, `workspace:read` and `workspace:routing:manage`.
The version 2 endpoint is `/api/v1/configuration/workspaces/{workspace}/providers/routing`.
Its compare-and-set command includes the exact operation UUID, expected workspace
policy revision, installed routing inventory digest, provider subset and routing limit.

The model references identify signed evidence for a currently available
provider, model and model revision. The only supported fallback ceiling values
are zero or one. The funding-class selection can further constrain existing
eligible routes to `Local`, `Subscription`, `MeteredMonetary` or
`PrepaidMonetaryCredit`. An empty model or funding list prevents dispatch.
Admission, due work selection, acquisition, the committed dispatch and the
actual scheduled provider handoff reapply the restriction to the same route.
The prepared recipient must use the same signed model evidence. Missing
qualification, changed references and disabled fallback deny the effect.
A version 1 provider-only edit preserves the current model, fallback and funding
restriction. A workspace restriction cannot enroll a route, relax containment or
create a spending authority, allowance or credit entitlement.

For governance, the independently activated `installation.workspace-governance.delegate`
grant is scoped to the same workspace and Administrator. The token requires
`platform:workspace-governance:delegate`, `workspace:admin` and `workspace:read`.
A verified team-workspace Administrator can grant or withdraw another verified
member's read access to one existing workspace incident rule and its current
policy version and baseline digest. The admin endpoint is
`/api/v1/workspaces/{workspace}/governance/delegations/{principal}/{rule}`.
The command binds the current activation digest, expected delegation revision,
exact policy version and digest, explicit UTC expiry and unique operation.
Expiry is mandatory on activation and cannot exceed thirty days, the outer grant
or the current evidence baseline. Membership changes, policy replacement,
expiry, credential epoch withdrawal and outer grant replacement invalidate the
delegation. The transaction writes an append-only decision and scoped receipt.

The recipient reads
`/api/v1/workspaces/{workspace}/governance/evidence/{rule}/{version}` with
`workspace:governance:read` and `workspace:read`. The bounded response contains
up to 25 decision transitions for the exact rule version. It omits the raw
baseline, other actors, system-wide incidents, notification delivery details and
unrelated journal rows. PostgreSQL orders current membership, grant, rule and
selected evidence with the actual HTTP handoff. This operation does not delegate
incident policy mutation, acknowledge an incident, confer chain delegation or
grant an exception.

The workspace overview offers the same operations as `workspace routing-policy`,
`workspace restrict-routing`, `workspace governance-delegation`,
`workspace set-governance-delegation` and `workspace governance-evidence` in
the headless CLI. The routing command takes exact model digests, a comma-separated
provider list, and a comma-separated funding class list. Use `-` for an empty list.
The governance client checks the exact recipient, rule, activation, policy and
operation in mutation receipts.

Migrations 33 and 1033 apply the same append-only contract to the legacy and
portable lineages. Independent installed PostgreSQL, browser, provider wire
qualification and wider workspace settings concepts remain separate. Existing
finance controls continue to own numeric workspace ceilings and reservations.
