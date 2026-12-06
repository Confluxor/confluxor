# V04.1 PostgreSQL lock and rollback verification

The registered B database fixture requires the same-job/distinct-job lock case on both migration lineages. It leases two synthetic jobs, uses an independently authenticated runtime connection to hold a row lock and starts a real scheduler renewal of the same job. A second backend queries PostgreSQL's blocking graph until the waiter appears. A distinct job's renewal must then commit while the same-job operation is still blocked. Releasing the lock lets the waiting renewal commit. The observation and operations share a bounded deadline.

A separate transaction reads a capacity account at serializable isolation. A second runtime backend commits a replacement row version. The first transaction stages a charge to another account and then tries to update the stale row. PostgreSQL must return SQLSTATE 40001. After rollback the fixture compares every account and reservation, the settlement IDs and the target's dispatch identity against the previously committed snapshot. It then submits one synthetic dispatch identity twice, counts newly applied intent only, and reconciles one attributable settlement twice. Each applicable monetary account must reflect one charge and zero remaining hold from these two jobs.

The persistence exception treats an explicit server 40001 or 40P01 as a confirmed transaction abort. Connection loss, timeout, cancellation or uncertain server completion after sending COMMIT retains the existing inspection requirement. No automatic retry is added. The original lost-acknowledgement database case also remains mandatory.

Run the registered fixture with the installed PostgreSQL 17 tools on PATH:

```sh
python3 -I -B scripts/verify-v02.py --only portable-MilestoneBDatabase --only tests-independent-persistence-test_b_postgresql
dotnet run --project tests/Orchestrix.Persistence.Tests
```

The initial offline classifier check failed on the existing implementation, 91 of 92 passing. After the correction all 92 passed. The portable B database executable compiled and its three offline cases passed. The native preflight found PostgreSQL 17.12 and classified the sandbox's denied Darwin System V IPC inspection as unavailable. Both native lock cases require execution on the eligible host. The native Python wrapper requires 23 successful named groups, comprising three offline cases and ten native groups on each lineage; it specifically checks both new group names.
