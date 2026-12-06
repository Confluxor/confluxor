# V04.1 · Scheduling and persistence scalability

V04.1 begins at integrated V04 revision `008cf2482a19a285f591667ead21a1d1c29afc4f`. The V1 matrix now has 227 requirements, including nine new rows. V05 integration follows V04.1 acceptance. Historical V04 failures, budgets and external gates retain their original meaning.

| Deliverable | Requirement / gap | Acceptance contract |
|---|---|---|
| V04.1.1 · Operation-specific persistence contracts | R-SCL-001 / G-SCL-001 | Select only the rows required for each domain transition. Keep complete inspection and integrity verification available. Compare transaction results and full integrity checks against the reference domain across equivalent transition sequences. |
| V04.1.2 · Eliminate unnecessary full-ledger reads | R-SCL-002 / G-SCL-002 | Bound retrieval for discovery, acquisition, renewal, dispatch, settlement, reconciliation, cancellation, recovery, prerequisites, publication and capacity. For each hot path count statements and returned rows with unrelated completed work present. |
| V04.1.3 · Efficient scheduler polling and no-op handling | R-SCL-003 / G-SCL-003 | Keep an empty or ineligible queue from reconstructing history. Preserve lease expiry, cancellation, freshness and restart recovery. Measure empty and ineligible polls with unchanged freshness and verify durable writes occur only on real transitions or a documented contract. |
| V04.1.4 · Targeted authorization and revocation checks | R-SCL-004 / G-SCL-004 | Revalidate current membership, delegate, source, lease, dispatch, policy and cancellation at sensitive boundaries. Change authority in each execution state across two workspaces and prove denial before new effects. |
| V04.1.5 · Reduce global transactional lock contention | R-SCL-005 / G-SCL-005 | Serialize transitions on their true invariant dependencies. Maintain shared limits and deterministic ordering with safe handling of ambiguous commits. Exercise multiple connections and worker processes under conflicting and independent scopes. Record wait time and uncertain acknowledgements. |
| V04.1.6 · Separate active scheduling state from historical evidence | R-SCL-006 / G-SCL-006 | Retain complete accounting, settlement replay, audit, reporting and publication recovery history. Keep active reads bounded. Verify reconstruction and complete integrity against retained history. Exercise fresh and upgrade paths on both lineages if schema changes. |
| V04.1.7 · Historical-state growth and concurrency benchmarks | R-SCL-007 / G-SCL-007 | Fix budgets before candidate measurements. Exercise deterministic accumulated history at 0, 100, 1000 and 10000 workflows and measure normal bounded operations. Report per-transition SQL, retrieved rows, latency distribution, throughput, locks, allocations, memory and CPU where available. Retain both V04 benchmark orders. |
| V04.1.8 · Multi-tenant accounting and execution correctness | R-SCL-008 / G-SCL-008 | Preserve all global, provider and member ceilings under concurrent claims, replay, cancellation, revocation and crash recovery. Compare two independent tenant ledgers with expected amounts and events. Test conflict, stale tokens, uncertain exposure and attributable resolution. |
| V04.1.9 · Sanitized diagnostic log preservation | R-SCL-009 / G-SCL-009 | Capture worker, PostgreSQL and verification startup evidence before disposable cleanup. Preserve revision, safe metadata and failure class. Exercise partial startup failures. Verify sensitive values are absent and owned-process shutdown and IPC checks still apply. |

At registration all nine requirements await exact-candidate acceptance. The portable domain remains the authority for scheduling and financial transitions. New evidence must identify the operation, data read, concurrency scope, ordered effects, tested revision and residual limitations.

## Candidate dispositions

