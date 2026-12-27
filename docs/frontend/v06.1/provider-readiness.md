# Workspace provider readiness

**Status: the server read, the portal views, the CLI command and the ineligible-submission proof are implemented for Issue #47
and tested with synthetic fixtures. No real installation has been read.**

This read explains, for one workspace, what is configured, what has current evidence and what
blocks each installed provider. It collects state that the Worker already holds. It changes no
authority, policy, reservation or credential.

## Request and access

`GET /api/v1/configuration/workspaces/{workspace}/providers/readiness`

It takes no query and no body. Access matches the
[workspace provider eligibility](workspace-provider-policy.md) read: the same token scopes, the
same installation grant and current active administrator membership in the exact workspace.

| Response | Meaning |
| --- | --- |
| 200 | The checks ran. Individual checks may still be `unavailable`. |
| 401 | No valid session. |
| 403 | The session is valid and lacks a required scope. |
| 404 | The grant or membership is missing, or the workspace is foreign or unknown. These cases are not distinguished. |
| 503 | Current authority or storage could not be established. |

The existing eligibility route returns 401 for a missing scope, and the CLI then ends the session.
This route separates the two cases. The existing route and its tests are unchanged.

An installation without providers returns 200 with an empty `providers` array and an `unavailable`
installation check. It does not return 404 or 503.

## Response

```json
{
  "version": 1,
  "workspace": "33333333-3333-4333-8333-333333333333",
  "observedAtUtc": "2026-12-26T10:00:00Z",
  "installation": [
    { "check": "providers-installed", "status": "configured", "reason": null,
      "observedAtUtc": "2026-12-26T10:00:00Z", "expiresAtUtc": null }
  ],
  "providers": [
    {
      "provider": "gateway-fixture",
      "model": "model-v1",
      "funding": "MeteredMonetary",
      "status": "unavailable",
      "checks": [
        { "check": "member-allowance", "status": "unavailable", "reason": "allowance-not-recorded",
          "observedAtUtc": "2026-12-26T10:00:00Z", "expiresAtUtc": null }
      ]
    }
  ]
}
```

`reason` is a code from a closed list. The portal and the CLI map it to text and a remediation
link. `expiresAtUtc` on `credential-custody` is the upstream expiry that custody records. Current gateway
custody records none, so it is null. Null means unknown, not unlimited. The response never carries an endpoint, certificate, credential reference, account identifier,
exception text or amount of money.

### Check statuses

| Status | Meaning |
| --- | --- |
| `configured` | A setting exists. Nothing has verified it. |
| `verified` | Current retained evidence supports it. `observedAtUtc` is the time of that evidence. |
| `stale` | Evidence existed and has expired. |
| `unavailable` | Missing, invalid, denied or exhausted. |
| `live-qualification-pending` | Local evidence is complete and no live acceptance is recorded. |
| `not-required` | The check does not apply to this provider. |

### Provider status

The Worker computes it from the checks. The first matching rule applies:

1. Any `unavailable` check gives `unavailable`.
2. Any `stale` check gives `stale`.
3. Any `configured` check gives `configured`.
4. A pending live run gives `live-qualification-pending`.
5. Otherwise the status is `verified`.

An external provider never reaches `verified`, because the Worker holds no record of live acceptance.
Only a provider that runs inside the Worker can, such as the offline rehearsal. That result does not
count as live qualification of any provider.

## Checks

| Check | Existing source | Reasons |
| --- | --- | --- |
| `registration` | `ProviderRegistry` and optional persisted capability evidence | `route-unavailable`, `cost-bound-missing` |
| `dispatch-control` | Startup configuration and `EngineeringOperationalControls` | `dispatch-stopped`, `provider-stopped` |
| `workspace-policy` | `IWorkspaceProviderPolicies` allowlist and routing limit | `restricted-by-workspace`, `funding-restricted`, `model-restricted` |
| `model-route` | Configured model and qualified route | `model-not-configured`, `route-not-qualified`, `route-expired` |
| `model-qualification` | `QualifiedGateway.ModelQualificationCurrent` | `qualification-missing`, `qualification-expired` |
| `credential-custody` | `InstalledCredentialReferences` and optional persisted capability evidence | `credential-not-enrolled`, `credential-withdrawn`, `credential-expired`, `custody-check-failed`, `custody-not-verified`, `custody-configuration-invalid` |
| `transport` | TLS requirement and certificate pin in the route evidence | `transport-not-verified`, `route-expired` |
| `execution-capacity` | Installation execution slots and output token limits | `installation-capacity-missing`, `capacity-exhausted` |
| `spending-limit` | Installation, provider and workspace spending limits | `installation-spending-limit-missing`, `workspace-spending-limit-missing`, `spending-limit-exhausted`, `funding-not-declared` |
| `member-allowance` | The caller's own member credit | `allowance-not-recorded`, `allowance-exhausted`, `funding-not-declared` |
| `live-provider-run` | None. No local record can satisfy it. | `external-run-required` |

