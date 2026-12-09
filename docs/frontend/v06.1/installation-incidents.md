# Installation incident observation

The administrator console at `/console/admin` and `orchestrix platform incidents`
use `GET /api/v1/platform/observability/incidents`. Supply a current linked
human identity, the token scope `platform:incidents:read` and the independently
activated `installation.incidents.read` grant. The route accepts no selectors
or body. It sets `Cache-Control: no-store`. [Installation grants](integrated-management.md#installation-reads)

The installation source is the Worker’s configured operations workspace. Only
its enabled instance-metric rules contribute to the aggregate. The Worker
counts active states Open, Escalated and Acknowledged. It requires a current,
eligible evaluation of each enabled installation rule under its latest policy
version. An acknowledgement alone cannot refresh a measurement. The response
carries one bounded count, UTC evaluation window and coverage. It contains no
workspace, rule, actor, task, provider, observed measurement or history
identifiers. Workspace incidents and their actions remain scoped to their
existing routes.

| Coverage | Active incidents |
| --- | --- |
| `current` | Exact count of active incidents among the configured installation rules, including observed zero. |
| `unavailable` | Suppressed because the Worker has no configured operations source. |
| `awaiting-evaluation` | Suppressed because no eligible rule or current evaluation is recorded. |
| `stale` | Suppressed because at least one required evaluation falls outside the two-minute window. |
| `insufficient-evidence` | Suppressed because at least one evaluation lacks a valid observation. |
| `capacity-exceeded` | Suppressed because the projection exceeded its 32-rule bound. |

PostgreSQL binds the retained policies and evaluations to a private source
seal. The Worker records intent against the exact response bytes and recipient.
An exclusive transaction lock for that source waits on no writer. If any
source row changed, the route returns a conflict before starting disclosure.
The database also retains exact acknowledgement rows used to prove that an
evaluation followed acknowledgement. The same workspace lock prevents incident writers from changing those rows while the
bounded Kestrel handoff checks the grant, bearer, credential epoch, telemetry
profile and evaluation expiry. The local handoff receipt follows the write.
No delivery inference or cross-workspace drill-down is available through this
route.

Run the Worker HTTP and CLI fixture with
`dotnet run --project tests/independent/installation-incidents/Incidents.csproj`.
Use `TMPDIR=/private/tmp` on macOS for canonical scratch paths. Run portal
checks with `npm --prefix frontend/portal run test -- tests/installation-incidents.unit.tsx`.
Both existing disposable PostgreSQL lineages are mapped in
`tests/independent/installation-incidents/test_native.py`. Those fixtures
persist tenant and installation rules, evaluate them, compare the HTTP
projection, change its source and check the exact archived intent and handoff.
The authored native cases have not run in the current environment.

The installed Worker scenario in
`tests/independent/installation-incidents/installed.py` registers policies
through HTTPS, waits for the stock evaluator, compares the aggregate to the
canonical PostgreSQL rule and evaluation, and checks both the CLI projection
and the archived exact-payload receipt. It remains pending in this environment.
The focused panel coverage is 100% of lines and 97.43% of branches.
