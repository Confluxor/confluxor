# Named team workspace creation

Installations that enable workspace management and durable storage can grant
a linked human `installation.workspaces.create` in the activated
installation grant file. The issuer must give that same human the
`platform:workspaces:create` token scope. Install the package's additive
database migration before enabling the operation. A workspace administrator
role alone supplies no installation grant.

Use **Create a team workspace** in Admin, or read the revision of
`installation.workspaces.create` from `platform capabilities` and issue the
same command from the headless CLI.

```text
orchestrix platform create-workspace OPERATION_UUID GRANT_SHA256 DISPLAY_NAME
```

`POST /api/v1/platform/workspaces/changes` takes this version 1 command.

| Field | Value |
| --- | --- |
| `version` | `1` |
| `action` | `create` |
| `operation` | A fresh UUID for the intended creation |
| `expectedRevision` | `0` for creation |
| `expectedGrantRevision` | The current creation grant revision from capabilities |
| `displayName` | A trimmed NFC name of 1–128 UTF-16 code units under the existing name policy |

The installation generates the workspace UUID. The authenticated creator
becomes its initial active Administrator. The workspace name is revision
1 and appears through the usual member-scoped workspace directory and
settings. Existing personal defaults remain in effect. Invitation and
additional member changes use the normal workspace APIs and their own
grants. A separate naming policy can manage future renames.

A new creation returns HTTP 201 with `{ operation, workspace, revision }`.
Exact replay under the original current authority returns the same receipt
with HTTP 200. The creation operation key is scoped to the deployment and
actor. A stale grant revision or changed command under the same operation
returns HTTP 409. Grant revisions bind a specific activation, including
when its declaration returns to previous bytes. A different actor receives
only their own operation results. A successful mutation atomically records
an actor-attributed audit decision and binds the exact workspace and input
through a digest. The response gate separately requires current authority
and active Administrator membership before returning those receipt fields.

If the response is uncertain, retry the same command while its authority
is current. Admin keeps its unresolved command for the same signed-in human
and exact grant activation when routine authorization refreshes remount the
panel. Signing out clears it. If the grant has changed, inspect the normal workspace directory
with the currently verified membership before submitting new work. The
original receipt cannot be requested under stale or withdrawn authority.

```mermaid
flowchart LR
    CLIENT[Admin or headless CLI] --> GRANT[Current linked human and activated creation grant]
    GRANT --> TX[Scheduler transaction]
    TX --> MEMBERSHIP[Canonical Administrator membership]
    TX --> NAME[Canonical initial display name]
    TX --> RECEIPT[Actor-scoped replay receipt]
    TX --> AUDIT[Retained installation decision]
    RECEIPT --> HANDOFF[Current installation grant and Administrator membership]
    HANDOFF --> CLIENT
```

[Verification scope](../../verification/v06-team-workspace-creation.md)
