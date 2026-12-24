# ADR 0038 · Bounded engineering stage graphs

Accepted for private V1 development. Locally exercised behavior and environment gates are tracked in the [coordination receipt](../verification/v03-multi-agent-coordination.md).

## Decision

A generated Build may bind a version 1 engineering stage graph to its existing parent clarification checkpoint. Each role has an exact recipient, model, funding class, maximum output and monetary quote. A closed topology identifies its prerequisites. One optional coauthor and one conditional revision bound the number of external attempts. The scheduler verifies the parent scope, role, quote, authorization and settled dependencies at admission. The worker resolves the role again for dispatch. The parent policy digest covers the graph and the committed path partition.

Configure a second author by selecting a nonempty proper subset of approved source paths for the coauthor. The primary author receives the remaining writable paths. Both recipients propose data from the same immutable Git base. The engine rejects edits outside each partition, checks original blob hashes, constructs a combined candidate, runs trusted checks and prepares a new request for an independently dispatched reviewer. The bounded revision author receives the complete approved writable set, previous changes and structured review findings. The engine repeats deterministic verification and checks candidate and report digests before acceptance. Human approval still binds publication to an exact reviewed manifest.

Each effect uses a separately acknowledged scheduler job, lease, reservation, dispatch and settlement. A completed stage has an immutable response reference. A worker recovering the parent can reconstruct a handoff using the same source identities and prompt digest. An outstanding effect keeps its original dispatch identity. Authority and capacity still apply while other roles wait. The implementation uses the existing transaction storage and PostgreSQL checkpoint representation.

## Amendment: sealed revision rounds (24 December 2026)

The single conditional revision becomes a sealed number of rounds, 0 to 8. The topology stays closed: each round adds one author revision and one final review, each with its own role, ordinal, quote and accepted output. The funding proof stays finite because the run reserves against `2 + 2 × rounds` attempts. Graphs with zero or one round keep their existing digests. A run whose authority lapses before a stage is registered may be renewed without naming a dispatch, only while no attempt of that stage exists.

A reviewer cannot run the candidate, so its acceptance does not predict the required checks. A failed check therefore consumes a sealed round exactly as a reviewer's request does: the run moves from Verify to the next author revision with a bounded, recorded report. The report is untrusted output of candidate code. It is disclosed only to the already approved recipients, is bounded and filtered, and never decides an outcome. Checks, containment and the independent review of every new candidate stay mandatory. A run cannot pass by exhausting its rounds.

## Alternatives and trade-offs

Unmanaged child invocations would share a reservation and obscure partial failure. A new graph database or queue would divide admission, recovery and cancellation across stores. The closed topology supports a finite funding proof and stable reconstruction for V1. Arbitrary operator-supplied DAGs, recursive delegation and dynamic agent-created responsibilities require further scope and validation. Current partitioning requires at least two distinct writable files. A technical conflict involving disjoint files can still pass a limited static check. The exact review and verification policy determine how much evidence exists for accepting a combined candidate.

Historical single-author configurations retain their previous policy digest and response format. Optional roles and quotas live in deployment configuration. Core gains no SDK, operating-system or hosting dependency. Deployment-funded grants and independently qualified capabilities remain separate from all role identities.

Related decisions include [durable scheduling](0021-atomic-accounting-and-durable-scheduling.md), [governed engineering stages](0035-governed-engineering-stages.md) and [engineering funding](0036-engineering-recipients-and-funding.md).
