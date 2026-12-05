# V04 · Integrated operational observability

The management worker records transition evidence with durable scheduling and accounting writes. An operator can inspect the queue, qualified provider status, financial exposure, verification and review, persistent alerts and current process health. Engineers can follow their own authorized run to its actual stages, context, checks, timing and settlement. V04 is a private candidate. The native installed journey, rendered interfaces and representative load gates determine integration eligibility. [Acceptance receipt](../verification/v04-runtime-acceptance.md)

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
