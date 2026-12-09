# Installation trust observation

Installation administration at `/console/admin` and `orchestrix platform trust` read `GET /api/v1/platform/trust`. The operation requires a current linked human identity, the token scope `platform:trust:read` and the independently activated grant `installation.trust.read`. It accepts no query or body. The response is no-store. The existing installation disclosure boundary binds the response digest to the canonical recipient, rechecks the grant, bearer and any configured running credential epoch at handoff and records the completed server-side write. A withdrawn TLS-only epoch prevents returning trust data even when the original connection and token passed authentication. [Boundary verification](../../verification/v06-installation-read-epoch.md) Workspace administration and the general installation observability grant cannot substitute for trust authority. [Installation grants](integrated-management.md#installation-reads)

| Version 1 group | Meaning |
| --- | --- |
| `policy` | The effective installed identity policy version and separate minimum requirements for transport and token signature. |
| `transport` | Key-establishment evidence used to authorize the current request, the policy assessment, and the TLS version observed on the Worker hop when available. |
| `requestTokenSignatureAssessment` | The signature of the current accepted request token met the installed signature policy. The credential-free health endpoint continues to report `Unverified` for token signature. |
| `access` | The latest sample from the current Worker process. It can be `unavailable`, `awaiting-sample`, `current` or `stale`. |

Direct listener evidence uses the stock classical assessment. An admitted authenticated ingress can supply existing verified hybrid evidence. The Worker obtains source and protocol from trusted server-side features. `workerTlsVersion` identifies the protocol on the Worker connection only. For authenticated ingress, it identifies the ingress-to-Worker hop. The projection does not expose a general client-side TLS version, cipher suite, algorithm group, peer, certificate, key, user or workspace identity. TLS 1.3 by itself yields the normal classical assessment on the direct listener.

A retained sample reports `observedAtUtc` and exact nonnegative decimal strings for `http401` and `http403`. The values count the HTTP response codes observed after the management handler since this Worker process started. The counters cover requests that reach that handler, so TLS failures, pre-handler ingress denials and rejected request origins are outside their scope. They describe HTTP responses and are distinct from classified durable audit decisions. Sampling disabled or awaiting its first point yields null counters and time. Zero is a measured value. Samples older than twice the sampling interval retain their original values with stale status. A restart starts a new process counter series.

```mermaid
flowchart LR
  H[Human Admin or CLI] --> A[Trust grant and current identity scope]
  A --> V[Bounded trust projection and grant-checked handoff]
  P[Installed identity policy] --> V
  T[Trusted listener or authenticated ingress feature] --> V
  E[Current running credential epoch when configured] --> V
  S[Optional Worker runtime response sample] --> V
  V --> J[Existing durable disclosure journal]
```

## Verification

The focused .NET fixture uses Kestrel, the production installation routes and transport mapper, a real runtime sampler, and the headless CLI. It passed 19 checks for scope, current grant and token withdrawal, exact response digest, retained counters, freshness and optional sampling. It supplies fixture-only handshake metadata and uses a synthetic governance journal. The initial certificate creation attempt stopped before Kestrel because the managed macOS sandbox could not create an ephemeral Keychain. No native retry was made.

The portal passed four focused trust cases as part of 717 exact unit cases. Queue and trust each met the enforced 90% line and 85% branch coverage thresholds. Both recorded 100% line and branch coverage. The portal production build and lint passed after correcting inferred string types in the first type-check attempt.

On a host with stock native prerequisites, `python3 -B tests/independent/installation-trust/installed.py` checks real negotiated TLS against the published Worker’s trust response, validates signed human auth, compares exact admitted 401/403 counts, reads the PostgreSQL audit archive and verifies CLI parity and withdrawal. The case was enumerated only. Native PostgreSQL, verified ingress transport and installed browser qualification remain separate evidence.

No dependency, credential setting, trust source, deployment default, provider or platform-specific product path was added. The original subscription-first deployment remains available. [Acceptance mapping](acceptance.json) · [Focused fixture](../../../tests/independent/installation-trust/Program.cs)
