# Deployment stop-policy preview

The optional Worker management interface accepts `POST /api/v1/platform/configuration/plan`.
A client first obtains the current revision from `GET /api/v1/platform/configuration`.
The authenticated user needs both installation operations `installation.configuration.plan` and
`installation.configuration.read`, and both scopes `platform:configuration:plan` and
`platform:configuration:read`. The current deployment's private grant manifest is authoritative.

Send a full version-1 proposed state as `application/json` with an explicit content length
of 1–16384 bytes. Replace the example revision with the current 64-character lowercase digest.

```json
{
  "version": 1,
  "expectedRevision": "0000000000000000000000000000000000000000000000000000000000000000",
  "proposed": {
    "admissionEnabled": false,
    "dispatchEnabled": true,
    "publicationEnabled": true,
    "disabledProviders": ["example-provider"]
  }
}
```

HTTP 200 returns `version`, `owner` (deployment), `current`, `proposed`,
`changedFields` and `requiresRestart`. Both snapshots have the same fields as
the configuration read. Each revision is the startup policy reader's digest.
The preview sorts disabled provider IDs for stable comparisons. A change
only in the input ordering leaves the revision and the resulting diff unchanged.
The outer `requiresRestart` reports whether the proposed change would need a
restart. Each snapshot's existing `restartRequired` field describes startup
ownership of that configuration family.

Malformed, compressed, chunked, oversized, incomplete or unknown input returns
HTTP 400. A well-formed stale revision returns 409. Unauthenticated, insufficiently
scoped and ungranted operations return 401 or 403. An unavailable audit journal
or invalid deployment grant declaration prevents disclosure and returns 503.
The Worker records the actor, deployment, grant revision and exact response digest
around a successful delivery. The preview ends with the response. Deployment
configuration, running controls and workspace resources retain their existing
owners. Applying a change still requires the deployment's supported external
declaration and restart workflow.

The headless equivalent is `platform plan REVISION ADMISSION DISPATCH PUBLICATION [DISABLED_PROVIDER ...]`. Supply `enabled` or `disabled` for each switch. The CLI sends a typed preview and cannot activate the proposed state.