| Requirement | Runtime implementation | Local evidence | Outstanding acceptance |
|---|---|---|---|
| R-SCL-001 | Core scheduling commands declare transition dependencies. PostgreSQL applies the reference transition and validates the changed snapshot plus independent outside-account totals. | Persistence executable, scoped SQL and full snapshot integrity. | Native differential transitions over independent connections. |
| R-SCL-002 | Queue, checkpoint, authority, claim and lifecycle readers select identities or applicable active work. Historical reporting keeps full access. | At 10,000 seeded terminal jobs the checkpoint returned seven rows. | Account aggregation can scan past reservations. Broad extension callbacks can still read the ledger. |
| R-SCL-003 | The normal empty pump runs two scalar queries. Negative probes acquire no scheduling locks and persist no transitions. | Two SQL rows at each of four history sizes, both orders. | Installed pump and V04 two-worker thresholds on native PostgreSQL. |
| R-SCL-004 | Dispatch and source reads check current registrations, lease, parent, requester, delegate and applicable hold in a consistent read. The executing watcher revalidates. | Targeted domain decisions, runtime-role SQL and seven SQL result rows at 10,000 terminals. | Installed worker and cross-process revocation timing. |
| R-SCL-005 | Renewal and wake lock the format row in key-share mode before the job. Cross-tenant financial mutations retain an exclusive global lock. | PostgreSQL 17.5 SQL accepted the runtime-role lock shapes. | Independent connection contention, process interruption, native lock waits and throughput. |
| R-SCL-006 | Active predicates select from retained tables. Whole-ledger integrity and replay evidence remain available. | Seeded terminal rows survive inspection across four sizes. | Full audit and restore after native concurrent mutation. No new V04.1 migration. |
| R-SCL-007 | Registered native growth runner plus executable SQL comparison. Fixed size, order, budget, output and process controls. | Reference 70,019 rows at 10,000 terminals. Candidate empty/read-authority/find-due returned 2/7/1. | Native worker CPU, RSS, allocations, latency, lock and V04 paired runtime. |
| R-SCL-008 | Shared capacity mutations retain cross-tenant serialization. Replay identities, account conservation and member attribution remain domain invariants. | Domain competition and seed integrity. V05 extends this with worker fence, process crash and competing financial claims. | Native simultaneous workers and independent post-restart database queries. |
| R-SCL-009 | The fixture captures sanitized worker, database and verification evidence before cleanup. Handles missing/partial logs and exact revision metadata. | Twenty fixture lifecycle cases including startup failures and sensitive-value checks. | Real startup logs depend on a host which permits cluster startup. |

The first complete registered candidate at 7661ece returned four failures. After correcting the independent database registration and the T06 build invocation, candidate `71e97b02ba1bd6c5470b674cb9c210f5796d02e0` passed 52 suites, failed two Chromium launches, recorded seven unavailable PostgreSQL-dependent suites and excluded six gated categories. Both runs exited 1. The implementation and benchmark have distinct validation scopes. [SQL comparison](../verification/v04-1-sql-growth.md) · [Fixed native growth gate](../verification/v04-1-scalability.md) · [Diagnostic coverage](../verification/v04-1-diagnostics.md)

The corrected predecessor passed its registered scheduling fixture and four-size growth gate. R-SCL-007 failed one original throughput comparison. R-SCL-009 now has focused diagnostic coverage. The exact corrected revision must satisfy all nine requirements and both performance orders before integration. [Dispositions and native evidence](../verification/native-closure.md)


## Idle CPU correction candidate

Automatic engineering polling emits a recovery span on failed discovery and for every attempted recovery, including a race to zero. Explicit recovery spans include discovery. The portable PostgreSQL adapter obtains seven migration-stage flags in a single typed result on every verified runtime checkout. Both changes retain the existing transactional authority. [Correctness and performance evidence](../verification/v04-1-idle-correction.md)

### Scoped workspace client reads

The exact-run status and question listing routes used a full scheduling snapshot on each request. Status now reads one job, current source authority and the first checkpoint with two settlement flags. Questions use keyset pagination over open jobs addressed to the actor and recheck visibility in the same read transaction. Source rows remain JSON documents. Other workspace lists and run history retain their existing read path.

The scoped backlog comparison covers 80 combinations of actor, workspace, task, freshness, assignment and revocation. The SQL regression compares cursor, assignment and settlement behavior with zero and 1,000 unrelated historical jobs. Both checks are synthetic. Native Npgsql, API and cumulative resource acceptance remain separate gates.

```sh
dotnet run -c Release --project tests/independent/clients/scoped-reads/ScopedReads.csproj
node tests/independent/persistence/v041-workspace-run-reads.mjs /path/to/pglite/dist/index.js
```

## Engineering poll discovery

The PostgreSQL adapter now returns the expiry and engineering eligibility bits in one statement under one verified checkout. A positive expiry hint enters the original recovery transition and forces a fresh eligibility observation before dispatch selection. Empty polls leave no recovery span. Other adapters retain their prior discovery behavior. Four focused workflow cases and six SQL fixture cases covered empty, eligible, expired and mixed observations and missing format. The existing nine recovery tracing cases passed. The earlier registered native run measured the predecessor. Installed resource impact and correctness on this candidate require fresh native evidence. [Failure measurements and qualification](../verification/overnight-performance.md)
