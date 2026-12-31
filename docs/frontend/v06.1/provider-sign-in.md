# ChatGPT sign-in from the portal

Status: the Worker API and the portal panel are implemented and tested against
a synthetic guard. The credential guard (Issue #55) does not exist yet, so a
normal installation has no sign-in route and shows no panel.

The installation owner can read the sign-in status, sign in, sign in again,
confirm the account limits, cancel an open sign-in and sign out. The portal
calls the Worker and the Worker calls the separate credential guard. The guard
alone holds the credential and performs each operation. No request, response or
journal entry has a field for a credential, a sign-in address or an account
identifier.

This covers the personal ChatGPT subscription on a local installation. Hosted
sign-in methods and other providers are not part of it.

## Authority

| Action | Installation grant | Token scope |
| --- | --- | --- |
| Read the status | `installation.providers.sign-in.read` | `platform:providers:sign-in:read` |
| Start, confirm, cancel or sign out | the read grant and scope, and `installation.providers.sign-in.manage` | `platform:providers:sign-in:manage` |

The principal must also be the owner of the personal installation. Another
principal with the same grants and scopes is refused.

## Requests

`GET /api/v1/platform/providers/sign-in` returns the status. The actions are
`POST` requests to `/start`, `/confirm`, `/cancel` and `/sign-out` below that path.

| Action | Body |
| --- | --- |
| `start`, `confirm`, `sign-out` | `version` 1, a new `operation` UUID and the `expectedRevision` from the status |
| `cancel` | `version` 1 and the `operation` of the sign-in to cancel |

The status has `revision`, `state`, `confirmByUtc`, `attempt`, `lastAttempt`
and `remoteSignOut`. The state is `signed-out`, `signed-in`,
`confirmation-needed`, `sign-in-needed` or `signing-out`.
`attempt` is the open request and `lastAttempt` is the last one that ended. Each
has a `kind`, `sign-in` or `confirm`. The portal offers no new sign-in or
confirmation while a request is open.
`remoteSignOut` says whether OpenAI confirmed that its session ended:
`confirmed`, `unconfirmed` or null. It stays until the next sign-in, also after
a guard restart. On `unconfirmed` the portal asks the owner to disconnect the
app in ChatGPT Settings.

- A repeated operation is applied once, until the guard restarts. A restart gives
  a new revision, so an old request is refused.
- A completed sign-in is `confirmation-needed` until the owner confirms the
  account limits.
- `confirm` only asks the owner. The guard's native helper takes the answer.
  `cancel` ends an open sign-in, not an open confirmation.
- A stale revision, a conflicting operation or a second open request returns 409.
- The journal records the intent before the guard acts and the effect after it
  answers. A caller that disconnects does not cancel the entry for the answer.
  An action without an answer stays unconfirmed there.
- A guard that fails, gives no answer in 5 seconds or reports an unknown state
  returns 503. The portal shows this as unavailable, never as signed out.
- Sign-out reports `signing-out` until the guard reports that it has finished.

## Verification

```
dotnet run --project tests/independent/provider-sign-in/ProviderSignIn.csproj
cd frontend/portal && npx vitest run tests/provider-sign-in.unit.tsx
```

Both use synthetic data. They make no provider call. They do not verify the
real guard, stopping the sender or cancelling active calls.
