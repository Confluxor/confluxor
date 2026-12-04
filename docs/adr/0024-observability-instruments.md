# ADR 0024 · Observability instruments and reference overhead

**Status** Private proposal. The local candidate and measurement plan are unverified.
Backend selection is pending.

## Decision

Use typed, allowlisted events as the application boundary. Correlate by opaque
scope, task, job, execution and attempt IDs. Record provider, model, reported
version, task class, data set and policy through trusted catalogue aliases.
Missing version stays null. Keep high-cardinality identities in scoped event
and trace records. For future aggregate instruments, use low-cardinality
dimensions with explicit units and coverage. Keep retention and capacity
operator-configured. Use G's authenticated loopback path for local task reads.

| Instrument | Input | Units and placement |
| --- | --- | --- |
| Lifecycle trace | Durable stage sequence and timestamp where available. G supplies sampled queue status. | Ordered evidence events with correlation IDs. |
| Duration distribution | Queue-to-attempt duration and coordination duration. | Ticks internally. Report sample count and p50/p95, convert to milliseconds at presentation. |
| Accounting and quota | B reservations, verified actuals, capacity accounts and typed quota windows. | Exact decimal values per resource and currency/window. Shared quota remains snapshot evidence. |
| Quality and drift | Independent decisions and reviewed fixtures with immutable cohort/baseline identifiers. | Counts and fractions with explicit sample sizes. |
| Operational health | On-demand G readiness and process metrics. Scheduled queue depth/age and storage sampling are future work. | Depth, age, CPU time, RSS, allocated storage and dropped event count. |
| Alerts | Samples evaluated against a pinned rule and prior scoped state. | Local transition and stable rule/task identity. Delivery and acknowledgement need a chosen sink. |

The candidate uses an in-memory read model and a local JSON projection. A later
durable adapter may rebuild events from retained source evidence or persist
only the same allowlist. Preserve producer timestamps and stable deduplication
keys across retry. An external instrument must pass field-level disclosure
review and least-privilege scope tests before connection. Transport stays under
the existing TLS policy and [ADR 0020](0020-cryptographic-agility-and-post-quantum-readiness.md).

## Backend selection

| Candidate | Storage and retention | Cost, licence and operations to compare |
| --- | --- | --- |
| In-process read model plus existing PostgreSQL | Local bounded development view. A database adapter would need separate schema, purpose and pruning policy. | Minimal additional processes. Measure contention and storage. Review all new adapter dependencies before distribution. |
| Prometheus-compatible metrics with optional Grafana UI | Time-series metrics. Requires a separate scoped history/trace solution for individual task evidence. | Measure series count, scrape/write overhead, disk, retention and operator time. Check exact builds, licences and plugins before adoption. |
| OpenObserve or comparable consolidated backend | Evaluate unified event, metric and trace retention, indexing and scope controls against synthetic data. | Compare store, backup and query costs, native and container targets, operational burden and exact-version licence/redistribution terms. |

Review capability, licence and dependency evidence for specific proposed
versions before selecting a backend. Keep provider and deployment choices
independent. No new telemetry services or dependencies enter this candidate.

## Mac mini measurement protocol

After execution is authorised, use native ARM64 on the reference Mac mini.
Record hardware, RAM, filesystem, free space, OS, .NET and candidate revision,
power state, background load, certificate mode, sampling cadence and workload
seed. Compare identical candidate processes with I disabled and enabled. Pin
duration, event capacity, retention, thresholds and deployment budgets before
measurement. Use the same local scratch queue setup and synthetic workload in
both arms. Use fixed idle windows and fixed-rate authenticated G status reads,
queue admissions and drill-downs, with separate warmup and repeated paired
measurements. Include a fill, expiry and replay workload for the journal. Use H's
queue benchmark for queue-only context and a separate in-process B/F projection
workload to isolate producer cost. Use synthetic evidence only.

Capture process CPU time relative to elapsed time, RSS and allocation high-water
marks, queue file growth, telemetry storage growth, throughput, event loss,
admission latency, and p50/p95 ingestion and query latency. Report workload
sizes and per-run distributions, paired deltas, variance and sampling
overhead. Measure integration and resource deltas with identical polling across
both arms, and report enabled-only drill-down latency separately. When comparing
a durable backend, measure growth against retained event bytes, expiry and
compaction lag, restart recovery, backup cost, and deployment-specific resource
costs. No cost or overhead threshold is accepted yet. Collect independent
native and container evidence for each proposed deployment target; Windows
management remains blocked by the G state/key boundary.
