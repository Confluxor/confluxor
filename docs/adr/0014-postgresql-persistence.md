# ADR 0014 · PostgreSQL persistence

**Status** Accepted Core boundary in Phase 8.1. Phase 8.2.8 records the local PostgreSQL security baseline and provides offline-verified scripts. Phases 8.3.1 through 8.3.3 implement the connection boundary, explicit migration infrastructure and initial application schema migration. Milestone A implements PostgreSQL repositories and coordinator integration. Milestone A was accepted within test scope after 48 live operational security assertions and 11 live persistence groups passed. Migrations 1 and 2 are applied to test only. [Final Milestone A evidence](../verification/milestone-a-final.md) · [Contract details](../implementation/08.1-persistence-contracts.md) · [Initial schemas](../implementation/08.3.3-initial-schemas.md)

Milestone P shares the explicit legacy deployment map across connection validation and migration tooling. P.2 adds an explicitly selected portable lineage for fresh PostgreSQL 17 deployments. Live acceptance is pending. [ADR 0018](0018-portable-composition-and-database-lineage.md) · [ADR 0019](0019-fresh-portable-postgresql-lineage.md)

## Core boundary

Use optional provider-independent asynchronous persistence in Core. Keep the existing exact task, project and provider identities. Issue UUID-compatible IDs for executions, dispatch attempts and quota observations. Use existing coordinator outcomes, stage evidence, budget decisions, observed resources and numeric quota evidence. Copy only the allowlisted fields needed for durable execution and policy outcomes. Inject the optional store into the coordinator through Core. The trusted caller registers project and task identities and supplies a stable invocation UUID. Direct providers keep their existing entry points.

An execution records one coordinated invocation and at most one dispatch intent. Optimistic concurrency regulates lifecycle writes. Explicit atomic operations persist start evidence and atomically finalise outcome, lifecycle evidence and observed consumption. Append-only evidence and immutable identity keys support audit and duplicate detection. These records supply no scheduler, spending reservation, ledger, preventive control or durable provider retry. Provider dispatch is outside the transaction. A started record without reliable final evidence can represent an uncertain outcome and unknown consumption.

## PostgreSQL implementation

Phase 8.3.1 adds `Orchestrix.Persistence.PostgreSql` targeting .NET 10, with a one-way reference to Core and an exact pin of Npgsql 10.0.4. Composition owns one reusable data source per active purpose. Purpose binds the exact database/login pair and caps pool capacity at the corresponding role limit. A caller supplies the purpose-specific password directly to the pool, which keeps it outside the connection string. Construction is separate from opening a connection. The client requires SCRAM-SHA-256 and an explicit choice between verified TLS and literal loopback plaintext. [Connection infrastructure](../implementation/08.3.1-npgsql-infrastructure.md)

Phase 8.3.2 embeds migrations in the persistence assembly and validates applied history as the ordered prefix of that catalog. Use the environment owner inside each transaction and a session advisory lock to coordinate independent commits. Reserve `metadata.schema_migrations` for runner-controlled, version-marked bootstrap and atomically record each SQL migration in its own transaction. The CLI requires explicit apply authorisation and receives the migration password from an operator-controlled input pipe. [Migration implementation](../implementation/08.3.2-migration-infrastructure.md)

