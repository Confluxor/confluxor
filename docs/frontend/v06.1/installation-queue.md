# Installation diagnostic queue

The optional console shows the diagnostic queue under Installation administration at `/console/admin`. The equivalent CLI command is `orchestrix platform queue`. Both use `GET /api/v1/platform/queue` with a current linked human identity, token scope `platform:queue:read` and an active `installation.queue.read` grant. Installation authorization is independent of workspace membership and of the generic installation observability grant. The operator enrolls the grant through the existing installation activation procedure. [Installation grants](integrated-management.md#installation-reads)

The request accepts no query or body. The no-store response contains only these version 1 fields.

| Field | Meaning |
|---|---|
| `version` | Wire version 1 |
| `observedAtUtc` | Worker UTC time when the queue snapshot was read |
| `ready` | Current Worker queue lifecycle readiness at that instant |
| `capacity` | Configured maximum retained diagnostic records, between 1 and 4,096 |
| `queuedChecks` | Retained diagnostics awaiting completion |
| `completedChecks` | Retained completed diagnostics, which still occupy capacity |

The queue lock gives one consistent read of the bounded snapshot already used by the installed Worker. Readiness describes the local queue lifecycle. Admission and dispatch switches continue to govern intake and processing separately. The aggregate contains no task IDs, workspace facts, actor data, paths or credential material. The read opens no provider adapter, contacts no inference recipient and changes no queue state. The Worker classifies the read under Operational Monitoring, journals intent with the exact response digest, holds the active grant through the bounded response handoff, validates the current recipient, and journals the completed server-side write.

The existing machine endpoints continue to submit a synthetic check, inspect its receipt by ID and read optional per-check telemetry using their original reader/submitter credentials. The human console and CLI offer aggregate observation and refresh. The machine endpoint runner retains the original behavior and independently checks credential separation. [Original route inventory](baseline-routes.json) · [Acceptance mapping](acceptance.json)

```mermaid
flowchart LR
  H[Human Admin or CLI] --> A[Current identity scope and installation grant]
  A --> V[Bounded read and authorized response handoff]
  V --> Q[Worker-local durable diagnostic queue]
  V --> J[Existing durable governance journal]
  M[Machine reader or submitter] --> S[Protected machine API]
  S --> Q
```

## Verification

| Check | Evidence |
|---|---|
| Focused real queue storage, Kestrel route and CLI | The stock .NET 10 fixture passed 13 assertions. It reopens actual queue state, checks bounded counts and response shape, tests authority and request boundaries, recovers the same counts through the CLI and verifies the response digest and withdrawal behavior with a synthetic journal. |
| Portal | Four new focused component and contract tests passed, along with 48 existing installation tests. The cases include grant gating, a read-only action, outage/recovery and withdrawal. The full portal unit run passed all 700 exact listed cases across 29 files. The production portal build and lint also passed. |
| Installed Worker and PostgreSQL | The native fixture exercises signed human tokens, reader and submitter separation, exact archived intent and handoff, CLI parity, restart and grant withdrawal. This fixture was not started in the current sandbox because native PostgreSQL qualification was already blocked. |
| Installed browser | Native browser and final-candidate acceptance are pending. |

From the repository root, run the focused HTTP and CLI fixture with `dotnet run --project tests/independent/installation-queue/Queue.csproj`. On macOS use `TMPDIR=/private/tmp` for canonical state paths. Run `npm --prefix frontend/portal run test -- tests/installation-queue.unit.tsx tests/installation.unit.tsx` for the component checks. With the stock native PostgreSQL 17 fixture prerequisites available, run `python3 -B tests/independent/installation-queue/installed.py`.

No new dependency, deployment default, credential backend, provider, or platform-specific product path was introduced. The original subscription-first deployment is unaffected.
