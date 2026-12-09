# Workspace display names

A workspace administrator can change the display name of a workspace enrolled for managed naming. The installation operator sets naming ownership independently of membership. A user may read a name after accepting membership. An invitation carries the workspace identifier only. Directory pages and individual settings use the same workspace membership and naming records. Name changes preserve the original personal bootstrap claim, including its exact replay receipt.

## Operator enrollment

Enable durable workspace management and select the installation deployment identifier. Set `ORCHESTRIX_MANAGEMENT_WORKSPACE_NAMES_FILE` to an absolute path in the operator's protected deployment files and `ORCHESTRIX_MANAGEMENT_WORKSPACE_NAMES_SHA256` to the lowercase SHA-256 of its exact UTF-8 JSON bytes. Activate the declaration once with the local operator command. Use its returned receipt as the expected prior receipt on later changes. The Worker validates the deployment, approved bytes, activation and ownership before enabling the interface.

```sh
dotnet Orchestrix.Worker.dll workspace-names activate "$DECLARATION" "$DEPLOYMENT" uninitialized "$DECLARATION_SHA256"
```

Keep the same protected declaration and receipt directory for all management processes in the installation. The activation command obtains the exclusive stable gate, verifies the exact staged bytes and previous activation, retains an immutable receipt and atomically publishes its identity. Outstanding naming operations or responses cause activation to decline. Retry once they have drained. A declaration can contain up to 2,048 unique workspaces and occupies at most 512 KiB.

```json
{
  "version": 1,
  "deployment": "2503c780-aa87-4b75-bbbb-74af8db29485",
  "managePersonal": true,
  "workspaces": [
    {
      "workspace": "054dafad-04dc-4602-aa37-44526fd3014b",
      "ownership": "managed",
      "displayName": "Customer engineering"
    }
  ]
}
```

The managed declaration supplies the initial name, which may be null for a team workspace. The administrator can change it using the API or engineer CLI. A `declarative` entry keeps the name under operator ownership. Every explicit entry takes precedence over `managePersonal`. Enabling that option delegates naming of the workspace created by the personal bootstrap procedure. It grants no membership or administrative authority. With both configuration variables absent, the historical personal workspace retains its bootstrap name and team workspaces retain their original unlabeled settings.

The durable naming ledger is shared across restarts. Each mutation binds a policy revision derived from the deployment, authoritative activation UUID and exact declaration digest. A change to the naming file retires the running Worker’s naming authority when detected. Activate the new revision and restart with the newly selected digest on all management instances. Schedule changes to a replicated declaration under the deployment owner’s existing controls so instances maintain one consistent installation policy. Switching an enrollment to declarative gives the operator’s value precedence over the recorded overlay. Re-enrollment as managed makes the latest recorded name visible again.

## API and headless client

Read `GET /api/v1/workspaces/{workspace}/settings`. The result contains `workspace`, `revision`, `ownership` and `displayName`. Explicit or inherited enrollment adds `policyRevision`. Use this returned value for edits. The operator’s raw file SHA-256 serves only for operator activation and startup. The first revision of a personal workspace is 1. A team workspace starts at 0. Use the returned revision and digest for the next update.

Use `workspace rename OPERATION EXPECTED_REVISION POLICY_SHA256 DISPLAY_NAME` in an authenticated engineer CLI session with the target workspace selected. The equivalent `POST /api/v1/workspaces/{workspace}/settings/display-name` accepts this JSON shape.

```json
{"version":1,"operation":"8738d24c-16d7-4d32-a473-3f2c28dd9094","expectedRevision":0,"expectedPolicy":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","displayName":"Infrastructure"}
```

Use a fresh UUID for an edit and retain it for retries. Both the `workspace:admin` and `workspace:read` token scopes and active administrator membership are required. Names use the same normalized, trimmed 128 UTF-16 code-unit limit and control-character restrictions as personal bootstrap. Success returns HTTP 201 with the operation, workspace and new revision. An exact retry returns HTTP 200 and the original receipt. Conflicting reuse, a stale revision, a stale policy or external ownership returns HTTP 409. A missing or unauthorized workspace returns HTTP 404. Malformed input returns HTTP 400.

The Worker holds a shared naming activation lease across database commit and a separate shared lease across each bounded response. It serializes changes with membership mutations, checks the current actor and declaration again before committing and persists governance evidence in the same transaction. Receipt and settings delivery revalidate the corresponding projection and current authority before each bounded handoff. The operation can commit even if the caller loses the response. Retry with the original operation, revision and name and reload current settings.

## Qualification

`dotnet run --project tests/independent/workspace-names/WorkspaceNames.csproj` exercises deployment enrollment, shared name validation, exact replay, the authenticated Kestrel route, response withholding and CLI administration. `tests/independent/workspace-names/migrations.mjs` exercises the production queries and privileges of both migration lineages on isolated PostgreSQL WASM. Run `python3 -I -B tests/independent/workspace-names/test_native.py` on a supported native host for independent concurrent connections, authentication and persisted Npgsql behavior. Browser journeys use the optional static portal. These checks use synthetic identities and require no provider account.
