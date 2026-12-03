# Milestone A · PostgreSQL persistence

The accepted test scope is the baseline for the [planned Milestone P retrospective audit](../../ROADMAP.md#retrospective-foundation-and-milestone-a-audit). The acceptance evidence below describes the persistence milestone and stays in force.

Milestone A implements the remaining Phase 8 storage, coordinator and operator verification paths. The operator reported 48 of 48 operational security assertions passed and migrations 1 and 2 applied to test only. After correcting the initial repository round-trip failure, all 11 live persistence groups passed and Milestone A was accepted in test scope. [Final acceptance](../verification/milestone-a-final.md) · [Earlier verification evidence](../verification/milestone-a.md) · [ADR 0014](../adr/0014-postgresql-persistence.md)

## Storage and exposure

| Schema and relations | Data and identity |
| --- | --- |
| `orchestration.projects`, `tasks` | Immutable registration metadata. A task key maps an exact task ID and nullable project ID to an internal UUID. Unscoped tasks have their own namespace. |
| `orchestration.executions`, `execution_attempts` | UUID invocation and attempt identities, provider ID, execution mode, lifecycle state and transaction version. One invocation permits at most one attempt. |
| `observability.execution_stages` | One-based execution-local sequence in supplied order, with the timestamp and typed lifecycle outcome. Start and finish each own their original slice for replay. |
| `observability.execution_completions` | Allowlisted typed policy, budget, provider status and coordinated outcome evidence. |
| `accounting.execution_consumption` | Nullable observed attempt count, duration, slot and token counts, usage credits, prepaid debit and metered spend. |
| `observability.quota_observations` | UUID evidence, ordered numeric quota windows, provider provenance and optional matching execution and discovery stage. |
| `metadata.schema_migrations` | Existing owner-only migration history. |

String identities retain exact case and spelling and must be valid PostgreSQL UTF-8 text of at most 512 bytes. Composition vets identifiers for privacy. PostgreSQL timestamps use microsecond UTC precision, with the .NET minimum sentinel excluded from SQL timestamps. Nested evidence serialises UTC instants and preserves .NET tick precision. Durations use integer ticks. PostgreSQL numeric columns preserve decimal precision and keep monetary amounts and three-letter currencies distinct from subscription credits. Null measurements remain unknown. Zero is stored only when supplied. Fixed projections omit raw prompts, results, diagnostics, paths, payloads and provider account or session identifiers.

Project, task and execution creation use constraints to arbitrate concurrent inserts. A transition locks the execution row, reads a fresh snapshot and compares the original version and payload. Exact write replays return `AlreadyApplied` even after a later transition. Other uses of an occupied identity or stale version conflict. Attempts, stages, terminal evidence and resource consumption commit with their corresponding execution transition. Quota writes are independent. The store uses bounded async calls with caller cancellation and a source-configured operation deadline. An unacknowledged commit has a sanitised explicit uncertainty flag and requires inspection.

Quota append distinguishes a missing execution from one owned by a different provider. The follow-up read checks provider mismatch explicitly because an execution can become visible between statements at `READ COMMITTED`. A newly visible matching execution preserves the missing-reference result from the append attempt.

Execution and quota history use scoped indexes and strict exclusive UTC time/UUID cursors. Lifecycle history uses a strict exclusive sequence cursor. The store supports the Core registration and transition contract. Runtime deletes are denied. Explicit owner maintenance follows restrictive foreign keys. Set evidence and financial retention and protect backups before introducing production writes. [Database security](../architecture/database-security.md#milestone-a-object-access)

## Coordinator integration

Use trusted composition to supply a purpose-bound runtime pool and register `PostgreSqlOrchestrationPersistence` as `IOrchestrationPersistence`. Pass that implementation to `ExecutionCoordinator`. Register project and task identities first and set `PersistenceExecutionId` to a nonempty UUID allocated by the caller for the invocation. Leave both the dependency and UUID absent for existing transient consumers.

The coordinator creates a pending execution before provider acquisition and writes policy and budget lifecycle evidence with the start intent after the existing enforcement gates. It dispatches only after a fresh `Applied` acknowledgement. A replay, missing metadata or a conflicting write gives `Rejected`. A failed acknowledgement gives `Unconfirmed`, and the coordinator stops without another dispatch. The structured decision projection is written with completion. A crash after start can therefore leave stage evidence without a completion projection.

Finalisation uses a separate ten-second settlement budget so caller cancellation can still be recorded. Once the provider call may have been invoked, an unsuccessful or absent provider result is conservatively classified as `Interrupted`, with the local outcome and whatever resources were observed. It retains a known successful provider result even when local acceptance later fails. A failed finalisation acknowledgement withholds the response and preserves the known provider status in the returned result. The caller can inspect the record using the original invocation UUID. A quota append failure after acknowledged finalisation is reported as `RecordedWithMissingQuota` while the known execution result remains available.

Provider calls take place outside database transactions. Production coordinator composition and provider enablement stay explicit. Monetary reservations, uncertain-outcome reconciliation, scheduling, retention jobs and verified production Codex containment remain future work.

## Operator acceptance

The first consolidated live run passed 29 of 48 security assertions and stopped before migration 2. The operator resolved Keychain access and reported 48 of 48 assertions passing on the subsequent run, including all four credential retrievals, SCRAM authentication, cross-environment isolation and privilege checks. The subsequent run confirmed migration 2 on test, both applied checksums, runtime privileges, fixture isolation, fixture cleanup and production metadata preservation. It recorded six persistence groups passed, one failed and four skipped. [Verification evidence](../verification/milestone-a.md)

The native backend now uses the diagnostic argument order and a 20-second timeout for each lookup. It requires exit zero and empty stderr, removes at most one final LF, and validates exactly 64 ASCII hexadecimal bytes. libpq and the two .NET credential consumers receive the original case. Failed retrieval assertions contain a fixed classification, and the selected backend remains in use for all four lookups. [Native retrieval](../../scripts/postgresql/README.md#native-keychain-retrieval)

Run the offline workflow before the authorised live test. The test harness uses uniquely scoped fixtures and actual runtime and migrator roles. It preflights migration history and the purpose-bound database, applies migration 2 if pending and validates both pinned source and embedded checksums. It checks runtime privileges, scoped repository registration and reads, concurrent replay and conflict, atomic settlement, lifecycle order, quota, rollback and exact test fixture cleanup. The parent verifier requires 11 successful persistence groups and compares selected production catalog and migration history fingerprints across the run.

`repository_roundtrip` checks the following operations in order.

1. Register a task under an absent project and require `NotFound`.
2. Register the project and its task, then register the same task ID in the unscoped namespace.
3. Create three project-scoped pending executions and one unscoped pending execution.
4. Read a pending execution and page project-scoped history with tied creation timestamps and exclusive UUID ordering. Read unscoped history separately.
5. Attempt a runtime state update without an attempt and require PostgreSQL check violation `23514`. Read the affected execution again and verify its original pending state.

Failure output reports a fixed check, operation and category, an allowlisted SQLSTATE when available, and commit or cleanup uncertainty. Concurrent write checks wait for all results and surface any uncertain commit before considering cleanup. The rollback check specifically requires numeric overflow SQLSTATE `22003` before it tests that completion, consumption and stage changes were rolled back.

The operator subsequently identified `CreateExecutionAsync` and SQLSTATE `42804`. The insert omitted the provider ID argument, putting the creation timestamp in the `smallint` mode position. The insert and replay now share one positional binding for execution UUID, task text, nullable project text, provider text, mode `smallint` and UTC `timestamptz`. The task UUID comes from the scoped task lookup. Migration 2 supplies the pending state, version one and null finish timestamp. [Binding correction and offline evidence](../verification/milestone-a.md#execution-creation-binding-correction)

```bash
bash scripts/postgresql/verify-milestone.sh --environment test --authorize CONFIRM_TEST_MIGRATION_AND_FIXTURES --credential-backend native
```

The command assumes the previously hardened dedicated local PostgreSQL 17 cluster, existing credentials, migration 1 applied on test, restored .NET 10 dependencies and an interactive service-owner session. Its authorisation covers test migration and test fixture mutations, retrieval of the existing four credentials for authentication checks, and observational production metadata and authentication checks. Preserve the sanitised result when a commit or cleanup is unconfirmed. [Runbook](../../scripts/postgresql/README.md#milestone-a-live-acceptance)

<!-- milestone-a-final-acceptance -->

## Final acceptance

Implementation and live test-environment acceptance
are complete.

[Final verification evidence](../verification/milestone-a-final.md).
