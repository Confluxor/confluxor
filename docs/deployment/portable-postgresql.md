# Provision and verify portable PostgreSQL


**Implemented with scoped local live acceptance.** Default/custom fresh portable
identities, TLS/SCRAM, isolation, replay, rollback and migration uncertainty have
recorded test evidence. External deployment-specific acceptance and all production
changes still require operator authorisation. This documentation update runs no
database commands. [P closure and retained evidence](../verification/milestone-p-closure.md)

The approved SDK-project correction covers the two portable Python runners.
The database CLI retains its file-based entry point and its `MigratorCli.cs`
include. The isolated runner evidence scopes to the two Python entry points.
SDK 10.0.404 rejects `-m:1` when publishing a file-based app and returns an
MSBuild project error before database connection or configuration validation.
Retain a complete approved source snapshot and capture CLI build and
source-preservation evidence before a separately authorised live acceptance
run. [Native portable database diagnosis](../verification/v06-batch1-native-regressions.md)

`portableV1` targets a fresh PostgreSQL 17 database. Local native,
container-hosted, remote and managed PostgreSQL use the same migration
tool. The server must support the documented roles, membership flags and
catalogue checks. Some managed services add mandatory memberships or
extensions that prevent acceptance. The portable migrator requires no
superuser connection. The PostgreSQL administrator owns provisioning,
authentication, backups and recovery.

## Choose and provision identities

Use [the isolated test configuration](examples/portable-postgresql-test.json)
for the first run. It binds only the test roles to literal loopback port
55432. Configure `verifyFull` and use a name on the server certificate for
a remote or container-network route. Configure certificate trust for the
trusted .NET process and require SCRAM in the server authentication
policy. Review effective authentication and database access before adding
credentials.

Choose `database.identity` of `orchestrix` or `custom` and set
`database.lineage` to `portableV1`. For a custom map the configuration
must specify both environments, even when only test is provisioned.

```json
{
  "identity": "custom",
  "lineage": "portableV1",
  "customIdentity": {
    "production": {
      "database": "work_main", "owner": "work_owner",
      "migrator": "work_migrator", "runtime": "work_app"
    },
    "test": {
      "database": "work_trial", "owner": "trial_owner",
      "migrator": "trial_migrator", "runtime": "trial_app"
    }
  }
}
```

Add `credentials` and explicit `connections` under the same database
object. Database names must differ and all six role names must be distinct.
Use lowercase ASCII names up to 63 bytes, starting with a letter and
containing only letters, digits and underscores. PostgreSQL system names
and the legacy map's database and role names are reserved. Use separate
credentials, a non-login owner, a migrator limited to three connections,
and a runtime limited to ten test or twenty production connections. The
only application membership is migrator to owner with `SET TRUE`,
`INHERIT FALSE` and `ADMIN FALSE`. Grant only `CONNECT` to the two logins
at database scope. Revoke `PUBLIC` access to the database and the empty
`public` schema. Pre-existing schemas, custom defaults, role/database
settings, extra grants and partial setups require review.

For an authorised fresh local test instance running on port 55432, use a
PostgreSQL 17 `psql` client and an administrator that can create databases
and roles, and assume the new owner. The procedure checks for existing
names and prompts twice per role for distinct new passwords.

```bash
psql -X -W -h 127.0.0.1 -p 55432 -U postgres -d postgres \
  -v environment=test -v database=orchestrix_test -v owner=orchestrix_test_owner \
  -v migrator=orchestrix_test_migrator -v runtime=orchestrix_test \
  -f deploy/postgresql/provision-portable.psql
```

