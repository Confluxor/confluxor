# V04 operational evidence and trace correlation

The PostgreSQL scheduler now records each committed transition in the same transaction as its authoritative change. A reader can see the queue, lease, reservation and terminal transitions even if nobody polled the task during execution. Existing tasks remain readable after migration. Historical intervals before the migration have incomplete transition coverage.

```mermaid
flowchart LR
  I[Authorized admission or worker action] --> T[Atomic scheduling transaction]
  T --> A[Scheduler and accounting tables]
  T --> E[Workspace stream head and operational events]
  T --> C[Commit together]
  E --> Q[Workspace and run scoped query]
  Q --> U[API / team portal / CLI]
  E --> B[Bounded delivery batch]
  B --> X[Configured OTLP receiver]
  X -->|Acknowledgement| P[Destination cursor]
  P --> B
  A --> F[Ledger and quality projections]
  F --> U
```

## Event catalog

V1 identifies each event by deployment, workspace stream and positive sequence. `OperationalEvent` is the public contract shared by Core, persistence and management. The storage adapter derives it from actual old and new scheduler states under the locked singleton. The producer holds up to 128 outbound rows in a database batch. PostgreSQL allocates each group of numbers on its workspace's stream row inside the transaction. Commit order and cursor order agree even across processes. An identical business replay emits no new transition. A distinct correction receives its own sequence. Ordering between workspaces is undefined.

| Kind | Source and identity | Interpretation |
| --- | --- | --- |
| `job` | Scheduled job UUID, durable job version, parent run, lease epoch, dispatch UUID where present | Committed scheduled state and reason, including admission, claim, dispatch, retry, cancellation, rejection and reconciliation-required transitions. Multiple internal actions in one transaction produce its final job state plus the distinct committed input, settlement and reservation receipts. |
| `clarification` | Immutable clarification UUID and job version | Registered, opened, assigned, answered, follow-up, superseded or cancelled. Retrieve permitted provenance against the checkpoint identity. |
| `dispatch-input` | Dispatched clarification UUID and job version | Input checkpoint committed with the governed dispatch. The existing context receipt holds versions and digests. |
| `reservation` | Job, epoch, capacity account UUID | Original reservation, current hold and nullable actual for one constraint. Keep its resource type, unit and limit scope from the account definition. Summing across overlapping constraints double counts the provider effect. |
| `settlement` | Immutable settlement UUID and job | Terminal confirmation in State. Exact resource observations, evidence references and corrections remain in the ledger. |
| `verification` | Terminal Build settlement UUID for a bound engineering policy | State 1 for the accepted candidate receipt, 0 for the failed verification receipt. Human acceptance and publication have separate evidence. |
| `capacity` | Capacity account UUID, resource kind | New account configuration. Workspace-funded limits retain the registered workspace. Global/provider capacity belongs to the deployment stream. |
| `member-credit` | Workspace, credit operation UUID | Authorized member allowance change type. Free-text justification stays in the accounting authority. |
| `membership` | Workspace, scoped principal UUID, membership revision | Status and workspace role at the committed change. |
| `source-authority` | Workspace, connection UUID, mapping version | Configuration, mapping, assignment or enablement changed in this source. Repository names, issue contents and remote account names stay outside the event. |
| `draft-approval` / `draft-publication` | Workspace, exact task and run | Approved draft intent or publication claim/receipt. The exact original manifest remains necessary to establish authority. |
| `control-profile` | Private deployment stream, process instance UUID | Startup stop settings. Bits 1, 2 and 4 indicate enabled admission, dispatch and publication respectively. Reason contains the count of disabled provider routes. The stream is inaccessible to workspace endpoints and exporters. |

Source identities are opaque UUIDs. The state and reason fields use the discriminator's domain. `job` uses `ScheduledState` and `SchedulingReason`. `clarification` and `dispatch-input` use `ClarificationEventKind`. The adapters forbid custom kind strings in the database. The DTO has no free-form payload, baggage or tags field. A review disposition and capped severity counts have their own dispatch-bound projection. Operational span observations cover actual execution of context assembly, provider acquisition, managed tools, verification and review. Sampling or a crash can leave those spans absent. Use committed receipts when investigating effects.

## Clocks and causality

| Field | Clock and meaning |
| --- | --- |
| `ObservedAt` | Producer's retained observation timestamp, or the database clock of the scheduling transition. Late evidence keeps its observation time. |
| `PersistedAt` | PostgreSQL insertion time. Visibility starts at transaction commit, potentially later than this timestamp. |
| `TraceId`, `SpanId` | W3C identifiers from an active Orchestrix engineering instrument at observation. Missing recording remains null. A checkpoint can carry the originating trace context across an asynchronous queue. |
| Processing and export | Consumer processes a committed page and records its progress on receiver acknowledgement. OTLP records contain emission observation time. Export status reports the last successful batch. |
| Duration | A completed execution span's locally measured duration. Sequence order, ingestion timestamps and intervals between hosts do not establish active compute time. |

