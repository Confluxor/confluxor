# ADR 0021 · Atomic accounting and durable scheduling

**Status:** Accepted. Milestone B has full local regression, scoped real PostgreSQL
evidence and six native hosted targets. The private branch is unmerged. This extends
[ADR 0004](0004-quota-and-cost-accounting.md), [ADR 0012](0012-budget-policy.md),
[ADR 0014](0014-postgresql-persistence.md) and
[ADR 0019](0019-fresh-portable-postgresql-lineage.md).

## Decision

Keep scheduling transitions in provider-independent Core. An
`IAtomicSchedulingStorage` adapter supplies a transaction clock and atomically
publishes queue, reservation, account and settlement changes. PostgreSQL implements
that contract alongside the existing orchestration repository. One singleton row
lock serializes transitions across processes; reads use a consistent snapshot.
Resolution and provider responses remain outside scheduler write transactions.

### Delegated provider handoff

A workspace-delegated dispatch acquires a separate, short scheduler authority
lease at the start of provider acquisition, runtime discovery and invocation.
The lease reads the exact acknowledged dispatch and current source, membership,
workspace allowlist, governance inputs and financial evidence under the same
lock used by authority mutations. PostgreSQL evaluates expiry with its own
clock. Current installation controls and identity are checked at the callback.
Adapter continuations that start a new credential request or outbound
inference operation obtain a fresh lease at that boundary.

The callback must return its pending operation without waiting for provider
completion. A launch deadline cancels a stalled callback, and database limits
bound lock, statement and idle time. A cooperative adapter checks cancellation
before its local effect. A committed withdrawal prevents later launches. A
launch already handed to the transport may still be accepted by the upstream
system during withdrawal. The in-flight watcher requests cancellation, and
the acknowledged dispatch and existing reconciliation path retain uncertain
exposure. Read-only charge receipt retrieval keeps its existing authority.

The new Core contract carries no database, provider, platform or credential
dependency. Alternate stores must explicitly implement the handoff contract and serialize
the callback with authority mutations. Stores that implement only pure state
transitions refuse delegated launches. Custom adapters with asynchronous
preparation use the handoff helper before later effects and require separate
qualification of their boundary. The subscription-first reference profile
and its direct coordinator entry point require no workspace policy.

An immutable capacity definition identifies a scope, resource and optional explicit
UTC window. Global, provider, project, project-qualified task, daily and monthly
limits constrain admission together. Global and provider concurrency accounts are
mandatory. Monetary admission additionally requires global and provider accounts
for its funding unit and explicit currency. Subscription percentages, usage credits,
prepaid debits, metered spend, tokens, duration, attempts and local slots remain
separate. Funding-specific accounts apply only to their funding type. Missing
bounds or active configured windows deny admission; expiration cannot silently
remove a constraint or invent a provider quota reset.

Acquire reserves every applicable account in one transaction. A lease contains
an opaque worker identity, unique token and monotonically increasing claim epoch.
Only a newly acknowledged acquisition and dispatch intent authorize invocation.
An acknowledgement failure requires lookup/reconciliation, never blind retry.
Expired undispatched work releases reservations and can be claimed again within
its configured claim limit. Once dispatch intent exists, expiry or cancellation
requires reconciliation and retains uncertain capacity.

Settlement evidence is append-only and has a stable UUID and format version.
Exact replay is idempotent; conflicting known final usage cannot rewrite history.
Only attributable terminal evidence can finalize consumption and release its hold.
Partial evidence is retained without treating it as a final measurement. Unknown
usage retains its hold; known terminal occupancy releases its slot. Actual overruns
are recorded in full and constrain subsequent admission. Quota deltas are never
converted to currency or attributed to a single invocation.

Persist an opaque work reference and exact version, not prompts, provider payloads,
credentials or caller grants. Trusted composition resolves that version and fresh
authority before dispatch. The scheduled execution adapter verifies identity,
funding and declared bounds, then uses the existing durable coordinator. Its
policy, capability, disclosure and spending gates remain mandatory. Monetary
provider invocation remains disabled. A settled job means accounting reached a
terminal state; inspect the linked execution outcome to determine task success.

## Persistence and compatibility

Add immutable migrations 3 and 1003 to the legacy and portable lineages. Their
identity-neutral DDL is identical; only their role adapter differs. Existing SQL
bytes and hashes are unchanged. New tables store typed numerical counters and
explicit currency/resource identities. Versioned JSON contains only resource
bounds or numerical observations. Unknown format versions and inconsistent
stored accounting fail closed. Runtime grants allow only necessary mutable
columns; capacity definitions and settlement evidence cannot be updated or deleted.

Use the existing purpose-bound connection, TLS, SCRAM, deadline, ambient-transaction
suppression and sanitized error boundaries. A failed commit acknowledgement is
reported as potentially committed. No custom cryptography, fixed algorithm in a
shared contract, new dependency or post-quantum security claim is introduced.

## Consequences and limits

The initial implementation reads the ledger and holds a single transition lock.
This favors verifiable cross-account atomicity over throughput. B does not claim
large-history or high-contention performance acceptance. Retention, indexing beyond
eligibility, management APIs and an unattended worker require later measured work.

Reservations bound admission; they cannot prevent an external provider from
exceeding an estimate. Unknown results may hold capacity indefinitely until trusted
reconciliation. A coordinator deferral after recorded intent and confirmed zero
invocations is a settled zero-use attempt; resubmission requires a new job identity.
Pre-dispatch deferral retains the current job and its explicit eligibility time.
There is no automatic paid fallback, credit redemption or cross-provider retry.

No provider/platform dependency enters Core. PostgreSQL remains an optional adapter,
and existing subscription-first/macOS defaults remain configurable and unchanged.
See [B implementation](../implementation/milestone-b.md) and
[verification status](../verification/milestone-b.md).
