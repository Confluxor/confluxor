# ChatGPT sign-in from the portal

Status: the Worker API and the portal panel are implemented and tested against
a synthetic guard. The Worker's connection to the credential guard (Issue #55)
is tested against the guard's own code with a simulated OpenAI and owner. The
Worker uses it only when `CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_SENDER_SERVICE_FILE`
names the installer's sender service settings, on a managed, account-backed
personal installation. The start fails if the sender that keeps its own token
(`CONFLUXOR_MANAGEMENT_LOCAL_PERSONAL_CATALOGUE_DIRECTORY`) is also configured,
because sign-out would not stop it. No installer sets the variable yet, and
none starts the owner's Touch ID helper from the portal, so a normal
installation has no sign-in route and shows no panel.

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

Add both grants for the owner to the
[installation grant declaration](integrated-management.md) and activate it. No
grant is added automatically. A new portal session is then needed to receive
the scopes, which only a managed, account-backed personal installation gives.

The principal must also be the owner of the personal installation. Another
principal with the same grants and scopes is refused.

## Requests

`GET /api/v1/platform/providers/sign-in` returns the status. The actions are
`POST` requests to `/start`, `/confirm`, `/cancel` and `/sign-out` below that path.

| Action | Body |
| --- | --- |
| `start`, `confirm`, `sign-out` | `version` 1, a new `operation` UUID and the `expectedRevision` from the status |
| `cancel` | `version` 1 and the `operation` of the sign-in to cancel |

The status has `revision`, `state`, `confirmByUtc`, `attempt`, `lastAttempt`,
`remoteSignOut` and `activationPending`. The state is `signed-out`, `signed-in`,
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

## Before activation

The Worker offers sign-in, confirmation, cancellation and sign-out as soon as the guard's settings are named, also while no sender route is set. The status then carries `activationPending: true`, and a confirmed sign-in is shown as "Waiting for activation". No call can start. The route is read at start, so activation ends this state with a Worker restart.

## Verification

```
dotnet run --project tests/independent/personal-sign-in-guard/Checks/PersonalSignInGuard.csproj
dotnet run --project tests/independent/provider-sign-in/ProviderSignIn.csproj
cd frontend/portal && npx vitest run tests/provider-sign-in.unit.tsx
```

The first also covers adding the two grants with
`installation-grants prepare-provider-sign-in` or
`installation-grants enable-provider-sign-in` and the page's requests while only
the service file is set (read, sign-in and cancel). Both sides of the guard's
socket run under one account there, so the socket path and guard account from the
service file, and the Management host's start, are not exercised. Pull request CI
runs it.

All use synthetic data. They make no provider call. They do not verify the
hidden accounts, Touch ID, real OpenAI, a running Management host with the
guard, stopping the sender or cancelling active calls.