Trusted engineering checkpoint scope supplies workspace and task. Materialized children keep their own job, lease and dispatch IDs and share the V03 parent run. Parallel authors can overlap. The graph identifies checked input, context receipt, planned role and actual stage. An unmaterialized role has no job event. Conditional grants alone create no executed latency or charge.

## Consumer contract

Read a bounded page using an exclusive `after` cursor. Filter by exact workspace and optionally exact task and run. The adapter accepts 1–512 rows. The since filter is inclusive by persistence time, so late observations can still appear. A deployment exporter binds one configured workspace and destination ID. Its durable progress includes the acknowledged sequence, highest offered sequence and cumulative count of records expired while unacknowledged. Concurrent acknowledgements use compare-and-swap. Acknowledgements beyond an offered batch fail. Reopening a store resumes from its cursor. For authorized replay of retained history use a separate destination ID or page the scoped read API. A transport failure before acknowledgement can cause redelivery. Receivers can deduplicate by deployment, workspace and sequence.

A caught-up consumer reads its cursor and expiry count together with a scoped absence check. The first registration or an available page takes the normal transactional offer path. Polling a caught-up destination takes no cursor row lock.

Exporter I/O occurs outside the scheduling transaction. A failure writing a required event rolls back the scheduling change. Ambiguous commit acknowledgement retains the existing runtime recovery contract. Missing/invalid database evidence never grants permission to re-execute an external effect. Read access cannot reserve, settle or publish.

## Verification

| Command or fixture | Result on the V04 development tree |
| --- | --- |
| `dotnet run --project tests/Orchestrix.Persistence.Tests` | Exit 0, 89/89. Two V04 checks cover scoped parallel correlation, genuine W3C identity, redaction, missing historical scope, late settlement, hold/actual distinction and replay. |
| `python3 -I -B scripts/check-portable-p2.py MilestoneP2Checks` | Exit 0, 15/15 including immutable embedded migration order, checksums and commit sequencing. |
| `python3 -I -B scripts/check-portable-p2.py MilestoneBDatabaseChecks` | Exit 0, 3/3 offline schema and authority checks. |
| `python3 -I -B scripts/check-portable-p2.py T01MembershipChecks` | Exit 0, membership scenario and both migration lineages. |
| `DOTNET_USE_POLLING_FILE_WATCHER=1 python3 -I -B scripts/check-portable-p2.py T05ExactApprovalChecks` | Exit 0. Exact Git binding, stale approval, concurrent replay and expiration passed. The canonical runner supplies this macOS watcher setting. |
| `python3 -I -B tests/independent/persistence/test_t05_postgresql.py` | In this sandbox PostgreSQL 17 `initdb` exited 1 at `shmget` with “Operation not permitted”. Zero tests executed. Its generated runtime fixture compiled with zero warnings and errors. Native execution remains required. |

The first focused .NET test run passed 88/89. `MigrationTwoEmbedsRelationalAndPrivilegeBoundaries` expected migration IDs 1–10. V04 extended the exact ordered-ID and commit assertions to 12 while preserving the original bytes and checksums. The registered native SQL test exercises both lineages, competing bootstrap and acknowledgement, cursor reopening in a fresh process, foreign workspace/task reads, a mandatory outbox-write fault, transaction rollback, bounded expiry, explicit lost delivery and subsequent recovery. The earlier installed engineering suite supplies the runtime path for multi-stage task investigations. See the milestone acceptance ledger for the tested Git revision, suite counts and native status. [Installed runtime acceptance](v04-runtime-acceptance.md)

### Supplemental SQL verification

From the repository root, a disposable in-memory WebAssembly PostgreSQL 17.5 process can validate the exact embedded migrations and adapter SQL without host services. The pinned fixture package's npm SHA-512 integrity is `sha512-3DB258dhqdsArOI1fIt7cb9RpUOgcDg5hXWVgVHAeqVQ/qxtFy605QKs4gx6mFq3jWsSPqDN8TgSEsqC3OfV9Q==`.

```sh
v04_fixture=$(mktemp -d)
npm install --prefix "$v04_fixture" --cache "$v04_fixture/cache" --ignore-scripts --no-audit --no-fund --save-exact @electric-sql/pglite@0.3.14
node tests/independent/persistence/v04-schema-check.mjs "$v04_fixture/node_modules/@electric-sql/pglite/dist/index.js"
```

Exit 0. The check exercised all 13 progressive portable schema states, applied migrations 1011 and 1012 over a populated V03 accounting table, retained its USD balances and confirmed no fabricated history. It verified that the portable gate rejects excessive UPDATE grants, bound runtime SQL cannot admit an unknown kind or schema, and a malformed trace ID and duplicate stream identity are rejected. It executed the production SQL for cursor replay, acknowledgement and expiry, scheduler health, restricted review bindings, identical replay, conflicting disposition and transactional incident delivery/retry. The first health SQL run failed because the runtime role lacked direct SELECT on `pg_database`. Reading the count through `pg_stat_database` succeeded and left database permissions unchanged. This single-process fixture exercises SQL and grants. Native tests cover SCRAM/TLS, Npgsql pooling, physical restart and concurrency. [Development dependency inventory](../../THIRD-PARTY-NOTICES.md)
