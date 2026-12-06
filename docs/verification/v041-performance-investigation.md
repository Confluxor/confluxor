# V04.1 and V05 paired measurement investigation

## Retained measurements

At `26bf1394c7ac50f5642594e05213744275bee438`, the native gate `gate-mj0jq671` ran 61 mandatory suites. The only failed suite in `verification-a478ex53` was the paired runtime. Allocated Darwin IPC identifiers were 2 before and after. All rows below used 100 measured workflows, 2 worker loops, 2 concurrent clients, 60 idle seconds and 1-second optional sampling. Rates are workflows per wall-clock second. Queue and persistence columns give P95 in milliseconds. The former measures parent residence before the first claim. The latter measures event observation to database persistence. It does not time a complete SQL transaction.

| Receipt | Revision prefix | Order | OFF rate | ON rate | Loss | OFF / ON queue | OFF / ON persistence |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: |
| paired-rrjbjhg8 | 6982cc04 | OFF/ON | 1.4918 | 1.5967 | −7.0304% | 1507 / 1465 | 19.426 / 15.977 |
| paired-vrxk7d8o | 6982cc04 | ON/OFF | 1.4212 | 1.4419 | −1.4564% | 1649 / 1548 | 17.327 / 16.516 |
| paired-rp6ge5q9 | 26bf1394 | OFF/ON | 1.4313 | 1.4505 | −1.3419% | 1665 / 1581 | 19.588 / 18.438 |
| paired-3s613aq4 | 26bf1394 | ON/OFF | 1.9098 | 1.3569 | **28.9495%** | 1213 / 1754 | 10.341 / 19.170 |

All eight arms produced 2,850 committed events. Each completed 25 Build and 75 Analyze workflows. Both corrected ON arms delivered all 2,850 events, zero healthy drops and zero expiry. The fast OFF arm completed in 52.36 s against 69.87 s for the other OFF arm. Its workflow P95 fell from 2.987 s to 2.277 s. Worker CPU consumed about 54.0 versus 73.8 CPU seconds (reported cores × measured wall time). The difference affects more than the final stopwatch. The same 675 job event timings per arm show a shorter persistence tail. The earlier V04.1 pair on the same product code passed both orders. Three files changed between those revisions, all in verification or documentation.

Each of the four corrected arm fixture receipts records a ready worker and a clean cluster shutdown. Both ON arms additionally record the required worker/database restart for replay after measurement. The OFF fixtures each ran 104 psql client commands during the complete fixture lifecycle, the ON fixtures 107. These are harness commands, not the worker's transaction count. No arm retained per-statement, transaction, lock-wait, poll-count, CPU availability, pressure, thermal or checkpoint timing. Comparison of the older V04 component-isolation measurements would confound the subsequent scheduling storage change. Neither receipt proves the cause of the fast OFF arm. Background interference, cache state and execution order remain hypotheses. All historical passes and failures retain their original disposition.

In the two corrected historical scalability receipts `growth-5wq4dyei` and `growth-s_geawfw`, all four history sizes and both process configurations passed. Empty-poll P95 at 10,000 jobs was 6.013/5.980 ms and 5.921/6.611 ms (one/two processes). Their independent 100-job comparators were 5.921/5.961 ms and 5.922/6.026 ms. Structural profiling and lock observations cover those separate operations, not the installed runtime sample.

## Fixed plan before measurement

The diagnostics-only overhead experiment uses one invocation with five rounds, each measuring 100,000 empty completions and 100,000 in-memory progress updates on the same process with no PostgreSQL, worker or provider. Reverse which loop goes first on alternate rounds. Report every paired duration and the projected incremental cost for 100 completions. This quantifies counter overhead only. Also time 100 status serializations per round and consume the records in memory. Native receipts separately record the actual observer sample costs, host and database deltas, and workflow timing. No microbenchmark result grants acceptance.

Run a single formal invocation per exact corrected candidate on the native reference machine. It retains OFF/ON then ON/OFF, the workload above, a fresh disposable cluster, keys and worker for each arm, the original warmup and identical measured boundaries. Grant no retry for an unchanged failed acceptance attempt. Capture both ordered pairs even when a numerical budget fails. An operational error with uncertain cleanup aborts execution. A new attempt after failure needs an attributable remediation or an explicitly approved retest protocol. No trimming, pooling, outlier rejection, best-of selection or threshold change applies.

