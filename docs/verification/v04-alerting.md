# V04 incident rules, investigation and delivery

The optional management observability profile starts the evaluator with the management worker and stops it on host shutdown. PostgreSQL stores rule versions, incident state, transition history and delivery acknowledgements. No rule can admit work, acquire a provider, change an allowance or perform an operational stop.

## Configure and investigate

All routes below follow `/api/v1/workspaces/{workspace}/observability`. They require current workspace administrator membership and the `workspace:admin` grant. The store rechecks membership under the scheduler lock for rule creation and acknowledgement. Send a bounded JSON body with an explicit Content-Length to the policy route.

| Route | Meaning |
| --- | --- |
| `POST /policies/{rule}` | Append the next immutable version. The server records the opaque actor and database time. Versions start at 1. A conflicting version returns 409. |
| `GET /policies` | Current version of each rule in this workspace. |
| `GET /policies/{rule}/versions?after=0` | Next 32 versions, including author and recording time. Use the greatest returned version as the next cursor. |
| `GET /incidents` | Current measured value, valid sample count, drift status, open/evaluation times, severity, fingerprint, state, incident revision and applied policy version. |
| `POST /incidents/{rule}/ack?revision=N` | Acknowledge a currently open or escalated incident. A stale or repeated request gets 409. |
| `GET /incidents/{rule}/history` | Most recent 256 transitions, including acknowledgement principal, delivery attempts, last receipt and status. |
| `GET /notifications` | Most recent 256 delivered local inbox messages for the workspace. |

For example, create a new rule UUID and send this body using the same UUID in the path. The threshold and evaluation window are illustrative choices for a disposable local rehearsal.

```json
{
  "rule": "f6f8cbae-b5e7-4df2-b5dc-c2ff6fe783ae",
  "version": 1,
  "metric": "ReconciliationBacklog",
  "enabled": true,
  "windowSeconds": 3600,
  "minimumSamples": 1,
  "threshold": 1,
  "atOrAbove": true,
  "severity": 2,
  "escalateSeconds": 900
}
```

## Rule catalog

| Condition | Source and units |
| --- | --- |
| Queue age, unresolved effects | `QueueAgeSeconds` reads the oldest currently eligible scoped job across admissions. `ReconciliationBacklog` counts scoped jobs awaiting reconciliation. Each is one observed snapshot. |
| Financial holds, spend, discrepancies | `HeldUsd` reads current workspace funding balances. `SettledUsd` and `SettlementDiscrepancies` read the window's parent-admission cohort. Incomplete charge coverage leaves spend unknown. |
| Sustained operational failure and intervention | `FailureRate`, `VerificationPassRate`, `FirstPassRate`, `ClarificationRate` use eligible, privacy-screened operational quality rows. `Timeouts` counts persisted timed-out responses among observed dispatches. A fraction uses 0–1. |
| Matched quality, cost, tokens, latency, throughput, routing, provider failure, context budget | Supply the explicit attributable baseline and its version as specified in the [drift definitions](v04-quality-and-drift.md). The server verifies the reference cohort. |
| Instance resource pressure | `WorkingSetBytes`, `StorageFreeBytes`, `ProcessCpuCores` use actual process/volume observations. Only the deployment-designated `operationsWorkspace` may configure instance-wide rules. |
| Worker, database, provider availability | `WorkerUnavailable` checks worker readiness against configured capacity. `DatabaseUnavailable` uses the non-generating database probe. `UnavailableProviders` requires a known health state for each provider. Stale or unqualified observations remain unknown. |
| Ingestion and export | `SampleFailures`, `TelemetryLoss`, `ExportFailures` use changes in process-local counters over the evaluation window. At least two points from the same process are required. |
| Service outage | `ServiceUnavailable` observes the management queue readiness signal used by `/health/ready`. A completely stopped management service cannot observe or deliver its own outage. An independent watchdog is required for that case. PostgreSQL outages delay durable transitions until storage is reachable. |

Each evaluation uses the UTC evaluation window, minimum sample count, threshold direction and rule version. Readouts show the measured value and sample count. Missing, stale, out-of-order and identity-invalid observations keep an ongoing condition active. An acknowledged condition can recover on a later healthy observation. A continuing unacknowledged condition escalates after its configured duration. A new rule version supplies attributable severity changes. Rules that have been disabled keep their last incident history.

The fingerprint is the pair of workspace and rule UUIDs. State updates and their transition outbox entry are committed together under a transaction-scoped lock. Pollers deduplicate by fingerprint, revision and current rule version. Equal or older evaluation cycles cannot rewind state. The loop handles 32 rules at a time, polls every five seconds, and resumes from persisted state after process restart. Each workspace can configure up to 32 rule identities, each with up to 1,024 immutable versions.

## Delivery and outages

`notificationDestination` selects `local-inbox` or `local-log`. Both expose the committed delivery receipt in the local inbox. Local log additionally submits a structured event containing only the workspace, rule, revision, transition and severity to the configured management logger. A separately qualified destination can implement `IIncidentNotificationSink`. The default distribution does not contact an external notification service. Inspect the deployment logger's own sinks before opting into local logging.

Delivery uses an expiring claim followed by an acknowledgement fenced by attempt number. Up to 32 messages are processed per pass. A recipient must deduplicate the workspace/rule/revision key when its acknowledgement is lost. Delivery has a ten-second cancellation deadline, 60-second crash visibility timeout, and exponential retry delays with a maximum of eight attempts. Repeated failure or an unknown last delivery at that limit preserves an exhausted transition. History retains per-transition attempt count, latest status and successful receipt time. It does not retain raw recipient errors or per-attempt response bodies. Retention deletes at most 128 delivered transitions per sweep. Outstanding deliveries and unresolved incidents survive expiry. A local inbox receipt proves its commit, not that a human read it.

## Verification

The registered Observability executable checks opening, repeat samples, escalation, severity change, stale acknowledgement, missing measurement, restart serialization, recovery, late evaluations and reopening. The PostgreSQL 17.5 WASM check executed actual production SQL literals with runtime privileges. Policy scope and version, rollback, duplicate claim exclusion, delivery failure/retry, stale acknowledgement and expiry passed. It does not certify Npgsql or cross-process locking. The installed mixed subscription/metered journey adds authenticated policy creation, malicious extra field rejection, workspace denial, financial opening from actual charges, acknowledged restart, explicit version change, recovery, local inbox and delivery fault injection. [Installed and native status](v04-runtime-acceptance.md)
