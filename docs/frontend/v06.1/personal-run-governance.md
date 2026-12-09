# Personal governance decisions for a run

In User mode, open an assigned run and select **Governance evidence**. The service returns the most recent decision in the current operational window for each request in that run when the current principal is its attributed actor and any explicit recipient matches. The projection excludes installation decisions, privileged exceptions, decisions for other recipients and unattributed events. An empty page indicates no matching retained rows for that scope. Once ordinary outbox retention expires, separately custodied archival evidence is outside this read.

The API is `GET /api/v1/workspaces/{workspace}/self/governance?task={task}&run={run}&limit=25`. Pass the returned `nextAfter` UUID as `after` to advance in request-ID order. Each page carries its own database watermark. Use the scoped engineer CLI command `observe run-governance TASK RUN [--after REQUEST] [--limit 1..25]` for the same projection.

The Worker verifies the current user, active workspace membership, current source assignment and revision, and immutable run registration. It records a disclosure intent for the exact bytes. The scheduler grant covers the bounded HTTP handoff. The returned fields are the request ID, rule, outcome and observation time. The read requires PostgreSQL and the ordinary `workspace:read` permission. It works with frontend assets and runtime host telemetry disabled.

Independent checks are under `tests/independent/personal-governance`. The integrated individual workflow additionally compares browser and CLI results with attributed rows in the disposable database. The personal governance projection addresses exact assigned runs. The [assigned-run provider evidence view](personal-provider-evidence.md) and [unresolved dispatch projection](personal-dispatch-recovery.md) have separate acceptance obligations. Policy incidents require workspace administration.

The query seeks the next attributed request ID and its latest state through separate scope-bound indexes. It allows up to 129 candidates per read to find a bounded page. A capacity response withholds the page if the search bound is reached.
