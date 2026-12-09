# Managed operational stop policy

`ORCHESTRIX_MANAGEMENT_STOP_POLICY_OWNER` defaults to `deployment`. The existing
admission, dispatch, publication and disabled-provider settings remain the
operator's outer limits. Set the owner to `managed` to enable an additional
versioned policy in the existing durable Worker database. Configure the normal
deployment identity and installation grants. Migrations 22 (legacy) and 1022
(portable) add the same append-only resource to each lineage.

Every Worker startup selects the last activated or rolled-back version for its
deployment. The Worker combines stop flags with the current external limits and
unions disabled providers. Its existing pumps, engineering workflows,
publication controls and startup evidence consume that effective configuration.
Staging is side-effect-free with respect to live controls. Selecting a revision
changes the desired configuration for subsequent starts. Existing processes
keep their monotonic stops. Restart each Worker through the existing deployment
workflow and verify its reported `loadedVersion` and `runningRevision`.
A configuration API caller does not acquire general process-control permission.

## Versioned management operations

Read `GET /api/v1/platform/configuration/lifecycle` with the existing
installation configuration read grant. The response reports `owner`, the last
event `version`, `baseRevision` of the current external configuration,
`runningRevision` of the responding Worker, its `loadedVersion`, the current
`selected` event, the `latest` event and `rollbackVersions`. The latest 32
previous selection versions and the baseline version zero are offered for
rollback. An older exact version remains addressable. With external ownership
the endpoint returns version zero and no managed history.

Use `POST /api/v1/platform/configuration/stage`, `activate` or `rollback`
with both the matching `installation.configuration.{action}` grant and
`platform:configuration:{action}` scope. The response includes policy
details and also requires the installation configuration read grant and
scope. Every request supplies the current externally owned base digest,
a unique operation ID and an expected event version. The request below
shows staging, with example identifiers and digest.

```json
{
  "version": 1,
  "operation": "00000000-0000-4000-8000-000000000001",
  "expectedVersion": 0,
  "expectedBase": "0000000000000000000000000000000000000000000000000000000000000000",
  "sourceVersion": 0,
  "proposed": {
    "admissionEnabled": false,
    "dispatchEnabled": false,
    "publicationEnabled": false,
    "disabledProviders": ["example-provider"]
  }
}
```

For activation supply the exact staged `sourceVersion` and explicit
`"proposed": null`. For rollback supply a previous selection's version
or zero to return to the externally owned baseline. An action cannot exceed
the current external envelope. The database serializes a deployment's
transitions, checks the exact operation identity, and commits both the
event and existing governance journal entry in one transaction. After an
uncertain acknowledgement repeat the identical operation with its original
ID and expected version. HTTP 201 indicates first commit. HTTP 200 returns
the original committed event on exact replay. HTTP 409 reports a version,
source or operation conflict, HTTP 422 rejects a policy exceeding the current
external limits, and HTTP 400 indicates an invalid typed request.

Events contain the version, operation, actor, action, source version, base
revision and public policy values and digest. The runtime role can insert
and read immutable events. Restart, identity, provider credentials, financial
authority and workspace grants retain their existing independent ownership.
