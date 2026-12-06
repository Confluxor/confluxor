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


## Fixed implementation measurements

At `402e790313271e1e26858ee162f358eab4ce0a7a`, the registered qualified workflow probe passed eight actual synthetic workflows, with two loopback dispatches per workflow. The table gives arithmetic means of four processes per arm, in off-then-on order. Each process was sampled during a 1.5-second initialization interval and a subsequent five-second idle interval. Load covers one complete qualified workflow. Per-process peak RSS is the highest 100 ms sample. These short runs include JIT, host scheduling and fixture variability. Eight workflows do not support a stable p95 or an estimate of production capacity.

| Probe measurement | Optional signals off | Optional signals on |
|---|---:|---:|
| Startup CPU (cores) | 0.0032 | 0.0621 |
| Idle CPU (cores) | 0.0015 | 0.0469 |
| Idle RSS (MiB) | 47.9648 | 64.3008 |
| Load CPU (cores) | 0.6135 | 0.7193 |
| Highest sampled load RSS per process (MiB) | 99.9883 | 106.8203 |
| Wall time per workflow (s) | 1.6669 | 2.1024 |
| Operational history file size per process (bytes) | 0.0000 | 18856.0000 |
| Serial workflows/s over measured load intervals | 0.5999 | 0.4756 |

On this one-second short probe, idle CPU increased by 4.54 percentage points of one core, above the provisional 2-point budget. The memory deltas were below their provisional budgets. Observed throughput loss on this probe was 20.71%, above the provisional 15% budget (a negative value indicates a faster measured enabled arm). The operational file footprint excludes candidates, shared dependencies, database storage and WAL. The enabled arm retained 108 spans across the four processes. Each enabled workflow verified a linked worker span and two actual inference spans.

A second execution of the PostgreSQL 17.5 WASM fixture against this commit found 64/64 effects, no loss and 32,768 bytes of growth. Standalone outbox work took 0.181/0.252 ms p50/p95, complete business-plus-outbox transactions took 0.374/0.463 ms, scoped reads after commit took 0.095/0.124 ms, and begin through visible read took 0.470/0.589 ms. These are one-process, in-memory database times. The native installed benchmark failed before its first arm during `initdb`. Its CPU, RSS, throughput, export, storage, end-to-end visibility and query budgets remain unverified. The provisional thresholds above retain their original values.

## Idle CPU investigation

A temporary .NET 10 probe ran the production sampler at a one-second cadence on the same Mac. It measured optional-off then optional-on for 30 seconds each, with the initial 1.5 seconds recorded separately. The off arm consumed 22.824 ms CPU over 30.014 s (0.000760 cores), and the on arm consumed 737.964 ms over 30.013 s (0.024588 cores). RSS increased from 50,036,736 to 76,005,376 bytes. The observed delta of 2.38 percentage points of one core exceeded the provisional two-point budget. The six five-second windows in the enabled arm used 215.2, 133.6, 93.7, 80.7, 90.8 and 123.0 ms CPU. One sequential pair gives limited precision.

A separate 35-iteration Release microprobe on the same host measured about 6.22 ms of CPU per network sample, including 5.77 ms in interface enumeration. Process and volume queries each cost under 0.012 ms per call. Source-generated serialization did not measurably reduce the cost in the isolated comparison. Network enumeration accounts for only part of the observed CPU delta. The production sampler retained its measurement semantics and its original thresholds. The installed paired benchmark is still required to determine overhead with durable storage and the exporter. Local diagnostic logs and the two temporary probe projects remain under `/private/tmp/v04-sampler-host` and `/private/tmp/v04-sampler-probe`.

An enabled-first repeat of the same four qualified workflows per arm exited 0. Off and on mean idle CPU were 0.0014 and 0.0463 cores (delta 4.50 points). Mean wall time per workflow was 1.8184 and 1.6880 s respectively (throughput loss -7.72%). Across the two short pairs, the CPU and throughput observations do not establish the representative budget gate. Both results are retained. Reproduce the reverse order with the following command from the candidate checkout.

```sh
for mode in on off; do ORCHESTRIX_TEST_TELEMETRY_PROBE="$mode" DOTNET_USE_POLLING_FILE_WATCHER=1 python3 -I -B -m unittest discover -s tests/independent/engineering -p test_qualified_tls.py || exit 1; done
```

## Completed native pairs

Both receipts identify `ee0057e9f3002deda1023c6833b6d07fb6b7f4b9`. Each ran off then on, with two engineering workers, two concurrent clients, 20 workflows per arm and a one-second sample cadence. The ten-second idle measurement begins after worker readiness and before the workflow warm-up. The CPU counter is for the published worker process. Database and receiver process CPU are outside that counter.

