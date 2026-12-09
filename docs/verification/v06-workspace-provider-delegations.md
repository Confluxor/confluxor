# V06 workspace provider-read delegation verification

The implemented operation is a fixed recipient-scoped read of effective
provider eligibility. The team Administrator's current installation
provider management grant is its outer authority. Existing provider
management and execution decisions retain their own authority contracts.
Team, recipient, mutation operation, membership revisions, activation and
expiry bind the persisted record and HTTP handoff.
[Canonical contract](../frontend/v06.1/workspace-provider-delegations.md)

The focused Kestrel fixture verifies the real route, role and installation
grant boundary with an injected persistence adapter. It exercises exact
receipt replay, stale input, scope separation, broad request rejection,
cross-workspace and wrong principal denial, expiry and explicit withdrawal.
It changes current authority while the request is preparing the HTTP
response, and uses the headless CLI for the same protected read. Portal tests
verify targeted command encoding and the minimal provider eligibility view.
Both PostgreSQL 17 WASM fixtures exercise the exact migrations, runtime
grants, catalog shape, read and append SQL, exact scope, expiry shape, replay
lookup and superseding withdrawal.

```sh
dotnet build tests/independent/workspace-provider-delegations/WorkspaceProviderDelegationChecks.csproj \
  --disable-build-servers -m:1 -p:NuGetAudit=false
TMPDIR=/private/tmp dotnet tests/independent/workspace-provider-delegations/bin/Debug/net10.0/Orchestrix.Workflows.Tests.dll
node tests/independent/workspace-provider-delegations/postgres-wasm.mjs /path/to/vetted-pglite/dist/index.js
npm --prefix frontend/portal test -- tests/workspace-provider-delegations.unit.tsx
```

The focused build exited 0 with eight project outputs, two existing NuGet
warnings and zero compiler warnings or errors. The Kestrel and CLI fixture
passed 14 checks. The unchanged workspace provider policy suite passed 22.
Both PostgreSQL 17.5 WASM variants passed 13 SQL checks each. The portal
suite passed 724 checks including three targeted cases, and portal build
and lint exited 0. Exact integrated asset budgets are tracked separately.

A physical macOS temporary path avoids symlinks when preparing disposable
private grant files. The separately compiled native fixture accepts
`native legacy PORT` or `native portable PORT` and a synthetic password on
stdin for a purpose-specific loopback test database. It covers concurrent
replay, database-time expiry, withdrawal immediately before commit, current
canonical membership, refusal of a previously assembled payload, and
positive journal attribution. Native PostgreSQL, storage acknowledgement
fault injection, installed transport and browser acceptance await an
eligible verifier. No protected fixture or historical migration changed.
No provider or platform dependency, spending or inference was introduced.


## Portal lifecycle remediation

The portal now distinguishes a rejected command from an uncertain result.
A conflict, input or expiry rejection, or changed installation grant must be followed
by a fresh exact-member read before the form permits editing. A failed read
retains the command. Tests cover corrected expiry and stale revisions, failed
refresh, exact retry after an aborted response, subject and workspace
isolation, and grant-activation change. The Administrator can switch from an
unavailable recipient to another member, then reselect the original
recipient without replaying against the wrong member or stale authority.

The owner-native directory journey now uses the installed Worker to verify
an expired command's 422 response, fresh member read, successful grant,
effective recipient read and withdrawal. It checks the retained refusal and
two exact mutation rows with the disposable database custodian. The journey
source passed syntax checks. The managed session's previously diagnosed
browser startup restriction prevents execution here.
