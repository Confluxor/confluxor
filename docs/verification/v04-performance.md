# V04 paired runtime benchmark

## Provisional development targets, fixed before running the workload

The reference host has 24 GB of unified memory and runs remote inference. Allocate up to 128 MiB additional worker RSS and 2 percentage points of one CPU core while idle. Allow 256 MiB additional peak worker RSS under load, at most 15% throughput loss, p95 scoped query below 500 ms and p95 event visibility below one second. Require zero missing committed financial/transition events and zero drops during a healthy run within configured capacity. The failure arm permits counted optional signal loss. Do not average per-run percentiles. Use at least 20 requests per percentile and show sample count. These are engineering targets pending reference-host evidence.

Both arms retain the same database migrations, transactional evidence capture, preventive accounting and verification policy. Only the optional listener, sampler and exports vary. PostgreSQL physical size includes allocation granularity, indexes and shared activity. A single run cannot establish steady-state retention cost. Take repeated pairs on the same idle native machine and report the arm order, variance, worker count, CPU architecture and configuration.