Phase 8.3.4.1.1 enforces owner-only metadata through catalog ACLs and effective runtime privilege checks. Keep migration pools purpose-bound and disable automatic ambient enlistment for migration sources so the owning pool can retire uncertain connectors on disposal. Migration transactions remain explicit and local. [Security boundary](../architecture/database-security.md#migration-execution-boundary)

Use explicit parameterised SQL and local transactions for repositories. Suppress any caller ambient transaction inside the repository before acquiring its connection. Keep provider calls outside held database transactions and connections. [Npgsql data sources, parameters and transactions](https://www.npgsql.org/doc/basic-usage.html)

Store UUID-compatible keys as `uuid` and keep existing string IDs with ordinal equality and optional project scope. Map timestamps to UTC `timestamptz`, token counters to `bigint`, money and usage credits to exact `numeric` columns of distinct meaning, with an explicit currency code for each monetary value. Preserve nullable measurements and .NET decimal precision. History keys use microsecond resolution to match PostgreSQL. Other timestamp and duration mappings must preserve the chosen replay equality, with mapping and precision verified in integration tests. [PostgreSQL date and time types](https://www.postgresql.org/docs/17/datatype-datetime.html)

| Schema | Responsibility |
| --- | --- |
| `metadata` | Migration history and infrastructure metadata, managed by runner bootstrap |
| `orchestration` | Projects, tasks, executions, attempts and future durable scheduling state |
| `accounting` | Resource consumption, tokens, credits, monetary accounting and future budget reservations |
| `observability` | Lifecycle events, policy evidence, provider observations and historical quota snapshots |
| `public` | Restricted and unused |

One PostgreSQL database supports joins, foreign keys and transactions across those boundaries. Separate application schemas define grant and retention boundaries for future accounting and evidence. Schema names and taxonomy stay outside Core.

Phase 8.3.3 embeds a single migration with the same exact bytes in both environments. It checks the database and owner against fixed mappings, creates the application schemas as the non-login owner, and grants the matching runtime role schema `USAGE` only. The runner keeps metadata bootstrap separate. The migration removes the owner's database-wide `PUBLIC` defaults for routine execution and type usage on future objects. Future migrations grant privileges explicitly per object. Applied migration bytes are immutable, and corrections use a later migration. [Mappings and privilege decisions](../implementation/08.3.3-initial-schemas.md)

## Local security model

- A non-login role owns the database objects. A separate migration identity may assume the owner role for versioned changes.
- A least-privilege runtime login receives only explicit connect, schema usage and required table or sequence privileges. It has no ownership, membership in the owner or migration role, or runtime schema modification privileges.
- Use a dedicated integration-test database and roles with no operational data or operational role membership.
- Require SCRAM-SHA-256 authentication on applicable local connection rules. The reported manual Phase 8.2 configuration replaced six trust rules. Confirm the active authentication policy and grants on each deployment before storing operational or financial data. The password encryption setting controls stored password verifiers and does not establish the active client authentication method. Supply credentials outside Git. [PostgreSQL password authentication](https://www.postgresql.org/docs/17/auth-password.html)
- Keep credentials and raw data out of persisted evidence and diagnostics. Give retention and backup operations separately scoped privileges.

Phase 8.2.8 keeps platform-specific Keychain access and cluster operations in operator scripts. Recovery is prepared before replacing the trust rules, and hardening precedes application role creation. PostgreSQL assigns verifiers transactionally after create-only Keychain writes. The two stores have a partial-failure boundary that requires operator reconciliation. Separate databases within one cluster share the administrator, service process and storage. [Local security architecture](../architecture/database-security.md) · [Phase 8.2 verification](../verification/phase-08.2.md)

Phase 8.3.4.9.2 keeps the provisioning verifier and adoption gate subject to their empty-database checks. Operational verification reuses the exact database, ACL, role and authentication boundary and permits application objects. It checks the generated probe names for residue and compares selected catalog fingerprints before and after, independently of migration version. DatabaseMigrator retains responsibility for migration history, checksums and migration-specific privileges. [Implementation](../implementation/08.3.4-live-verification.md)

## Milestone A decisions

- Use a relational task key with a nullable project foreign key and a unique constraint with `NULLS NOT DISTINCT` for the unscoped task namespace. Exact, case-sensitive text identities use the `C` collation and a 512-byte UTF-8 repository limit. Store lifecycle timestamps at PostgreSQL microsecond resolution and durations as .NET ticks. Pin migration 1 and add versioned migration 2. [PostgreSQL 17 constraints](https://www.postgresql.org/docs/17/ddl-constraints.html)
- Use relational execution state, attempt, sequence and resource fields. Carry the nested typed policy, budget and provider outcome in a completion JSON object and typed quota windows and provenance in a separate quota JSON object. The encoders define the allowed fields. Physical JSON changes need compatible readers and a new schema migration when applicable.
- Serialize a transition by locking the execution row and then reading its joined evidence in a fresh `READ COMMITTED` statement. Compare the exact original write, use a version-predicated update, and commit the attempt or completion with its related evidence. Quota has its own append transaction. The runtime can alter only three execution columns and can append and read historical evidence. Owner-only cleanup uses explicit restrict foreign keys. [PostgreSQL 17 locking clauses](https://www.postgresql.org/docs/17/sql-select.html#SQL-FOR-UPDATE-SHARE)
- Diagnose repository failures using the operation name, a fixed category and a PostgreSQL SQLSTATE allowlist. Keep the public exception message sanitised and omit the original exception. In the acceptance harness, an uncertain commit from any concurrent writer takes precedence over ordinary failures and blocks fixture cleanup until reconciliation. [PostgreSQL 17 error codes](https://www.postgresql.org/docs/17/errcodes-appendix.html)
- The coordinator dispatches only after a fresh creation and start acknowledgement. It uses its own bounded settlement period to persist cancellation or ambiguous provider outcomes. A storage exception can leave a write unconfirmed. Callers retain the invocation UUID and inspect durable state before any separate decision about the invocation.
- Keep interactive Keychain compatibility in operator tooling. Use the explicitly selected native backend for existing credentials in the milestone command. Use a bounded private pipe and preserve case in 64-byte ASCII hexadecimal credentials through the operator tools. Report fixed native failure classifications. Unattended service credential access requires its own verified deployment design. [Apple Keychain implementations](https://developer.apple.com/documentation/Technotes/tn3137-on-mac-keychains)

Operational retention, financial record retention, crash recovery and reconciliation require deployment policies or future milestones. Production remains outside live acceptance for this migration.

[ADR 0016](0016-opinionated-defaults-and-architectural-independence.md) retains these decisions and clarifies that local PostgreSQL is the original profile preference. Remote, managed and containerised deployments remain targets. The remote verified-TLS path lacks live deployment evidence.

## Milestone B acceptance update

[ADR 0021](0021-atomic-accounting-and-durable-scheduling.md) extends this decision
with atomic reservations, durable eligibility/leases and idempotent reconciliation.
New migrations 3/1003 preserve earlier immutable SQL. Implementation has local
database verification, full regression and six native hosted targets; exact
protected-test approval is applied and the private B branch is published. Monetary dispatch remains disabled. Earlier phase statements above retain
their historical scope. [B evidence](../verification/milestone-b.md)
