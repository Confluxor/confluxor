# Milestone B · Atomic accounting and durable scheduling

**Accepted within documented B scope.** P's closure commit
`bda2994d386031d83e3162023910827a366a06e2` passed its own hosted run before this
work began on `milestone/b-accounting-scheduling-20261203`. Main remains unmerged.
The exact three-file protected patch is approved, applied and verified. Full local
regression and six native hosted targets pass; B is published privately and unmerged. [Current evidence](../verification/milestone-b.md)

## Implemented behavior

- `SchedulingTransaction` performs immutable-capacity configuration, idempotent
  enqueue, deterministic eligibility ordering, all-or-none reservation, fenced
  lease acquisition/renewal, dispatch intent, deferral, cancellation and recovery.
- `DurableScheduling` exposes those transitions through `IAtomicSchedulingStorage`.
  Caller-selected capacities, windows, priorities, claim limits and lease duration
  are explicit. No provider or platform is selected by the ledger.
- `PostgreSqlOrchestrationPersistence` implements atomic storage with one row lock,
  typed accounts, durable jobs, reservation history and append-only numerical
  settlement evidence. A transaction failure rolls back earlier writes. Unknown
  commit acknowledgement is not reported as permission to invoke.
- `ScheduledExecution` resolves exact work/version through trusted composition,
  binds provider/task/project/funding and request bounds, records fresh intent,
  then calls the existing durable coordinator. Neither Core nor storage persists
  the resolved prompt or grants. Execution evidence and accounting settlement are
  separate transactions; an interruption between them remains reconcilable.
- Terminal known usage is counted once; unknown usage keeps its reservation.
  Nonterminal observations are not final consumption. Overruns remain visible.
  Occupancy, credits, quota percentages and explicit-currency amounts have distinct
  semantics. Completed accounting does not imply successful or accepted output.

## Composition and controls

Register task metadata in `IOrchestrationPersistence` before enqueueing a job.
Construct the runtime PostgreSQL repository from an existing purpose-bound
connection source and pass it to `DurableScheduling`. Configure global and provider
concurrency accounts and every applicable resource limit before admission. Monetary
work requires both global and provider currency accounts, but actual monetary
execution remains denied by the unchanged coordinator.

Supply an `IScheduledExecutionResolver` from trusted application composition. It
must resolve the exact opaque reference/version with current grants, and must not
invoke providers or spend during resolution. The dispatcher reserves declared
bounds and rejects a resolved request exceeding them. It requires a configured lease duration
covering the coordination timeout and a ten-second settlement margin. Resolution
and database work can consume that duration; expiration still fails closed. Lease expiry after intent cannot trigger another invocation.

An unavailable or incompatible work definition is deferred with unknown eligibility;
trusted composition must explicitly wake it. A known reset can be supplied to
pre-dispatch deferral. Expired daily/monthly/provider windows require a newly
configured active window. There is no guessed quota reset. Recovery requeues only
undispatched leases; all dispatched uncertainty stays held for attributable
numerical reconciliation.

The current worker remains a heartbeat scaffold. This milestone supplies a library
execution path; G owns task submission, management and unattended service lifecycle.
No new CLI command, provider, inference default or credential backend is enabled.

## Schema and migration boundary

| Migration | SHA-256 |
| --- | --- |
| `3__durable_scheduling_accounting.sql` | `7c09ec3f0f1f7a17e97bfc20ce2ecb68b1e2845f4c01140bcc3c0c46829c1405` |
| `portable.1003__durable_scheduling_accounting.sql` | `7fd3e8c76d4d62bac65ecdb5f2f712625786849f680cebe48c154af8f8ff68f6` |

Both add `accounting.capacity_accounts`, `orchestration.scheduled_jobs`,
`accounting.resource_reservations`, `accounting.settlement_events` and
`orchestration.scheduler_state`. The portable catalog and runtime boundary accept
exactly the appropriate pre/post-B table and column privilege sets. All four older
migration resources remain immutable. Apply is explicitly authorized per environment;
no existing reference or production database was migrated in this session.

The existing A live verification command must retain its original migration
boundary. Its approved exact protected change selects only migrations through 2;
it is not authorization to apply B. B's additive database check has a separate
`--fresh-isolated-test` opt-in and consumes synthetic fixture credentials over stdin.
Its default mode is offline. See [migration guidance](../deployment/portable-postgresql.md).

## Architectural review

[ADR 0021](../adr/0021-atomic-accounting-and-durable-scheduling.md) records the
single-lock storage design and uncertainty semantics. ADRs 0004, 0012–0014,
0016, 0018–0020 were reviewed. Versioned storage formats introduce no cryptographic
algorithm dependency or post-quantum claim. No package or licensing change occurred;
root LICENSE bytes and applicable notices remain unchanged.

Provider/platform-specific dependencies introduced: none in Core; existing Npgsql
remains in its optional adapter. New operational bounds are caller-configured.
Original defaults are preserved. Existing Codex and macOS credential/provisioning
adapters remain intentionally optional. Independence validation and the precise
platform evidence are recorded in the verification report.

The single lock and full-ledger load have no demonstrated high-volume throughput
or retention acceptance. Real provider usage, external database networks, external
database deployments and high-volume performance remain outside this acceptance. Unknown-use holds
require trusted reconciliation; no administrative release bypass is supplied.

[T03](milestone-t03.md) drafts member allowances and scoped reports using this
boundary. See its integration gates for verification and live acceptance.
