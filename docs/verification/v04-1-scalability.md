# V04.1 scalability acceptance

Fixed before candidate measurement on 6 December 2026. Use V04 implementation c80903ea4e4c30c9cb37896f344d09450667bdac as the reference. Run the complete installed V04 benchmark with all eight original thresholds and both orders. Historical timing and database counters are descriptive.

## Independent growth gate

Seed 0, 100, 1,000 and 10,000 valid terminal jobs distributed between two independently authorized workspaces. Label seeded records separately from work completed during measurement. Exercise one and two worker processes with separate database connections. Report SQL statements, transferred rows, transactions and lock wait per operation, empty-poll and authority latency (P50/P95/max), throughput, allocation, RSS and available worker/database CPU. Verify settlement, balances, tenant denial, recovery and projected events after each run. Retain failures before cleanup.

For an empty worker iteration allow at most two scheduling probe statements, two scalar result rows, zero history payload rows, zero scheduler locks and zero durable writes regardless of history size. Count connection authorization/preflight statements separately. A job checkpoint read may transfer one job, its current and registration checkpoints, and its own applicable reservations. Normal single-job operations must return zero unrelated historical records. For equal active loads, allow no additional query round trips due solely to completed history. At 10,000 seeded jobs, P95 for empty polls must remain below twice the 100-job P95 on the same host and fixed run configuration. Test disorder, competing claims and failure before and after acknowledgement separately. A failed or missing gate blocks integration.