- Checks depend on declared capability, funding and location. They never depend on a provider name.
- `member-allowance` applies to every funding source, because engineering admission requires an
  enrolled allowance. A null balance is `allowance-not-recorded`. For metered or prepaid funding, a
  recorded balance of zero is `allowance-exhausted`. Neither is ready. Subscription and local
  funding do not debit the balance, so an enrolled zero is `verified`. Admission still computes the
  exact reservation.
- `live-provider-run` is the only check with an external effect. It contacts the provider, can cost money
  and needs separate authorization. This read never performs it. Every other check is local and free.
- `transport` reports the signed certificate pin and its expiry. A withdrawn credential or model
  qualification does not change it. The read opens no connection.
- A provider that runs inside the Worker has no endpoint, credential or live run. Those checks are
  `not-required`.
- A credential check confirms local custody only. Upstream validity stays unknown.
- A selected credential is `configured` with `custody-not-verified`. The Worker opens the custody envelope only when the caller
  also holds the scopes and installation grants for `installation.providers.read`, `installation.credentials.read` and
  `installation.credentials.verify-custody`. Without a custody inventory, the Worker reports only whether the route's credential
  binding is present.
- The installation check reports `no-provider-installed` when the registry is empty.
- `execution-capacity` and `spending-limit` use the same limit rules as a scheduler reservation. They report
  no amount. Project and task limits depend on the exact work, so only admission and reservation check them.
- An invalid route, or a region that its adapter does not support, is refused when it is installed. It then has
  no qualified route. Region and account checks for one cloud provider belong to its own adapter.
- Persisted adapter checks (`IProviderPersistedReadinessSource`) supply only closed reasons and exact-time `expiresAtUtc` without outbound calls or spending. For AWS Bedrock (Issue #49), `credential-custody` can report `custody-configuration-invalid` (legacy `CountTokens` / `bedrock-counter.json` config or reconciler key collision) and `registration` can report `cost-bound-missing` (missing local token/cost bound per #38). Both link to the dedicated Bedrock setup panel at `/console/admin/{workspace}/bedrock-setup` (panel ID `bedrock-setup`).
- Persisted `expiresAtUtc` represents the adapter's last usable time (accounting for sender refusal margin); this read applies no extra renewal margin and flips to `stale` at exact `expiresAtUtc`. `null` means unknown, never unlimited. Persisted snapshots are invalidated immediately when `(credentialVersion, route, account, region)` changes, and STS/model checks never satisfy `live-provider-run`.

## Clients

- The portal overview shows every check to a workspace administrator, with a correction and a link.
- The intent form offers the same read as a short summary before submission. A caller without access
  is told to contact the workspace administrator if the server refuses the task. In the overview, a 403, 404
  or 503 response explains what to correct. The summary never
  disables submission.
- `confluxor workspace provider-readiness` prints the response. A 403 or 404 keeps the CLI session.
- The portal rejects an unknown status, reason or field, and a provider status that disagrees with
  its checks.

## Effects

The read performs no inference, model discovery, credential refresh, provider connection or spending.
Refreshing the page repeats the same local read. An action that contacts a provider stays behind its
own existing control and grant.

Readiness is advisory. Admission and dispatch keep their own checks, so a client that ignores this
read gains nothing. An ineligible submission must still produce zero dispatches and zero charges.

## Required coverage

- Every reason above, plus recovery to a better status after correction.
- An installation without providers, a null allowance and a zero allowance.
- Evidence that expires between two reads.
- Missing session, missing scope, missing grant, withdrawn membership and foreign workspace.
- Authority withdrawn while the response is being prepared.
- Redaction, using distinctive synthetic endpoint, certificate and credential values.
- Zero provider acquisitions during a read, and zero dispatches after an ineligible submission.

## Focused verification

`dotnet run --project tests/independent/provider-readiness` runs 86 checks: the evaluation, the installed registry, catalog and
signed route composition, the HTTP boundary, the CLI command and ineligible submissions through real admission and scheduling with an in-memory store. A restricted provider and a blank
allowance are refused at submission. A zero allowance waits, and a missing spending limit is refused at reservation. Each case
records zero provider starts, dispatches, reservations and charges. `v1-006-provider-readiness` is its cumulative registration.
`npm test -- tests/provider-readiness.unit.tsx` runs the portal checks. On Linux and macOS the suite uses installed grant files and a rehearsal catalog file. On Windows it uses an in-memory
grant authority and the same registration without the file, because custody rejects the default Windows ownership.
PostgreSQL delivery and a complete `ManagementHost` startup are not exercised by this suite.
