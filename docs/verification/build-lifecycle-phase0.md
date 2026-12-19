# V1 Build lifecycle foundation

The foundation defines a versioned execution policy and a pure run transition
contract in `src/Confluxor.Core/BuildLifecycle`. Existing provider paths retain
their compatibility behavior until effective policies, stage storage and
authority checks are integrated. The policy separates an operational deadline
from transport, allocation and numeric ceilings already required by the native
sender and scheduler.

Migrations 52 and 1052 add the reduced schema to the existing namespaces.
Migration 1052 is checked at both portable migration and runtime boundaries.
The backfill marks accepted legacy Builds that lack sufficient evidence as
blocked. It never invents a policy, stage output, provider outcome or reservation
release. Historical scheduled jobs, settlements and artifact references stay
intact. The existing scheduling reason vocabulary now accommodates value 17
in jobs and both copies of security evidence. Build block reasons are a distinct
typed vocabulary.

The private repository-only procedure and the default reconciliation prerequisite
are documented in [session initialization](../development/session-initialization.md).
The accounting disposition is recorded in [ADR 0041](../adr/0041-receipt-bound-reconciliation.md).

Run the registered Workflows lifecycle contracts and PostgreSQL inventory checks.
The historical PGlite runner also seeds an uncertain dispatch on 1051 and checks
the 1052 upgrade and reason boundary in a separate in-memory database. The
disposable native PostgreSQL fixture checks both migration lineages, replay,
runtime privilege and schema rejection. The D3 successor fixture checks the
persisted conflict reason at the existing effect fence. These checks contain no
live provider work and confer no authority to start the installed pilot.
