# V04 paired runtime benchmark

## Provisional development targets, fixed before running the workload

The reference host has 24 GB of unified memory and runs remote inference. Allocate up to 128 MiB additional worker RSS and 2 percentage points of one CPU core while idle. Allow 256 MiB additional peak worker RSS under load, at most 15% throughput loss, p95 scoped query below 500 ms and p95 event visibility below one second. Require zero missing committed financial/transition events and zero drops during a healthy run within configured capacity. The failure arm permits counted optional signal loss. Do not average per-run percentiles. Use at least 20 requests per percentile and show sample count. These are engineering targets pending reference-host evidence.

Both arms retain the same database migrations, transactional evidence capture, preventive accounting and verification policy. Only the optional listener, sampler and exports vary. PostgreSQL physical size includes allocation granularity, indexes and shared activity. A single run cannot establish steady-state retention cost. Take repeated pairs on the same idle native machine and report the arm order, variance, worker count, CPU architecture and configuration.

## Reproducing the measurement

Use the [complete verification command](v04-runtime-acceptance.md#native-verification) for the acceptance gate. The isolated benchmark supports these invocations from the candidate checkout with the PostgreSQL 17 utilities on PATH.

```sh
python3 -I -B benchmarks/observability_profile_probe.py
python3 -I -B benchmarks/observability_runtime.py --runs 20 --idle-seconds 10
python3 -I -B benchmarks/observability_runtime.py --runs 20 --idle-seconds 10 --enabled-first
```

The short probe uses one qualified author and one independent reviewer per workflow. It exercises subscription/subscription, metered/metered, subscription/metered and local/local fixture routes over loopback TLS. Each arm uses four separate processes with a 100 ms RSS polling interval. It also verifies successful logs and trace delivery to a scoped OTLP/HTTP receiver and rejects a different trust root before sending evidence. Its scheduler and evidence store run in memory. Sampling and the on-disk operational cache are exercised. The paired installed gate uses the published worker, authenticated management over TLS, disposable PostgreSQL 17, two engineering workers and two concurrent clients. It warms each arm, then executes 15 Analyze and five Build workflows. Both arms retain transactional scheduling, verification, audit and financial evidence. The enabled arm adds a scoped loopback OTLP/HTTPS receiver, resource sampler, bounded cache and task investigation reads.

The installed receipt contains parent queued or deferred residence before its first claim (adjacent committed database timestamps, excluding clarification and child jobs), client-monotonic workflow wall time, database growth, retained sample file growth, produced event rate and matching receiver sequences. Each paginated investigation also checks exact sequence identity against PostgreSQL. It checks the 20 post-commit admission reads independently of the load timing. Receiver throughput includes queue drainage. The failure arm injects HTTP 503, completes an engineering run during receiver outage, restarts the worker and its disposable PostgreSQL cluster, delays each retry response and verifies all committed run sequences reached the receiver. Separate deterministic checks exercise duplicate delivery, permanent quarantine, saturated buffers and redaction. No synthetic provider cost enters real spending. Detailed machine-readable receipts stay in ignored `diagnostics/v04`.

The initial short probe measured the first 1.5 seconds after sampler startup. That interval includes initialization. It showed 0.0033 versus 0.0614 CPU cores across four workflows per arm. Subsequent runs retain that reading as `startupCpu` and separately measure the following five idle seconds as `idleCpu`. The installed workload uses its original ten-second idle interval and the original acceptance targets. Resource readings for this sandbox describe a 24 GB Apple M5 Pro Mac mini, macOS 27.2.1 arm64, .NET SDK 10.0.404. The installed PostgreSQL client is 17.12.

## Supplemental transaction and scoped-query measurement

The single-process PostgreSQL 17.5 WebAssembly fixture ran on macOS 27.2.1 arm64 with Node 26.13.1 and PGlite 0.3.14. It committed one workspace bootstrap and eight warm-up invitations, then measured 64 invitations for distinct synthetic members. Each transaction used the production membership INSERT, stream allocation and outbox INSERT SQL. Immediately after each commit acknowledgement, a separate workspace-scoped query read the expected source ID and sequence using the production cursor query. An independent join reconciled all 64 measured receipts with their emitted events. No measured effect was missing or duplicated. [Fixture and pinned dependency bootstrap](v04-observability-contracts.md#supplemental-sql-verification)

| SQL-only interval, milliseconds | Samples | p50 | p95 |
| --- | ---: | ---: | ---: |
| Transaction start through commit acknowledgement, including the membership write | 64 | 0.351 | 0.442 |
| Stream allocation and event insertion inside the transaction | 64 | 0.171 | 0.212 |
| Commit acknowledgement through completion of the first scoped query | 64 | 0.090 | 0.117 |
| Transaction start through visibility in the scoped query | 64 | 0.441 | 0.576 |

Durations use the monotonic Node clock and nearest-rank quantiles of individual effects. The same process issued one operation at a time against an in-memory database. The first reader used the same database session after the write transaction ended. Combined PostgreSQL allocation for the event and stream tables, including their indexes, grew from 114,688 to 147,456 bytes over the 64 measured commits. This 32,768-byte delta reflects page allocation in the fixture. Worker scheduling, Npgsql transport, cross-session visibility, durable disk flush, HTTP authorization, OTLP export and contention require the installed benchmark. The paired overhead targets remain open.

The measured invocation exited 0 from the task checkout.

```sh
node tests/independent/persistence/v04-schema-check.mjs /private/tmp/v04-sqlcheck/node_modules/@electric-sql/pglite/dist/index.js
```