Compare transaction and tuple deltas, active-time and WAL counters, sampled lock waits, worker CPU, poll counts and phase timings in **all** four arms. Database cumulative statistics update asynchronously and include background work. Treat sampled active transaction ages as observations of transactions in flight. Polling can miss short waits. Interpret host load, available memory and thermal limits as descriptive readings, not proof of exclusive host access. If the fast arm recurs, correlate the reduced wall time with actual client phases, scheduling, PostgreSQL work and host observations. Any unresolved failed budget blocks acceptance even when all other suites pass.

## Exact-run projection correction

The authenticated status GET in each client's poll loop used the full workspace-visible collection and then searched for one run. The history GET did the same before checking staleness. Before reaching the target in UUID sort order, both endpoints could project unrelated jobs, check their backlog authority and scan settlements for each completed job. A poll's cost therefore depended in part on the relative position of its random run ID. The new exact-run argument limits this work before projection. It retains the full validated scheduling snapshot and the original membership, task, stage, visibility, settlement and staleness predicates. The collection and question endpoints still project all matching runs. Duplicate job IDs continue to fail at transaction construction. No scheduling, storage, worker cadence or telemetry policy changed. The historical receipts cannot quantify this mechanism's contribution.

For a socket-free differential check, use the registered T06 fixture's two deferred runs and two workspaces. Compare the exact projection to filtering the original collection by run ID using both runs and an absent ID, four principals, both workspaces, and correct and incorrect task IDs. Repeat after disabling the delegate. Assert one authorized stale row following the documented invalid delegated ownership and assert rejection of a duplicate job in the snapshot. Execute once. The original Kestrel gate additionally checks serialized list/detail equality for both IDs, missing IDs, incorrect tasks and revoked access on the native candidate.

## Offline observer cost

The predeclared five-round diagnostic exited 0 (`diagnostics/v041/progress-cost-i00hroxw/summary.json`). Times below are milliseconds per complete loop. The measured incremental cost projected to 100 in-memory completions was 0.0098–0.0111 ms; each serialization averaged 0.056–0.065 ms. These exclude terminal I/O, host contention and native PostgreSQL observer work.

| Round | Empty calls × 100,000 | Progress updates × 100,000 | Serializations × 100 |
| ---: | ---: | ---: | ---: |
| 1 | 1.520 | 12.585 | 6.505 |
| 2 | 1.295 | 11.977 | 5.792 |
| 3 | 1.333 | 11.195 | 5.587 |
| 4 | 1.228 | 11.136 | 5.616 |
| 5 | 1.248 | 11.003 | 5.603 |

The monitor flushes a short allowlisted event at phase boundaries and every 10 seconds. An arm reports in-memory completions and an explicit stall indication after 60 seconds without load progress. The existing 250 ms RSS sampler remains. Its failure now propagates to the pair. At most once per ten measured seconds a separate client samples anonymous PostgreSQL wait counts and active transaction age from the administrative database. Each native reading records its elapsed observer cost. Counter reads and optional Darwin resource probes run outside timed load. Missing thermal or memory-pressure observations are omitted. No raw process list, statement text, connection string, token or SQL parameters enter progress. Fresh client phase timings include per-request token signing and HTTPS setup. The existing cadence and fresh authorization requests remain part of the timing. Block I/O timings require the server's existing timing setting. WAL and checkpoint counters are cluster-wide.

The eight-project socket-free T06 build and `--projection-only` execution exited 0. It passed 98 differential checks, with 0 failed or skipped. The build reported four warnings (two NU1510 messages for the existing Hosting reference and two CA1416 platform warnings) and zero errors. The HTTP checks remain in the native suite, now 68. Both monitoring SQL statements planned against the existing isolated PostgreSQL 17.5 WASM engine. All 48 retained qualified-profile metrics rows satisfy the numeric allowlist. Native observer costs, host readings and the corrected ordered performance verdict require exact-revision execution.

The growth heartbeat distinguishes required seed size from the latest committed terminal-job count. It reads a private numeric checkpoint after each committed seed batch. The counter is confined to setup and cleared before reference and candidate timing. Candidate and reference growth builds each compiled three projects, both exited 0 with zero warnings and errors, and both socket-free domain self-tests exited 0. Nine registered growth and progress tests passed, including monotonic committed counts and rejection of oversized or unexpected fields.