| Native receipt under `diagnostics/v04/` | Idle cores off → on | Additional idle cores | Additional RSS idle / peak load (MiB) | Throughput loss | Visibility / query p95 (ms) |
|---|---:|---:|---:|---:|---:|
| `paired-u68byryv/summary.json` | 0.186648 → 0.223624 | 0.036976 | 7.44 / 7.14 | −0.71% | 62.23 / 64.99 |
| `paired-6zrh1_yw/summary.json` | 0.174622 → 0.215770 | 0.041148 | 7.38 / 8.27 | −28.86% | 62.16 / 66.41 |

Each enabled arm received all 570 measured events with zero page discrepancies, missing events, duplicate deliveries, healthy trace drops or expired undelivered events. Each recovered a backlog of 20 events after an outage and physical database and worker restart. Negative throughput loss denotes higher measured throughput in the enabled arm. Both pairs failed only the 0.02-core idle target. These measurements retain the original thresholds.

### Empty durable delivery polls

On the earlier path, even a caught-up, registered consumer entered a write transaction, attempted registration, locked the cursor row, read an empty page and committed. The PostgreSQL adapter now tests the existing workspace/destination cursor and absence of retained rows above it in one read-only statement. A new destination or a pending event still uses the locked transaction. A concurrent commit after the read remains eligible on the next poll. A pruned event continues to contribute to the stored expiry count.

