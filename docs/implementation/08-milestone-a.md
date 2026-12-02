# Milestone A · PostgreSQL persistence

Milestone A implements the remaining Phase 8 storage, coordinator and operator verification paths. PostgreSQL and Keychain acceptance remain pending. Migration 1 remains byte-for-byte unchanged and is applied only to test in the operator-reported baseline. The consolidated command applies migration 2 only to test. [Verification evidence](../verification/milestone-a.md) · [ADR 0014](../adr/0014-postgresql-persistence.md)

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

Execution and quota history use scoped indexes and strict exclusive UTC time/UUID cursors. Lifecycle history uses a strict exclusive sequence cursor. The store supports the Core registration and transition contract. Runtime deletes are denied. Explicit owner maintenance follows restrictive foreign keys. Set evidence and financial retention and protect backups before introducing production writes. [Database security](../architecture/database-security.md#milestone-a-object-access)

## Coordinator integration

Use trusted composition to supply a purpose-bound runtime pool and register `PostgreSqlOrchestrationPersistence` as `IOrchestrationPersistence`. Pass that implementation to `ExecutionCoordinator`. Register project and task identities first and set `PersistenceExecutionId` to a nonempty UUID allocated by the caller for the invocation. Leave both the dependency and UUID absent for existing transient consumers.

The coordinator creates a pending execution before provider acquisition and writes policy and budget lifecycle evidence with the start intent after the existing enforcement gates. It dispatches only after a fresh `Applied` acknowledgement. A replay, missing metadata or a conflicting write gives `Rejected`. A failed acknowledgement gives `Unconfirmed`, and the coordinator stops without another dispatch. The structured decision projection is written with completion. A crash after start can therefore leave stage evidence without a completion projection.

Finalisation uses a separate ten-second settlement budget so caller cancellation can still be recorded. Once the provider call may have been invoked, an unsuccessful or absent provider result is conservatively classified as `Interrupted`, with the local outcome and whatever resources were observed. It retains a known successful provider result even when local acceptance later fails. A failed finalisation acknowledgement withholds the response and preserves the known provider status in the returned result. The caller can inspect the record using the original invocation UUID. A quota append failure after acknowledged finalisation is reported as `RecordedWithMissingQuota` while the known execution result remains available.

Provider calls take place outside database transactions. Production coordinator composition and provider enablement stay explicit. Monetary reservations, uncertain-outcome reconciliation, scheduling, retention jobs and verified production Codex containment remain future work.

## Operator acceptance

Run the offline workflow before the authorised live test. The test harness uses uniquely scoped fixtures and actual runtime and migrator roles. It preflights migration 1 and the purpose-bound database, then applies pending migration 2 and validates both embedded checksums. It checks runtime privileges, scoped repository registration and reads, concurrent replay and conflict, atomic settlement, lifecycle order, quota, rollback, and exact test fixture cleanup. The parent verifier runs effective security checks and compares selected production catalog and migration history fingerprints across the run.

```bash
bash scripts/postgresql/verify-milestone.sh --environment test --authorize CONFIRM_TEST_MIGRATION_AND_FIXTURES --credential-backend native
```

The command assumes the previously hardened dedicated local PostgreSQL 17 cluster, existing credentials, migration 1 applied on test, restored .NET 10 dependencies and an interactive service-owner session. Its authorisation covers test migration and test fixture mutations, retrieval of the existing four credentials for authentication checks, and observational production metadata and authentication checks. Preserve the sanitised result when a commit or cleanup is unconfirmed. [Runbook](../../scripts/postgresql/README.md#milestone-a-live-acceptance)