For a remote or managed test instance use its approved admin account and
database, the verified TLS hostname, `PGSSLMODE=verify-full`,
`PGSSLROOTCERT` pointing to the approved CA and
`PGREQUIREAUTH=scram-sha-256`. When a managed platform supplies the
administration controls separately, have its administrator implement the
same role, ACL and pristine database specification, then use the same
application checks. A managed instance that cannot meet a control is
unsupported. No Homebrew or Orchestrix-native operator tooling is required.
PostgreSQL's database creation is a separate statement. Inspect any partial
result through the administrator. Automatic adoption and cleanup are disabled.
[PostgreSQL role membership](https://www.postgresql.org/docs/17/catalog-pg-auth-members.html) ·
[Password prompting](https://www.postgresql.org/docs/17/app-psql.html)

Production provisioning is a separate operator decision after test
acceptance. Its administrative script requires `environment=production`
and `allow_production=yes`, along with production names. Production
application writes additionally require both `--allow-migration` and
`--allow-production`. Test and production passwords must be independent.

## Select transport for a connection purpose

Keep `tlsMode: "verifyFull"` for remote or TLS-only connections. Set `transportPolicy: "tls13"` where the PostgreSQL peer requires TLS 1.3. For a privately issued peer certificate, set `rootCertificateFile` to the trusted absolute CA file path for that purpose. Use the configured hostname covered by the certificate. Unset optional fields preserve the compatible floor and default trust. [PostgreSQL policy](../configuration.md#postgresql)

## Run authorised test migration and runtime checks

Apply portable migration `1035` before starting the current management Worker.
It allows the existing `AuthorityAllowed` classification in both the operational
stream and its independent governance archive. Each retains its prior records
and rejects unknown classifications. The legacy database catalog applies the
same change at migration `35`. Upgrades use the existing authorised migration
entry point and leave archive permissions in place.

Run these Bash commands from the checkout after test provisioning. The
environment references are scoped to the subshell and its trusted .NET
processes. Set both values from the distinct test passwords using the
hidden prompts. The `dotnet` file entry point may restore cached or missing
NuGet packages. On Windows use PowerShell and inject the same two scoped
environment references through the operator's credential mechanism.

```bash
(
  set -e
  export DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_CLI_TELEMETRY_OPTOUT=1
  cfg=docs/deployment/examples/portable-postgresql-test.json
  read -rs -p 'Test migrator password: ' ORCHESTRIX_SECRET_TEST_MIGRATION; printf '\n'
  read -rs -p 'Test runtime password: ' ORCHESTRIX_SECRET_TEST_RUNTIME; printf '\n'
  export ORCHESTRIX_SECRET_TEST_MIGRATION ORCHESTRIX_SECRET_TEST_RUNTIME
  operation() { dotnet run --file tools/OrchestrixHost/DatabaseOperations.cs -- "$@"; }
  operation migrate "$cfg" plan --environment test
  read -r -p 'Type APPLY_TEST to migrate this disposable test database: ' p2_confirmation
  test "$p2_confirmation" = APPLY_TEST
  operation migrate "$cfg" apply --environment test --allow-migration
  operation migrate "$cfg" validate --environment test
  operation migrate "$cfg" apply --environment test --allow-migration
  operation check-test-runtime "$cfg"
)
```

Review the plan before running apply. On a clean test target the plan
reports `Uninitialised` with pending IDs 1001 and 1002. Apply commits two
rows with their portable checksums. Validate returns two applied rows and
zero pending. The second apply reports zero new commits. The runtime check
opens the test pool and verifies the catalogued privileges and isolation
using the runtime credential. If a commit is uncertain, stop and use
`status` or `validate` to reconcile before retrying. An incompatible
lineage or modified hash requires operator review.

For a representative runtime transaction after those checks, connect as
the test runtime via `psql -X -W -h 127.0.0.1 -p 55432 -U orchestrix_test
-d orchestrix_test -v ON_ERROR_STOP=1` and run the following on the fresh
test database. Expect one execution at state 1 and version 2, then a
rollback. The trigger requires an attempt before this state change.

```sql
BEGIN;
INSERT INTO orchestration.projects VALUES ('portable-smoke', clock_timestamp());
INSERT INTO orchestration.tasks VALUES
    ('b3fdac38-f9db-49ca-9fab-b552ef2a4cb0', 'portable-smoke', 'portable-smoke', clock_timestamp());
INSERT INTO orchestration.executions (execution_id, task_key, provider_id, mode, created_at)
VALUES ('90aaca74-8bbc-4137-9ad1-16f67f081d9f', 'b3fdac38-f9db-49ca-9fab-b552ef2a4cb0',
        'portable-smoke', 0, clock_timestamp());
INSERT INTO orchestration.execution_attempts
VALUES ('49bbe4d0-6c82-4d60-a984-6f360c38e833', '90aaca74-8bbc-4137-9ad1-16f67f081d9f', clock_timestamp());
UPDATE orchestration.executions SET state = 1, version = 2
WHERE execution_id = '90aaca74-8bbc-4137-9ad1-16f67f081d9f';
SELECT state, version FROM orchestration.executions
WHERE execution_id = '90aaca74-8bbc-4137-9ad1-16f67f081d9f';
ROLLBACK;
```

Then confirm a separate `SELECT migration_id FROM metadata.schema_migrations`
is denied as the runtime. If both environments exist on the isolated
cluster, attempt the read-only connection to the opposite database with
the test runtime to confirm refusal. A full acceptance run also exercises
the custom identity map on a second pristine instance, verifies remote
TLS and SCRAM on the target network, and records architecture and outcome.
[Portable verification status](../verification/milestone-p2.md)

## Disposable local PostgreSQL with Docker

Use these commands only after operator authorisation. This explicit pull
downloads a PostgreSQL 17 image. The database uses a 256 MiB tmpfs, Docker
memory/CPU and a loopback port. Set an ephemeral synthetic administrator
password at the prompt. Docker daemon operators can inspect the temporary
container's environment. Use only synthetic credentials for this test.
The database container must reach readiness before provisioning.

```bash
docker pull postgres:17
read -rs -p 'Synthetic administrator password: ' POSTGRES_PASSWORD; printf '\n'
export POSTGRES_PASSWORD
p2_db_cid=$(docker run --detach --pull=never --publish 127.0.0.1:55432:5432 \
  --tmpfs /var/lib/postgresql/data:rw,size=256m \
  --env POSTGRES_PASSWORD --env POSTGRES_HOST_AUTH_METHOD=scram-sha-256 \
  --env POSTGRES_INITDB_ARGS=--auth-local=scram-sha-256 postgres:17)
unset POSTGRES_PASSWORD
docker exec "$p2_db_cid" pg_isready -h 127.0.0.1 -U postgres -d postgres
```

When readiness exits 0, proceed with test provisioning.

```bash
docker cp deploy/postgresql/provision-portable.psql "$p2_db_cid":/tmp/provision-portable.psql
docker exec -it "$p2_db_cid" psql -X -W -U postgres -d postgres \
  -v environment=test -v database=orchestrix_test -v owner=orchestrix_test_owner \
  -v migrator=orchestrix_test_migrator -v runtime=orchestrix_test \
  -f /tmp/provision-portable.psql
```

Use the preceding migration and runtime checks against the published
loopback port. For the SQL transaction without a host `psql` install, use
`docker exec -it "$p2_db_cid" psql -X -W -h 127.0.0.1 -U orchestrix_test -d orchestrix_test -v ON_ERROR_STOP=1`.
Once evidence is captured, remove only the captured disposable container.
The tmpfs data is discarded with it.

```bash
test -n "$p2_db_cid" && docker rm -f "$p2_db_cid"
unset p2_db_cid
```

## Separately authorised Keychain reader check

On native macOS, run under the intended interactive account after explicit
authorisation to read the existing test-purpose item. The check reads one
existing service/account pair through the .NET reader, confirms its format
and prints only success or a sanitised error. It opens no PostgreSQL
connection. Keep the existing ACL and reject any prompt that would change
persistent Keychain access. If one-time access is denied, record that
result for the account and session type being tested.

```bash
DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_CLI_TELEMETRY_OPTOUT=1 \
  dotnet run --file tools/OrchestrixHost/DatabaseOperations.cs -- \
  check-keychain config/providers.json testRuntime
```

Run `testMigration` in a separate authorised invocation if that item is in
scope. Interactive evidence does not establish unattended access.

### Current interactive reader evidence

On 3 December 2026 both `testRuntime` and `testMigration` commands above exited
0 with `Keychain credential format verified.` using unchanged source. The first
sandboxed attempt could not write the existing .NET file-app cache under Library;
the normal sandbox approval mechanism allowed the test-only retry. No database
connection, production-purpose read, credential change or persistent access grant
was performed by the agent. Earlier approximately 20-second failures remain
preserved with unknown cause. [Scoped evidence](../verification/milestone-p-publication-readiness.md).

## B migration extension

On the B implementation branch, the full embedded catalog contains 1001–1003
(portable) or 1–3 (legacy). A fresh apply therefore proposes three migrations;
an accepted P database proposes only the new scheduling/accounting migration.
The earlier two-migration command output above describes the published P branch.
The original SQL and history checksums are unchanged. B is accepted in its documented test scope. Applying it to any existing database
still requires environment-specific authorization and reviewed migration planning.
No existing reference or production database was changed by B verification.

The existing A live harness retains its original authorization boundary; its exact
protected update is approved and applied. B uses a separate explicit disposable-test
entry point. [B schema and local evidence](../verification/milestone-b.md)

## CORE forward migration draft

The draft catalogues append 1004 (portable) or 4 (legacy) to the existing lineage.
Review and verify the draft against disposable databases before authorising any
existing deployment migration. The prior catalogues and receipts keep their
recorded scope. CORE writers need the forward schema. Disable and drain
governed work, then reconcile unresolved dispatches before rolling back a
deployment. Preserve clarification and accounting history.
[CORE migration and integration scope](../implementation/milestone-core.md)


## T01 forward migration draft

Membership migrations are 1005 (portable) and 5 (legacy). The current
scheduler store requires this forward schema. Before enabling workspace
access, verify the append-only grant on the correct database lineage and
compare previous history and checksums. The migrator owns schema changes.
Runtime uses the existing verified TLS connection and the scheduler's
serialization row. Disable and drain workspace work before any rollback.
Preserve the membership journal and prevent older writers from bypassing the
revocation checks. [T01 implementation and review](../implementation/milestone-t01.md)

## T02 draft migration

The optional backlog uses the existing atomic scheduling storage. Upgrade the
portable lineage through 1006 before starting the T02 scheduler build against
that database. Legacy lineage uses migration 6. Keep previous SQL and
migration records intact. Integration must verify both lineages and the
runtime role's limited work-source table grants in a separate test database.

[T02 integration checks](../implementation/milestone-t02.md)