The [supplemental SQL check](v04-observability-contracts.md#supplemental-sql-verification) measured the old and new empty paths on PostgreSQL 17.5 WASM. After eight warm-ups per block, 128 polls per block averaged 0.457 → 0.081 ms CPU per poll, then 0.105 → 0.356 ms in reverse order. This is aggregate Node/WASM process CPU, including the test driver. It establishes the cost of redundant SQL in that fixture. Installed worker CPU and Npgsql/network savings require the native paired gate.

### Reproducing sampler-only measurements

Build the telemetry test executable once, then start a fresh process per arm. Each invocation waits 1.5 seconds for initialization and measures the next ten seconds. The optional sampler uses the shipped one-second setting, two configured worker slots, a private operational history file and no database or receiver. Read CPU in cores, process-wide managed allocated bytes, collections per generation, sample count, available network rates and sample failures from its JSON. The installed test retains its separate timing window and durable PostgreSQL evidence.

```sh
dotnet build tests/Orchestrix.RuntimeTelemetry.Tests -c Release -m:1 &&
for mode in off on on off; do
  dotnet tests/Orchestrix.RuntimeTelemetry.Tests/bin/Release/net10.0/Orchestrix.RuntimeTelemetry.Tests.dll --sampler-idle "$mode" || exit 1
done
```

### CPU attribution and corrective measurements

The focused macOS runs kept the one-second sample cadence. The old sampler spent 133.2 ms directly inside ten network reads. The same paced process/volume experiment spent 3.49 ms inside ten calls. The enabled sampler allocated about 5.04 MB over ten seconds and recorded zero GC collections. The portable interface API gathered IP configuration for each interface even though the metric needs only link membership and byte counters.

The worker now reads Darwin's 64-bit routing counters once per sample and checks the link status of eligible interfaces. Across 35 reads per block, portable → native cost 4.272 → 0.099 ms CPU per call and native → portable cost 0.097 → 4.296 ms. Managed allocation fell from about 486 KB to 12.3 KB per call. In ten live comparisons the interface set agreed and the new byte counts fell between independent portable readings. The fallback handles other operating systems, unknown layouts and unavailable native calls.

History persistence also consumed idle CPU. With the new network reader, two isolated ten-second runs with history enabled measured 0.02271 and 0.02273 cores. Omitting the write path **in the diagnostic experiment only** measured 0.00688 and 0.00907 cores. Changing only the original serializer to source-generated metadata had little effect in a separate run. The corrective worker encodes each completed observation or span once and reuses those bytes when writing the version-one snapshot. It still snapshots on every sample, enforces count, age and serialized-byte limits, atomically replaces the private file and restores older version-one files.

| Ten-second production sampler probe | Off → on, incremental cores | On → off, incremental cores | Enabled allocation per window |
|---|---:|---:|---:|
| Original sampler | 0.03325 | 0.03243 | 5.04 / 5.04 MB |
| Corrected sampler | 0.01643 | 0.01252 | 0.278 / 0.276 MB |

Both corrected enabled processes retained 12 observations including startup, 11 calculated network rates and zero GC collections. These two orders and the isolated call measurements show improvement. The corrected deltas differ by 0.00391 cores. They do not include Npgsql, incident evaluation, two polling workers or an actual receiver. Those still run at their established cadence in the installed benchmark. Empty delivery SQL has separate evidence above. Readiness is a queue-state read under its existing lock, pruning runs once per minute and incident evaluation polls every five seconds. No representative native timing attribution is available for those operations.

The checked-in Release probe reproduced the result on the corrective tree with incremental 0.016338 cores off → on and 0.016348 cores on → off. Both enabled windows had 12 retained samples, 11 network rates, zero sample failures and zero GC collections. Receipt: `diagnostics/v04/corrective-sampler-lv4zotd2/summary.json`. A separate full-history encoding probe with 120 samples and 512 spans, changing one sample per iteration, measured about 0.58 ms CPU per snapshot in the original encoder and 0.023–0.025 ms with retained payloads. That experiment used a null stream to isolate serialization from filesystem writes.

## Independent extended native performance investigation

The operator independently tested exact candidate
`ce776a048c2cc8374c946248102623e9a2ffdcdc`
on native macOS ARM64 on 2026-12-05.

The earlier registered ten-second benchmark passed its first
pair and failed its reverse pair on incremental idle CPU,
measuring 1.9009 and 2.398 percentage points respectively.

Those failures remain historical evidence. The numerical
performance thresholds have not changed.

Four subsequent paired benchmarks used 60-second idle windows,
20 workflows per arm, two workers, two concurrent clients,
one-second sampling and both execution orders repeated twice.

| Receipt | Order | Incremental idle CPU (pp) |
| --- | --- | ---: |
| paired-ht2u64sf | Off/on | 1.784513 |
| paired-1fo8k0a3 | On/off | 0.967143 |
| paired-jg9_av37 | Off/on | 0.734595 |
| paired-eo8c2ltj | On/off | 1.018193 |

All eight targets passed in every pair.

Mean incremental idle CPU was 1.126111 percentage points.
The maximum was 1.784513 percentage points.

An independent steady-state experiment waited 15 seconds after
worker readiness, then measured 60 seconds. CPU consumption
was 0.089812 cores without optional telemetry and 0.106474
cores with it. The incremental result was 0.016662 cores.

The macOS native sampler completed successfully for both
configurations. The available stack summaries were dominated
by waiting and synchronization and did not isolate a further
managed-code CPU hotspot.

The investigation completed with two allocated System V IPC
identifiers both before and after execution.

Diagnostic directory:
`diagnostics/v04/native-cpu.01peAR`.

The registered benchmark now uses a 60-second idle measurement
window. Both execution orders, all eight acceptance thresholds,
workload sizes, telemetry sampling cadence, mandatory evidence
and functional assertions remain unchanged.

This is a measurement methodology correction, not a performance
exception. The extended observations are consistent with startup
activity and short-window variability affecting earlier results.
They do not independently establish the exact contribution of
each source of variability.

The final registered regression must pass at the revised
verification candidate before integration.

## Extended sustained-throughput investigation

On 2026-12-05 the operator independently evaluated candidate
`a04aaed8ed7f41ad744091139edc172daa1fbd68`.

The registered regression receipt
`diagnostics/v02/verification-n9_svaho/summary.json`
recorded 58 mandatory suites passed and one performance suite
failed. Both 60-second idle CPU measurements passed.
The reverse-order throughput loss was 23.3572%, exceeding
the original 15% limit.

This failed receipt remains historical evidence.

Across six earlier 20-workflow pairs with 60-second idle
windows, throughput loss ranged from -29.2752% to 23.3572%,
with a standard deviation of 17.7653 percentage points.
Five of six pairs passed the throughput criterion.

The subsequent independent investigation measured 100
workflows per arm, two workers, two concurrent sessions,
60-second idle windows, one-second telemetry sampling
and both execution orders repeated twice.

| Receipt | Order | Throughput loss (%) | Idle CPU overhead (pp) |
| --- | --- | ---: | ---: |
| paired-dn8aiaz2 | Off/on | 13.836157 | 0.500958 |
| paired-m1ybc1vc | On/off | -17.230813 | 1.017294 |
| paired-2193hqxy | Off/on | -17.734819 | 0.950676 |
| paired-sho6m4oe | On/off | -6.536530 | 0.834273 |

All four pairs passed all eight original acceptance targets.

The investigation executed 800 measured workflows.
Telemetry-enabled arms delivered 11,400 unique measured
events without missing events, duplicate deliveries,
healthy trace export drops or expired undelivered events.

Mean throughput loss was -6.916501%.
Worst throughput loss was 13.836157%.
Throughput standard deviation was 14.767512 percentage points.
Mean additional idle CPU was 0.825801 percentage points.
Maximum additional idle CPU was 1.017294 percentage points.

System V IPC allocation remained unchanged at two identifiers.

Diagnostic directory:
`diagnostics/v04/throughput.bGnwZH`.

The registered benchmark now executes 100 workflows per arm.
Both execution orders and all numerical acceptance thresholds
remain unchanged. No application behavior has been modified.

Negative measured throughput loss does not establish a causal
performance improvement from telemetry. Significant measurement
variability remains. These synthetic native results do not
establish production capacity or cross-platform performance.

Target-deployment sustained-load, retention capacity and
performance-distribution qualification remain required in V08.

No performance exception or threshold relaxation is granted.
The revised registered regression must pass before integration.

## Scheduling validation scalability correction

The registered 100-workflow performance regression at
`a2e231a95802c75bf7765aea59add28a7765da41`
remained incomplete. Receipt:

`diagnostics/v02/verification-_oudvl98/summary.json`

Both idle CPU measurements passed. Throughput loss was
26.203067% in one execution order and 6.104936% in the other.

A subsequent component-isolation experiment completed 1000
workflows across ten configurations. Full observability was
faster than baseline in both diagnostic rounds, while export
without tracing was slower than sampling alone.

These results did not establish a single telemetry component
as the cause of the throughput failures.

Diagnostic directory:
`diagnostics/v04/components.rkijAU`.

Baseline database statistics exposed approximately 14,404
transactions and 32 million tuples returned per 100 workflows.
These PostgreSQL counters include internal database activity
and do not imply equivalent network row transmission.

Source inspection identified:

- Full scheduling snapshot loading on reads and mutations.
- Global singleton serialization of scheduling mutations.
- Repeated full-ledger validation.
- Reservation validation scans proportional to accounts
  multiplied by reservations and jobs multiplied by reservations.
- Full-snapshot authority revalidation.

An attempted pg_stat_statements diagnostic loaded the extension
successfully but the installed worker failed before readiness.
No profiling workloads executed. The exact startup exception
was not preserved.

The database security restrictions remain unchanged.
Future diagnostic infrastructure should retain sanitized
worker and PostgreSQL startup failure evidence.

The immediate correction builds transaction-local reservation
indexes by account and job before snapshot validation.

All original validation predicates, accounting rules,
transaction boundaries, lease semantics and authority checks
remain unchanged.

Offline compilation and targeted scheduling, accounting,
dispatch, membership and approval regression checks passed.

No tests or performance thresholds were modified.

Installed-runtime verification and registered performance
acceptance remain required.

The broader persistence scalability concerns remain unresolved
and require an explicit architectural workstream before
production release.


## Final independent native acceptance

The operator independently executed the complete registered
native regression against clean implementation revision
`c80903ea4e4c30c9cb37896f344d09450667bdac` on the reference macOS ARM64 host.

Receipt: `diagnostics/v02/verification-mumugdjp/summary.json`.

All 59 applicable mandatory suites passed, with zero failed
and zero unavailable. Six separately authorized categories
remained excluded. Regression exit code was zero.

PostgreSQL preflight, installed runtime, accounting,
authorization, browser checks, historical migration integrity,
Core independence and development governance passed.

Inputs remained stable and committed. System V IPC allocation
remained unchanged at two identifiers before and after execution.

The registered benchmark retained both execution orders,
100 measured workflows per arm, 60-second idle windows,
two workers, two concurrent clients and one-second sampling.

| Receipt | Order | Off runs/s | On runs/s | Throughput loss (%) | Idle CPU overhead (pp) | Result |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| `paired-pgkqvly8` | Off/on | 1.499385 | 1.614917 | -7.705327 | 0.884576 | Passed |
| `paired-_miznpy5` | On/off | 1.487906 | 1.537885 | -3.359061 | 1.216373 | Passed |

All eight original numerical acceptance criteria passed
independently in each benchmark pair.

The preceding targeted native verification also passed both
benchmark orders on the same implementation revision,
using receipts `paired-hmme_vj2` and `paired-r4k3syyc`.

No performance exception has been granted. Earlier failed
receipts remain historical evidence.

This establishes private local integration eligibility,
not production readiness or target-deployment capacity.

The reservation indexing correction preserves validation
semantics and eliminates repeated reservation collection scans.
Its isolated end-to-end performance contribution has not
been quantified reliably.

Full-ledger retrieval, global scheduling serialization,
repeated reconstruction, historical-state growth and
targeted authority-read efficiency remain architectural
scalability concerns requiring explicit follow-up before
production release.

Live provider qualification, hosted publication, production
database verification, cross-platform acceptance, isolated
Docker containment and target-deployment benchmarks remain
separately gated.

The V04.1 investigation preserves both orders and all eight original thresholds. The retained fast telemetry-disabled observation and fixed protocol are in the [candidate investigation](v041-performance-investigation.md).
