# V04 · Integrated operational observability

The management worker records transition evidence with durable scheduling and accounting writes. An operator can inspect the queue, qualified provider status, financial exposure, verification and review, persistent alerts and current process health. Engineers can follow their own authorized run to its actual stages, context, checks, timing and settlement. V04 has passed private local native acceptance. The native installed journey, rendered interfaces and representative load gates determine integration eligibility. [Acceptance receipt](../verification/v04-runtime-acceptance.md)

## Changes from Milestone I

| Existing mechanism | V04 use |
|---|---|
| ManagementTelemetry and TelemetryJournal | Preserve the established optional management-queue diagnostics. The engineering worker now emits independent spans on actual execution, with durable business events at committed transitions. A read request is unnecessary for event capture. |
| EvidenceProjection and TelemetryEvaluation | Retain typed evidence, identity, window and distribution semantics and historical tests. New operational reads use the actual ledger, dispatch receipts and retained event stream. |
| V02 scheduling and V02.8 accounting | Each committed reservation, lease and settlement produces scoped event evidence inside its transaction. Financial reads select the effect and show independent limits. |
| V03 graph, context and provider receipts | Materialized stage, run, job, input, dispatch and grant identities link stage investigation. Planned stages remain visible with distinct planned funding. An absent execution has no actual charge or duration. |
| Engineering checks and review | Verification outcomes, independently dispatched review decisions, severity counts and revision activity have separate definitions. A successful provider response establishes transport/execution success only. |
| T08 | Existing authorization, outcome corrections, maturity, freezing, suppression and compatible usage controls govern human and adoption reporting. Operational finance and quality use separately named denominators. |

## Operator documentation

- [Select and configure the backend](../../deploy/observability/README.md) and [review the technology decision](../adr/0039-integrated-operational-observability.md).
- [Event catalog, correlation, replay and schema](../verification/v04-observability-contracts.md).
- [Operational instruments and units](../verification/v04-metrics.md) and [dashboard queries and permissions](../verification/v04-dashboard-queries.md).
- [Financial attribution and reconciliation](../verification/v04-financial-observability.md), [quality and drift](../verification/v04-quality-and-drift.md), [alert lifecycle and policies](../verification/v04-alerting.md).
- [Security and retention](../verification/v04-security-and-retention.md) and [editable deployment and data-flow diagrams](../architecture/diagrams.md#v04-telemetry-and-evidence-flow).
- [Paired benchmark and budgets](../verification/v04-performance.md), [requirement matrix](../audit/v1-requirements-matrix.csv), [local evidence](../verification/v04-runtime-acceptance.md) and [live acceptance register](../verification/v03-live-acceptance-register.md).

## Independence and acceptance

Concrete SQL and telemetry transport stay in persistence and worker adapters. Core uses BCL instrumentation and typed evidence. Profile selection, destinations, authorized workspace, retention, query bounds and rules are configurable. Native subscription-first routing is preserved. Neither profile requires a hardware-specific processor, a cloud SDK, a model daemon or a new observability service. Existing management TLS and private-directory constraints continue to apply. Windows management and hosted deployment acceptance remain separate.

Review covered ADRs 0015, 0016, 0019–0021, 0023–0026 and 0028–0038, the G/I drafts, T08 specification, V01 audit and V02/V02.8/V03 acceptance receipts. The new decision supplements ADR 0024. Current architecture, operations, configuration, deployment, audit matrix, roadmap and changelog link the implementation. Historical receipts retain their tested revisions.

## Corrective verification infrastructure

The operator's independent Mac run passed 57 of 58 suites on `ee0057e`. The PostgreSQL prerequisites and both browser journeys ran successfully. The idle CPU gate failed in both completed native benchmark pairs. Their receipts and thresholds remain in the [performance record](../verification/v04-performance.md#completed-native-pairs).

The runner now shares a bounded initialization preflight across the six database-dependent suites. The lifecycle helper covers both T05 lineages, B scheduling, T07 source and restore, reporting, the installed worker and the paired benchmark. It registers cleanup before partial setup, starts PostgreSQL as a foreground child, waits for the private socket to answer and stops and reaps that child. Private diagnostic directories preserve individual attempts. Uncertain shutdown or failure to archive a log retains the owned directory for inspection. A host-wide increase in IPC allocation stops further database work and makes no ownership claim. The six gated categories retain their own authority and qualification requirements. [Operator guide](../troubleshooting.md#disposable-postgresql-verification)

The corrective worker uses a Darwin host-counter adapter with a portable fallback, and the PostgreSQL adapter avoids locking a caught-up delivery cursor. Provider routing and the subscription-first reference default are preserved. These implementation choices add no product configuration or dependency. Review covered ADRs 0016, 0020 and 0039, the telemetry flow, both deployment diagrams, the metrics contract and the requirement and test inventories. The hosted deployment topology and cryptographic contracts are unchanged.

## Extended native performance evidence

Four independent 60-second paired native benchmarks passed
all eight original performance targets. The separate steady-state
measurement also passed.

The registered measurement window has been corrected to 60
seconds without changing runtime behavior, telemetry freshness
or acceptance thresholds. Historical ten-second failures are
retained. No performance exception is required.

See [V04 performance evidence](../verification/v04-performance.md).

## Extended sustained-throughput investigation

Four paired benchmarks covering 800 measured workflows
passed all 32 evaluated performance gates.

The registered benchmark now executes 100 workflows per arm
with a 60-second idle measurement window and both execution
orders. Original thresholds and application behavior remain
unchanged.

Historical failed measurements are retained. Production
capacity and performance qualification remain part of V08.

See [V04 performance evidence](../verification/v04-performance.md).


## Final independent native acceptance

All 59 mandatory native suites and both ordered performance
benchmarks passed on implementation revision
`c80903ea4e4c30c9cb37896f344d09450667bdac`.

All original numerical performance targets remain unchanged.
No exception was granted and no mandatory test was removed.

The subsequent integration receipt changes documentation
only. Previously failed measurements remain recorded.

See [native acceptance](../verification/v04-runtime-acceptance.md)
and [performance evidence](../verification/v04-performance.md).

Production readiness, live-provider qualification and
architectural scheduling scalability remain separate gates.

## Private integration

V04 passed all 59 mandatory native suites on `c80903ea4e4c30c9cb37896f344d09450667bdac` and integrated into private main at `008cf2482a19a285f591667ead21a1d1c29afc4f`. Six separately gated categories remain excluded. Both ordered benchmarks passed all eight original thresholds with 100 measured workflows per arm and 60-second idle windows. The three verification workflows remain manually disabled. [Branch and receipt reconciliation](../verification/v04-runtime-acceptance.md#administrative-closure)
