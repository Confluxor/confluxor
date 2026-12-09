# V06 named team workspace creation verification

The Worker, headless CLI and Admin console implement the create operation
of the proposed installation workspace lifecycle. It uses the stock
scheduler membership transaction and existing workspace name history.
Migrations 30 and 1030 add the actor-scoped append-only replay receipt.
The portable verifier checks the expected migration stage, owner, grants,
columns and constraints. No provider dependencies, platform dependencies,
funding defaults or existing migration bytes were changed.
[Operator contract](../frontend/v06.1/team-workspace-creation.md)

## Offline evidence

- The focused Kestrel and CLI fixture exercises the production route, grant
  declaration and receipt encoding with an injected store. It verifies
  current capability revision, exact replay, owner binding, authorization
  refusal, stale conflicts, withdrawal after commit, absent cross-actor
  receipt, and client parity.
- The portal fixture verifies grant selection, exact receipt decoding and
  retry of a lost response with the original operation, including after a
  panel remount and across independent authority boundaries.
- PostgreSQL 17 WASM exercises both migration variants, the exact canonical
  membership and name inserts, replay lookup and name projection, runtime
  access limits, rollback of overlapping receipt and workspace conflicts,
  and the portable catalog's structural rejection. The SQL probe does not
  execute the C# database driver or installed management process.

```sh
dotnet build tests/independent/team-workspace-creation/TeamWorkspaceCreationChecks.csproj \
  --disable-build-servers -m:1
TMPDIR=/private/tmp dotnet tests/independent/team-workspace-creation/bin/Debug/net10.0/Orchestrix.Workflows.Tests.dll
node tests/independent/team-workspace-creation/postgres-wasm.mjs /path/to/vetted-pglite/dist/index.js
npm --prefix frontend/portal test -- tests/team-workspace-creation.unit.tsx
npm --prefix frontend/portal run build
```

The focused .NET build exited 0 with eight project outputs, two existing
NuGet warnings and zero compiler warnings or errors. The loopback and CLI
fixture exited 0 with 10 checks passed. Both PostgreSQL 17.5 WASM migration
variants passed 12 SQL checks each. The portal suite exited 0 with 721 tests
passed, including the four focused team creation cases. Portal build and
lint exited 0. Asset-budget qualification belongs to the integrated portal.

On paths with symlinked macOS temporary directories, use an existing private
physical directory for `TMPDIR`. The new native fixture is available only
for an isolated local test database. Feed its synthetic test password on
stdin and pass arguments `native legacy PORT` or `native portable PORT` to
the built fixture assembly. The fixture checks concurrently serialized
creation, exact replay after store recreation, membership visibility,
late-withdrawal rollback, separate personal defaults and atomic retained
audit with the canonical actor. It has compiled. A separately qualified
session must run both lineages, physical lost commit acknowledgement and
actual independent transport checks. Stock browser parity and exact
integrated native qualification remain open.

The installed directory journey creates a team through the production portal,
checks that another user cannot discover it, and compares the creator’s CLI
directory against the recorded operation, actor, deployment and name in
PostgreSQL. This is an authored native obligation pending execution.
