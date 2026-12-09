# Workspace provider-read delegation

A team workspace Administrator can grant an active linked member
`workspace.providers.read` for the same team workspace. The Administrator
must hold the activated `installation.workspace-providers.manage` entry
for that exact workspace and satisfy `platform:workspace-providers:manage`,
`workspace:delegations:manage`, `workspace:admin` and `workspace:read`.
The receiving member uses `workspace:providers:read` and `workspace:read`.
Legacy and portable databases apply migration 31 and 1031 respectively.

The operation returns only the effective provider references after
installation eligibility and the current persisted workspace provider policy
are combined. Provider configuration and pricing, installation metadata,
funding, mutation, delegation grants, and tenant data remain separate
authorities. Personal workspaces are outside this team operation.

| Method and exact path | Contract |
| --- | --- |
| `GET /api/v1/workspaces/{workspace}/delegations/{principal}` | Under current Administrator authority, read one linked member's recorded state, revision, expiry and the authorizing installation grant revision. |
| `POST /api/v1/workspaces/{workspace}/delegations/changes` | `version:1`, operation UUID, exact `principal` and `resource`, `operations:["workspace.providers.read"]`, `expectedRevision`, `expectedGrantRevision`, `state:"active"` or `"withdrawn"`, and optional UTC `expiresAtUtc` for active grants. |
| `GET /api/v1/workspaces/{workspace}/delegations/provider-eligibility` | Under current recipient authority, return `workspace`, `policyRevision` and `effectiveProviderRefs`. |

A new mutation returns 201 with workspace, principal, operation and
revision. Exact replay returns the same receipt and HTTP 200. A mismatched
revision, grant activation or reused input returns HTTP 409. The server
limits the expiry to the issuing installation grant. Omitting a deadline
inherits any outer deadline. An expiry in the past or beyond the outer
grant returns HTTP 422. A withdrawal appends a new revision.

The API pins the current outer activation and both membership revisions.
A change to any of these inputs can make a recorded active revision
ineffective immediately. The effective read checks the latest exact
delegation, verified issuer and recipient, current provider baseline,
membership and expiry through bounded HTTP handoff. The scheduler lock
orders delegated response bytes and canonical membership or delegation
changes. The installation lease orders the handoff against activation.
An installed credential epoch is checked up to the response boundary.
The mutation appends its exact command and actor evidence in the same
transaction as the delegation revision.

The Admin workspace overview offers the exact member query and mutation.
Members can open the **My delegated provider eligibility** panel from the
workspace overview. The equivalent headless commands work after selecting
the workspace.

```text
orchestrix workspace provider-delegation PRINCIPAL
orchestrix workspace change-provider-delegation OPERATION PRINCIPAL EXPECTED_REVISION GRANT_SHA256 active|withdrawn [EXPIRES_UTC]
orchestrix workspace delegated-providers
```

Use the exact operation and complete original command when retrying an
uncertain response. After a 400 input rejection, 409 conflict, 422 expiry rejection or change to
the installation grant, Admin requires **Refresh recorded delegation and
edit** before replacing the command. The refresh verifies the exact member
and current revision. A failed refresh keeps the original command. The
signed-in session retains unresolved commands for each recipient across
ordinary panel remounts. If a recipient becomes unavailable, an Administrator
can select another member without discarding the original command. Returning
to the first recipient restores only that recipient's command and checks the
current grant before retry or editing.

```mermaid
flowchart LR
    OP[Current team Administrator] --> OUTER[Exact installed provider management grant]
    OUTER --> TX[Scheduler-locked delegation revision and audit]
    RECIPIENT[Verified same-workspace recipient] --> READ[Current effective provider policy]
    TX --> READ
    OUTER --> READ
    READ --> BOUNDARY[Token, both memberships, expiry and policy checked at handoff]
```

[Offline and native qualification](../../verification/v06-workspace-provider-delegations.md)
