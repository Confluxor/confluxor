# V09 corrective personal installation candidate

[ADR 0049](../adr/0049-local-first-personal-identity-and-on-demand-privilege-elevation.md) supersedes the earlier required user-presence step for ordinary local personal use. The owner closed all applicable V09 local acceptance obligations at integrated commit `3c3a4f367ce426e0d1c22ced21dfa5b4b3dee8f1`, tree `7e79d2635660e585d4fc7320b49e9f2ada548b4e`. The detailed [installed ledger](../../milestones/milestone-v09-execution.md#4-mandatory-acceptance-ledger-v09-f-independent-verifier) preserves its earlier checkpoint observations and per-run scope; later owner closure supersedes its overall status. V09.1–V09.3 remain separate gates. Accepted V07 and V08 artifacts, verification and profile state retain their original scope.

## Implemented boundaries

The native setup verifies the existing macOS account and a private installation. Its durable installation identifier is the internal local principal. The Host creates a per-installation account credential in protected storage. On ordinary restart it checks the existing enrollment and refuses incomplete, changed or legacy credentials rather than opening the installation under a different owner. Existing named profile selection keeps separate state, database, listener trust and LaunchAgent labels. It leaves a retained default profile available to its historic package.

The CLI resolves the canonical account home, reads the selected profile through the existing descriptor-checked private reader and verifies the exact loopback certificate. The native portal uses a nonpersistent webview and a main-frame, exact-origin bridge. The native wrapper reads the private proof, checks the certificate and disables redirects for the exchange. It returns only a scoped short-lived session to the bundled portal. Browser-origin credential exchange, anonymous loopback, mismatched proof, revoked proof and expired or previous-process sessions fail closed. The account proof is a reusable OS-custodied capability carried only over the pinned native connection. A process with unrestricted access to the same account can exercise that account's authority. Do not give agent workloads access to the profile, launcher credentials or the native bridge.

The existing bootstrap fence and audit journal still distinguish normal sessions from bootstrap authority. The new personal account exchange does not issue exception authority. The CLI and native portal bootstrap against current durable owner evidence. Managed installations retain their separate explicit issuer and owner reauthentication. Historical interactive-wire tests remain valid for their compatibility path.

## Prepare a named personal fixture

Use the exact installed candidate after the bounded checks and package verification. These examples refer to the proposed reference-Mac fixture and are not a package-install authorization.

```sh
/Applications/Confluxor/host/ConfluxorHost local --profile v09 prepare --rehearsal
/Applications/Confluxor/host/ConfluxorHost local --profile v09 start --engineering-setup
/Applications/Confluxor/host/ConfluxorHost local --profile v09 portal
/usr/local/lib/confluxor/cli/confluxor local --profile v09
```

Use the installed portal to choose the workspace, then use the CLI to create/select the authorized personal project while effects remain closed. The independent PostgreSQL rehearsal purpose uses the existing PostgreSQL 17 toolchain, separate test login and database names, SCRAM and verified TLS. Preserve any failure and the previous profile. Do not use the historical plaintext loopback test profile for this exercise.

Stop the selected service before switching to the audited engineering configuration. Under its private `profile/engineering` directory place `selection.json`, `catalog.json` and `profiles.json` with owner-private permissions. The selection binds `version: 1`, `installation` from the selected profile preparation output, `catalogSha256` and `profilePolicySha256`. Set admission and dispatch to `true` only after the operator authorizes those effects and supplies the pinned execution provisioning below. Add `localBuildSha256` for the existing pinned `build.json`, and place local source policies and artifacts in separate `sources` and `artifacts` directories. `guardedApply: true` separately permits exact authorized local delivery. Optional qualified gateway trust uses an independently approved `gateway-public.der` and `gatewayTrustKeySha256`. Pin the selection file itself and start with:

```sh
/Applications/Confluxor/host/ConfluxorHost local --profile v09 start --engineering-profile "$HOME/.confluxor-local-profiles/v09/profile/engineering/selection.json" --sha256 APPROVED_SELECTION_SHA256
```

The selected account and scope do not add provider grants. The runtime uses the stock management API, catalog, project and source policies, exact intent, scheduler and ledger, Docker containment where separately qualified, protected checks and guarded delivery. The deterministic catalog is restricted to the dedicated TLS rehearsal database and cannot add other inference routes. Publication remains closed in the personal V09 mode. Managed ticket and multi-user acceptance remain separate.

### Managed compute provisioning

On POSIX, an installation operator can select a private JSON compute plan using
`CONFLUXOR_MANAGEMENT_COMPUTE_PROVISIONING_FILE` and
`CONFLUXOR_MANAGEMENT_COMPUTE_PROVISIONING_SHA256`. Set both before enabling
dispatch on a managed TLS rehearsal deployment. With dispatch closed, a
source-only managed checkpoint can run prior to compute provisioning.

The version-1 document contains `installation`, `workspace`, `administrator`,
`catalog` (the exact selected catalog SHA-256), `providers` (enabled provider ID
and funding), and `capacity` (existing scheduler account definitions). Use
distinct immutable IDs. Declare global and per-provider `ConcurrentExecutions`
and `OutputTokens` at bounded positive integer limits. Optional input, total
token and local compute limits use the same scheduler definitions. The selected
catalog and provider fields prevent a plan from selecting new routes. The
administrator must have current administrator membership in the catalog
workspace and a verified, unrevoked managed identity. The Worker checks
the identity and the pinned operator file again before commit. Matching
definitions replay exactly, conflicts abort the entire transaction, and missing
definitions cannot be added while active or uncertain dispatch may exist.

This path writes installation-wide compute constraints only. Use the existing
workspace administration path to grant each authorized member a separate
allowance. For deterministic local qualification specify USD explicitly as
zero. Do not omit the amount. Metered funding accounts, provider qualification,
repository authority and execution permissions retain their own approval and
effect-time checks.

### Approve personal execution provisioning

Create an owner-private `profile/engineering/provisioning.json` in the selected
installation. Pin its SHA-256 as `provisioningSha256` in the existing
`selection.json`. The normal named Host start checks both pins. The Worker binds
the plan to the catalog, the durable personal workspace, the installation owner
and its currently enabled provider registrations before listening or dispatching.

The version-1 document has these required fields.

| Field | Value |
| --- | --- |
| `version` | `1` |
| `installation` | The exact installation UUID reported by named preparation |
| `workspace` | The claimed personal workspace UUID |
| `operation` | A fresh UUID for this exact approval. Retain it for restart and retry |
| `memberUsd` | An explicit internal member allowance. The deterministic rehearsal requires `0` |
| `providers` | Entries with `id` and `funding` matching enabled catalog provider capabilities. The deterministic rehearsal has one `offline-rehearsal` entry with funding `Local` |
| `capacity` | Immutable capacity rows. Each has a unique stable `id`, `scope` of `Global` or `Provider`, provider `scopeId` for provider rows, `resource` with `kind`, and finite `limit` |

Include global and provider rows for both `ConcurrentExecutions` and
`OutputTokens`. The single-writer V09 rehearsal uses limit `1` on both concurrency
rows and `40960` on both output-token rows. That budget covers two bounded
author/reviewer pairs and the terminal verification lease at 8192 tokens each.
A partitioned Build also needs two concurrent slots. The rehearsal only accepts
these two resource kinds, a zero-dollar allowance, the deterministic-only
catalog, and the dedicated VerifyFull test database.

The normal scheduler and allowance transitions configure these accounts in one
production PostgreSQL transaction. Reusing the same IDs and plan is idempotent.
Missing exact rows can be completed. Existing conflicting limits, another
workspace, an unrelated allowance grant, or withdrawn owner authority stop
startup without partial provisioning. A pinned explicit start can install the
plan with admission and dispatch off for review. Ordinary start remains closed.

Provider funding is declared independently of compute limits. The provisioner
creates compute accounts and an internal member allowance. Paid, prepaid or
subscription routes still need their separately configured provider qualification,
authoritative prices or quota, matching funding accounts and effect authorization.
The rehearsal creates no paid provider or spending account. An ordinary account
session alone cannot enable this provisioning operation. The approved private
files and named Host start are the deployment authorization boundary.

## Elevated operations

Start and run as the ordinary account. If a system package requires administrator approval, confirm that one operation in the OS Installer. If a different exact operation has no safe delegation, stop and perform it separately through the documented native administration interface. Confluxor contains no general elevation path, and neither the Worker nor its agents receive an administrator credential.

## Verification status

See the [V09 verification record](../verification/v09-local-first-correction.md). Earlier receipts keep their exact revisions. The candidate adds focused account proof, native client routing and profile checks. Prior owner-native listener, PostgreSQL rehearsal and installed identity receipts remain scoped to their tested revision. The two failed installed Build intents and baselines remain immutable. The first source selection included an unsupported JSON file. The second passed planning and reached the member-allowance gate. The corrected package requires a new installed witness for the provisioning and complete deterministic Build journey.
