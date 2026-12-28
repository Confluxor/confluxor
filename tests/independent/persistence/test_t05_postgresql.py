"""Disposable PostgreSQL acceptance for both T05 migration lineages.

Requires installed PostgreSQL 17 and .NET 10. Uses a new private cluster only,
loopback SCRAM authentication and synthetic credentials. No existing database,
credential store, hosted service, migration bytes or machine configuration is used.
"""
import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import shutil
import signal
import socket
import subprocess
import sys
import tempfile
import time
import unittest
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "scripts"))
import postgres_fixture as pg
import fixture_diagnostics as diag

MIGRATIONS = ROOT / 'src/Orchestrix.Persistence.PostgreSql/Migrations/Sql'


class DisposablePostgreSqlFixture:
    log_directory = "t05-postgresql"

    extra_postgres_tools = ()
    extra_tools = ()

    @classmethod
    def setUpClass(cls):
        if sys.platform not in ("linux", "darwin"):
            raise pg.PrerequisiteError("unsupported-platform", "Private Unix-socket fixture requires macOS or Linux")
        versions = pg.check_tools((*pg.COMMON_TOOLS, *cls.extra_postgres_tools))
        cls.source_state = diag.source_state()
        cls.pg_version = re.search(r"\(PostgreSQL\) (17\.\d+)", versions["postgres"]).group(1)
        cls.startup_failures = []
        cls.failure_details = []
        cls.lifecycle_phase = "setup"
        cls.worker_launches = []
        cls.owned_workers = []
        cls.tools = {name: shutil.which(name) for name in (*versions, "dotnet", *cls.extra_tools)}
        missing = [name for name, path in cls.tools.items() if not path]
        if missing:
            raise pg.PrerequisiteError("missing-dependency", ", ".join(missing))
        # Register cleanup before creating sockets, opening logs or starting a child.
        # A direct benchmark caller also gets cleanup if setup raises.
        cls.root = Path(tempfile.mkdtemp(prefix="ox-pg-", dir="/private/tmp" if sys.platform == "darwin" else None)).resolve()
        cls.server = None
        cls.bootstrap_stop_failure = None
        cls.ipc_before = None
        cls.root_identity = cls.root.stat()
        cls.addClassCleanup(cls.tearDownClass)
        try:
            cls.password = secrets.token_hex(32)
            cls.env = pg.fixture_env()
            cls.env.update(PGUSER="t05_fixture_admin", PGDATABASE="postgres",
                           DOTNET_GENERATE_ASPNET_CERTIFICATE="false", DOTNET_CLI_TELEMETRY_OPTOUT="1")
            cls.hashes = {p: hashlib.sha256(p.read_bytes()).hexdigest() for p in MIGRATIONS.glob("*.sql")}
            cls.ipc_before = pg.ipc_snapshot()
            cls.record("IPC before fixture", json.dumps(cls.ipc_before))
            pg.require_headroom(cls.ipc_before)
            try:
                with socket.socket() as listener:
                    listener.bind(("127.0.0.1", 0))
                    cls.port = listener.getsockname()[1]
            except OSError as exc:
                detail = f"loopback bind: {exc}"
                raise pg.PrerequisiteError(pg.classify(detail, "initialization-failure"), detail) from exc
            cls.env["PGPORT"] = str(cls.port)
            cls.new_cluster("source")
            cls.lifecycle_phase = "database-preparation"
            cls.prepare_databases()
            cls.lifecycle_phase = "verification"
        except BaseException as exc:
            status = exc.status if isinstance(exc, pg.PrerequisiteError) else "fixture-setup-failure"
            cls.startup_failures.append(status if status in diag.HOST_CATEGORIES else "fixture-setup-failure")
            cls.failure_details.append({"phase": cls.lifecycle_phase, **diag.exception_failure(exc)})
            cls.tearDownClass()
            raise

    @classmethod
    def record(cls, label, output):
        with (cls.root / "verification.log").open("a") as file:
            file.write(f"{label}\n{output}\n")

    @classmethod
    def new_cluster(cls, name):
        if cls.server is not None:
            raise RuntimeError("Stop the previous fixture child before creating a cluster")
        cls.data = cls.root / (name + "-cluster")
        cls.socket = cls.root / (name + "-socket")
        cls.socket.mkdir(mode=0o700)
        cls.env["PGHOST"] = str(cls.socket)
        before = pg.ipc_snapshot()
        cls.record("IPC before initdb", json.dumps(before))
        pg.require_headroom(before)
        try:
            output = pg.initialize([cls.tools["initdb"], "-D", str(cls.data), "-U", "t05_fixture_admin",
                                    "--auth-local=trust", "--auth-host=scram-sha-256",
                                    "--no-locale", "--encoding=UTF8"], cls.env)
        except pg.PrerequisiteError as exc:
            if isinstance(exc, pg.UnconfirmedBootstrapStop):
                cls.bootstrap_stop_failure = exc
            cls.record("initdb failure", exc.detail)
            raise
        cls.record("initdb", output)
        after = pg.ipc_snapshot()
        cls.record("IPC after initdb", json.dumps(after))
        pg.check_allocation(before, after)
        pg.require_headroom(after)
        with (cls.data / "postgresql.conf").open("a") as file:
            file.write(f"\nlisten_addresses = '127.0.0.1'\nport = {cls.port}\n")
            file.write("unix_socket_directories = '" + str(cls.socket).replace("'", "''") + "'\n")
            file.write("password_encryption = 'scram-sha-256'\nfsync = on\n")
        cls.start()

    @classmethod
    def command(cls, tool, *arguments, data=None, env=None, expected=0, lineage=None, driver_step=None):
        result = subprocess.run([cls.tools[tool], *arguments], input=data, text=True,
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, env=env or cls.env, timeout=120)
        # A successful query can return synthetic credentials, row identities or protocol data.
        # Callers receive their result in memory; only a fixed tool exit and safe failures go to disk.
        cls.record(f"{tool}: exit {result.returncode}", "")
        if expected is not None and result.returncode != expected:
            error = diag.FixtureCommandFailure(tool, expected, result.returncode, result.stdout,
                                               lineage=lineage, driver_step=driver_step)
            if len(cls.failure_details) < 64:
                cls.failure_details.append({"phase": cls.lifecycle_phase, **error.evidence})
            raise error
        return result

    @staticmethod
    def native_driver_failure(result, lineage):
        completed = sum(line.startswith("PASS ") for line in result.stdout.splitlines())
        return diag.FixtureCommandFailure("dotnet", 0, result.returncode,
            result.stdout + "\n" + result.stderr, lineage=lineage, completed_checks=completed)

    http_failure = staticmethod(diag.FixtureHttpFailure)

    @classmethod
    def sql(cls, database, query, runtime=None, expected=0):
        env = {**cls.env, 'PGDATABASE': database}
        if runtime:
            env.update(PGHOST='127.0.0.1', PGUSER=runtime, PGPASSWORD=cls.password)
        return cls.command('psql', '-X', '-qAt', '-v', 'ON_ERROR_STOP=1', '-v', 'VERBOSITY=verbose', data=query, env=env, expected=expected)

    @classmethod
    def start(cls):
        if cls.server is not None:
            raise RuntimeError("Fixture already owns a PostgreSQL child")
        # Keep the actual child handle. A PID file, OS user or matching IPC ID
        # cannot establish ownership of another server.
        log = cls.root / "postgres.log"
        try:
            with log.open("ab") as output:
                offset = output.tell()
                cls.server = subprocess.Popen([cls.tools["postgres"], "-D", str(cls.data)],
                    env=cls.env, stdin=subprocess.DEVNULL, stdout=output, stderr=subprocess.STDOUT)
        except OSError as exc:
            raise pg.PrerequisiteError(pg.classify(str(exc), "initialization-failure"), str(exc)) from exc
        deadline = time.monotonic() + 30
        last = ""
        while cls.server.poll() is None and time.monotonic() < deadline:
            try:
                probe = subprocess.run([cls.tools["psql"], "-X", "-qAt", "-c", "SELECT 1"],
                    env={**cls.env, "PGCONNECT_TIMEOUT": "2"}, text=True, capture_output=True, timeout=5)
            except (OSError, subprocess.TimeoutExpired) as exc:
                last = f"Private socket readiness probe failed: {exc}\n"
                break
            if probe.returncode == 0 and probe.stdout.strip() == "1":
                return
            last = probe.stderr
            time.sleep(0.1)
        with log.open("rb") as source:
            source.seek(offset)
            detail = (last + source.read().decode(errors="replace")).replace(cls.password, "[redacted]")
        cls.record("PostgreSQL startup failure", detail)
        raise pg.PrerequisiteError(pg.classify(detail, "initialization-failure"), detail)

    @classmethod
    def stop_database(cls):
        child = cls.server
        if child is None:
            return
        try:
            if child.poll() is None:
                child.send_signal(signal.SIGINT)  # PostgreSQL fast shutdown
                try:
                    child.wait(timeout=30)
                except subprocess.TimeoutExpired:
                    child.send_signal(signal.SIGQUIT)  # immediate shutdown of this disposable child
                    child.wait(timeout=10)
        except (OSError, subprocess.TimeoutExpired) as exc:
            raise pg.PrerequisiteError("cleanup-failure", f"Retained fixture at {cls.root}: {exc}") from exc
        cls.server = None

    @classmethod
    def create_database(cls, database, owner, migrator, runtime):
        cls.sql('postgres', f"""
CREATE ROLE {owner} NOLOGIN NOINHERIT;
CREATE ROLE {migrator} LOGIN NOINHERIT CONNECTION LIMIT 3 PASSWORD '{cls.password}';
CREATE ROLE {runtime} LOGIN NOINHERIT CONNECTION LIMIT 10 PASSWORD '{cls.password}';
GRANT {owner} TO {migrator} WITH INHERIT FALSE, SET TRUE;
CREATE DATABASE {database} OWNER {owner};
SET ROLE {owner};
REVOKE ALL ON DATABASE {database} FROM PUBLIC;
GRANT CONNECT ON DATABASE {database} TO {migrator}, {runtime};
""")
        cls.sql(database, f'SET ROLE {owner}; REVOKE ALL ON SCHEMA public FROM PUBLIC;')

    @classmethod
    def probe(cls, lineage, action):
        result = cls.command('dotnet', str(cls.dll), lineage, action, str(cls.port), data=cls.password + '\n',
                             lineage=lineage, driver_step=action)
        print(result.stdout.strip())

    @classmethod
    def tearDownClass(cls):
        if cls.root is None:
            return
        root = cls.root
        lifecycle = {"status": "incomplete", "phase": "stop", "database": "unconfirmed",
                     "directory": "retained", "ipc": "unverified"}
        receipt = None

        def new_receipt():
            diagnostics = ROOT / "diagnostics" / cls.log_directory
            diagnostics.mkdir(parents=True, exist_ok=True)
            return Path(tempfile.mkdtemp(prefix="fixture-", dir=diagnostics))

        try:
            if getattr(cls, "bootstrap_stop_failure", None):
                raise cls.bootstrap_stop_failure
            cls.stop_database()
            lifecycle["database"] = "stopped"
            # Recheck ownership after shutdown, before reading any logs or removing the directory.
            if not getattr(cls, "root_identity", None) or root.is_symlink() or not os.path.samestat(cls.root_identity, root.stat()):
                raise pg.PrerequisiteError("cleanup-failure", "Private directory identity changed")
            workers = getattr(cls, "owned_workers", [])
            unconfirmed = sum(child.poll() is None for child in workers)
            lifecycle.update(workersStarted=len(workers), workersStopped=len(workers)-unconfirmed)
            if unconfirmed:
                raise pg.PrerequisiteError("cleanup-failure", "Owned worker shutdown is unconfirmed")
            receipt = new_receipt()
            lifecycle["phase"] = "ipc"
            try:
                after = pg.ipc_snapshot()
                cls.record("IPC after fixture", json.dumps(after))
                if after["supported"] and cls.ipc_before and cls.ipc_before["supported"]:
                    lifecycle.update(allocatedBefore=cls.ipc_before["allocated"], allocatedAfter=after["allocated"])
                    pg.check_allocation(cls.ipc_before, after)
                    lifecycle["ipc"] = "checked"
                elif not after["supported"]:
                    lifecycle["ipc"] = "unsupported"
            finally:
                if receipt:
                    try:
                        diag.archive(root, receipt, cls.source_state, cls.pg_version, cls.startup_failures,
                                     cls.worker_launches, getattr(cls, "failure_details", []))
                    except Exception:
                        lifecycle["phase"] = "archive"
                        raise
            lifecycle["phase"] = "remove"
            shutil.rmtree(root)
            cls.root = None
            lifecycle.update(status="completed", phase="complete", directory="removed")
        except OSError as exc:
            lifecycle.update(status="failed", failure=diag.exception_failure(exc))
            raise pg.PrerequisiteError("cleanup-failure", f"Inspect fixture directory {root}: {exc}") from exc
        except Exception as exc:
            lifecycle.update(status="failed", failure=diag.exception_failure(exc))
            raise
        finally:
            if receipt is None and hasattr(cls, "source_state"):
                receipt = new_receipt()
            if receipt:
                with (receipt / "lifecycle.json").open("x") as dest:
                    json.dump(lifecycle, dest, indent=2)
                    dest.write("\n")
                print("Fixture diagnostics:", receipt.relative_to(ROOT), flush=True)


class _T05BuildDatabaseFixture(DisposablePostgreSqlFixture):
    @classmethod
    def prepare_databases(cls):
        cls.create_database('engineering_orchestrator_test', 'orchestrator_test_owner',
                            'orchestrator_test_migrator', 'orchestrator_test')
        cls.create_database('t05_portable_test', 't05_portable_owner',
                            't05_portable_migrator', 't05_portable_runtime')
        project = cls.root / 'Acceptance.csproj'
        project.write_text(f'''<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
<ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
<JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>
</PropertyGroup><ItemGroup><ProjectReference Include="{escape(str(ROOT / 'src/Confluxor.Persistence.PostgreSql/Confluxor.Persistence.PostgreSql.csproj'))}" /></ItemGroup></Project>''')
        (cls.root / 'Program.cs').write_text(SOURCE)
        cls.command('dotnet', 'build', str(project), '--disable-build-servers', '-m:1')
        cls.dll = cls.root / 'bin/Debug/net10.0/Acceptance.dll'
        for lineage in ('legacy', 'portable'):
            cls.probe(lineage, 'apply')


class T05PostgreSqlAcceptance(_T05BuildDatabaseFixture, unittest.TestCase):
    def test_01_runtime_grants_and_cross_database_isolation(self):
        for database, runtime, other in (
            ('engineering_orchestrator_test', 'orchestrator_test', 't05_portable_test'),
            ('t05_portable_test', 't05_portable_runtime', 'engineering_orchestrator_test')):
            with self.subTest(database=database):
                for table in ('draft_publication_intents', 'draft_publication_events'):
                    answer = self.sql(database, f"SELECT has_table_privilege(current_user, 'orchestration.{table}', 'SELECT') AND has_table_privilege(current_user, 'orchestration.{table}', 'INSERT') AND NOT has_table_privilege(current_user, 'orchestration.{table}', 'UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER');", runtime)
                    self.assertEqual(answer.stdout.strip(), 't')
                    for mutation in (f'UPDATE orchestration.{table} SET payload=payload;', f'DELETE FROM orchestration.{table};'):
                        rejected = self.sql(database, mutation, runtime, expected=None)
                        self.assertNotEqual(rejected.returncode, 0)
                        self.assertIn('permission denied', rejected.stdout)
                denied = self.sql(other, 'SELECT 1;', runtime, expected=None)
                self.assertNotEqual(denied.returncode, 0)
                self.assertIn('permission denied', denied.stdout)

    def test_02_concurrent_claim_receipt_and_restart(self):
        for lineage in ('legacy', 'portable'):
            self.probe(lineage, 'seed')
            self.probe(lineage, 'claim')
        type(self).stop_database()
        type(self).start()
        for lineage in ('legacy', 'portable'):
            self.probe(lineage, 'receipt')
        type(self).stop_database()
        type(self).start()
        for lineage in ('legacy', 'portable'):
            self.probe(lineage, 'verify')

    def test_03_portable_rejects_unexpected_table(self):
        database = 't05_portable_test'
        self.sql(database, 'SET ROLE t05_portable_owner; CREATE TABLE orchestration.unexpected_probe(id integer); GRANT SELECT,INSERT ON orchestration.unexpected_probe TO t05_portable_runtime;')
        try:
            self.probe('portable', 'reject-extra')
        finally:
            self.sql(database, 'SET ROLE t05_portable_owner; DROP TABLE orchestration.unexpected_probe;')
        self.probe('portable', 'read')

    def test_04_migration_bytes_unchanged(self):
        self.assertEqual(self.hashes, {p: hashlib.sha256(p.read_bytes()).hexdigest() for p in MIGRATIONS.glob('*.sql')})

    def test_05_build_policy_intake_and_source_seal(self):
        for lineage in ('legacy', 'portable'):
            with self.subTest(lineage=lineage):
                self.probe(lineage, "build-lifecycle-intake")


    def test_07_operational_outbox_cursor_rollback_and_retention(self):
        scope = "64ad9109-f34e-4fb6-a4cb-d108ee9bfa31"
        for lineage, database, owner in (
            ("legacy", "engineering_orchestrator_test", "orchestrator_test_owner"),
            ("portable", "t05_portable_test", "t05_portable_owner")):
            runtime = "orchestrator_test" if lineage == "legacy" else "t05_portable_runtime"
            self.sql(database, Path(__file__).with_name("v04_operational_schema.sql").read_text(), runtime)
            self.probe(lineage, "outbox-write")
            self.probe(lineage, "outbox-reopen")
            # Inject a mandatory evidence-write failure solely on this disposable workspace.
            self.sql(database, f"SET ROLE {owner}; ALTER TABLE observability.operational_events "
                               f"ADD CONSTRAINT fixture_outage CHECK (workspace_id <> '{scope}'::uuid) NOT VALID;")
            try:
                self.probe(lineage, "outbox-rollback")
            finally:
                self.sql(database, f"SET ROLE {owner}; ALTER TABLE observability.operational_events DROP CONSTRAINT fixture_outage;")
            # Advance just the projection's expiry clock. Ledger receipts keep their original timestamps.
            self.sql(database, f"SET ROLE {owner}; UPDATE observability.operational_events "
                               f"SET persisted_at=clock_timestamp()-interval '30 days' WHERE workspace_id='{scope}'::uuid;")
            self.probe(lineage, "outbox-retention")


class T05BuildSourceAuthorityAcceptance(_T05BuildDatabaseFixture, unittest.TestCase):
    def test_build_invocation_survives_expired_source_projection(self):
        for lineage in ('legacy', 'portable'):
            with self.subTest(lineage=lineage):
                self.probe(lineage, "build-lifecycle-source-authority")

class T05BuildMeteredBudgetAcceptance(_T05BuildDatabaseFixture, unittest.TestCase):
    def test_build_budget_reserves_metered_exposure(self):
        for lineage in ('legacy', 'portable'):
            with self.subTest(lineage=lineage):
                self.probe(lineage, "build-lifecycle-metered-budget")

class T05BuildVerificationAcceptance(_T05BuildDatabaseFixture, unittest.TestCase):
    def test_verified_candidate_advances_durable_run(self):
        for lineage in ('legacy', 'portable'):
            with self.subTest(lineage=lineage):
                self.probe(lineage, "build-lifecycle-verification")

class T05LegacyBuildAdoptionAcceptance(_T05BuildDatabaseFixture, unittest.TestCase):
    def test_typed_successor_imports_completed_author_without_settling_original_review(self):
        for lineage in ('legacy', 'portable'):
            with self.subTest(lineage=lineage):
                self.probe(lineage, "build-lifecycle-adoption")

class T05CarriedBuildAuthorAcceptance(_T05BuildDatabaseFixture, unittest.TestCase):
    def test_renewal_carries_completed_author_without_reserving_or_dispatching_it_again(self):
        for lineage in ('legacy', 'portable'):
            with self.subTest(lineage=lineage):
                self.probe(lineage, "build-lifecycle-carryover")

class T05TypedSenderJsonAcceptance(_T05BuildDatabaseFixture, unittest.TestCase):
    def test_typed_binding_projection_keeps_accounting_and_authorization_fields(self):
        for lineage in ('legacy', 'portable'):
            with self.subTest(lineage=lineage):
                self.probe(lineage, "typed-sender-json")


SOURCE = r'''
using System.Reflection;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;
using Confluxor.Core;
using Confluxor.Core.Context;
using Confluxor.Core.Persistence;
using Confluxor.Core.Scheduling;
using Confluxor.Core.Workflows;
using Confluxor.Persistence.PostgreSql;
using Confluxor.Persistence.PostgreSql.Migrations;

var portable = args[0] == "portable";
var action = args[1];
var port = int.Parse(args[2]);
var password = Console.ReadLine() ?? throw new Exception("Synthetic fixture credential missing");
var identity = portable ? new PostgreSqlDeploymentIdentity(
    new("t05_portable_unused", "t05_unused_owner", "t05_unused_migrator", "t05_unused_runtime"),
    new("t05_portable_test", "t05_portable_owner", "t05_portable_migrator", "t05_portable_runtime"))
    : PostgreSqlDeploymentIdentity.Legacy;
var lineage = portable ? PostgreSqlMigrationLineage.PortableV1 : PostgreSqlMigrationLineage.Legacy;
var runtime = new PostgreSqlConnectionOptions(PostgreSqlConnectionPurpose.TestRuntime,
    PostgreSqlTlsMode.DisableOnLoopback, identity, lineage)
    { Host = "127.0.0.1", Port = port, Database = identity.Test.Database, Username = identity.Test.Runtime };
var run = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
var manifest = new DraftReviewManifest(run, run, run, run, "v1",
    new("repo", "7", "fixture/project", "main", new('a', 40), new('b', 40)),
    "diff", "report", "policy", "t04-candidate:fixture", ["unit"]);
var intent = new DraftPublicationIntent(manifest, manifest.Seal(), DateTimeOffset.UnixEpoch);
var digest = intent.Digest;
var receipt = new PublishedDraft(17, 3, "https://github.com/fixture/project/pull/3", "draft");
void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
Check(!JsonSerializer.IsReflectionEnabledByDefault, "Reflection serialization must remain disabled");
if (action == "apply")
{
    var options = new PostgreSqlConnectionOptions(PostgreSqlConnectionPurpose.TestMigration,
        PostgreSqlTlsMode.DisableOnLoopback, identity, lineage)
        { Host = "127.0.0.1", Port = port, Database = identity.Test.Database, Username = identity.Test.Migrator };
    await using var migrationSource = new PostgreSqlConnectionSource(options, password);
    var runner = new MigrationRunner(MigrationCatalog.LoadEmbedded(lineage));
    var expected = Enumerable.Range(lineage == PostgreSqlMigrationLineage.Legacy ? 1 : 1001, 61)
        .Select(id => (long)id).ToArray();
    var applied = await runner.RunAsync(migrationSource, new(MigrationAction.Apply, AllowMigration: true));
    Check(applied.Error == MigrationError.None && applied.Committed.Select(row => row.Id).SequenceEqual(expected), "Migration application: " + applied.Error + "; failed=" + applied.FailedMigrationId);
    var replay = await runner.RunAsync(migrationSource, new(MigrationAction.Apply, AllowMigration: true));
    Check(replay.Error == MigrationError.None && replay.Committed.IsEmpty, "Migration replay failed");
    var check = await runner.RunAsync(migrationSource, new(MigrationAction.Validate));
    Check(check.Error == MigrationError.None && check.Plan!.Pending.IsEmpty && check.Plan.Applied.SequenceEqual(applied.Committed), "Migration checksum validation failed");
    Console.WriteLine($"PASS {args[0]} {expected.Length} migrations applied; replay and checksum validation");
    return;
}
await using var source = new PostgreSqlConnectionSource(runtime, password);
var store = new PostgreSqlOrchestrationPersistence(source);
if (action == "typed-sender-json")
{
    await using var db = await source.OpenConnectionAsync();
    await using var query = new NpgsqlCommand("""
        WITH sample(checkpoint) AS (VALUES (
            '{"PersonalProviderManagedSubscription":true,"ProviderDispatch":{"CredentialGeneration":"fixture-generation",
             "StableBuildRoute":"fixture-route","Funding":1,"FundingAuthority":null,
             "ReservationDigest":"fixture-reservation","Qualification":"fixture-qualification"}}'::jsonb
        ))
        SELECT ((checkpoint -> 'ProviderDispatch'::text) -
                    ARRAY['PersonalProviderManagedSubscription','CredentialGeneration','StableBuildRoute']::text[]) =
            '{"Funding":1,"FundingAuthority":null,"ReservationDigest":"fixture-reservation","Qualification":"fixture-qualification"}'::jsonb
            AND checkpoint -> 'PersonalProviderManagedSubscription'::text = 'true'::jsonb
            AND NOT ((checkpoint -> 'ProviderDispatch'::text) ? 'PersonalProviderManagedSubscription')
            AND ((checkpoint -> 'ProviderDispatch'::text) - 'PersonalProviderManagedSubscription'::text) ? 'CredentialGeneration'
        FROM sample;
        """, db);
    Check(await query.ExecuteScalarAsync() is true, "Typed sender projection must keep the exact funding, reservation and qualification tuple");
    Console.WriteLine($"PASS {args[0]} typed JSONB sender projection preserves funding and authority fields");
    return;
}
if (action is "build-lifecycle-intake" or "build-lifecycle-source-authority" or "build-lifecycle-metered-budget" or "build-lifecycle-verification" or "build-lifecycle-adoption" or "build-lifecycle-carryover")
{
    var sourceAuthority = action == "build-lifecycle-source-authority";
    var meteredBudget = action == "build-lifecycle-metered-budget";
    // A carried author shares the typed subscription author setup of the adoption scenario.
    var carryResult = action == "build-lifecycle-carryover";
    var adoptResult = action == "build-lifecycle-adoption" || carryResult;
    var verifyResult = action == "build-lifecycle-verification" || adoptResult;
    var workspace = Guid.NewGuid();
    var actor = Guid.NewGuid();
    Check(await store.TransactAsync(tx => tx.BootstrapWorkspace(workspace, actor)) == SchedulingStatus.Applied,
        "Build workspace fixture");
    var project = (await store.CreateEngineeringProjectAsync(workspace, actor, Guid.NewGuid(), "Build fixture",
        EngineeringProjectVisibility.Personal, () => true, default)).Project ?? throw new Exception("Build project fixture");
    var binding = new EngineeringProfileBinding(Guid.NewGuid(), new('a', 64));
    var profile = (await store.SaveEngineeringCodeProfileAsync(workspace, project.Id, actor, null, Guid.NewGuid(), 0,
        "Build fixture", binding, false, () => true, default)).Profile ?? throw new Exception("Build profile fixture");
    var stage = new BuildStageLimits(60, 120, 300, 2, 2);
    var execution = new BuildExecutionPolicy(1, 3600, 3600, 4096, 1024, 4096, 4096, 65536, 0, 0, 1,
        [.. Enumerable.Repeat(stage, Enum.GetValues<BuildStage>().Length)]);
    var policy = new EngineeringProfilePolicy(binding, Guid.NewGuid(), "local-directory", new('b', 64),
        new('c', 64), null) { BuildPolicy = execution };
    EngineeringProfilePolicy? Resolve(EngineeringProfileBinding requested) => requested == binding ? policy : null;
    var command = new EngineeringRunIntentRequest(Guid.NewGuid(), project.Id, profile.Id, profile.Revision,
        WorkflowMode.Build, null, null, "Fixture source instruction");
    var build = (await store.CreateEngineeringRunIntentAsync(workspace, actor, command, Resolve, () => true, default)).Intent
        ?? throw new Exception("Durable Build intake");
    Check((await store.CreateEngineeringRunIntentAsync(workspace, actor, command, Resolve, () => true, default)) is
        { Status: SchedulingStatus.AlreadyApplied, Intent: { } replay } && replay == build, "Exact Build intake replay");
    await using var connection = await source.OpenConnectionAsync();
    async Task<string> ReadPosition()
    {
        using var read = new NpgsqlCommand("""
            SELECT concat_ws(':', r.state, r.stage, r.version, r.policy_digest, p.version,
                (SELECT count(*) FROM orchestration.scheduled_jobs WHERE job_id=r.run_id))
            FROM orchestration.engineering_runs r JOIN orchestration.execution_policies p ON r.policy_digest=p.digest
            WHERE r.run_id=$1
            """, connection);
        read.Parameters.AddWithValue(build.Run);
        return (string)(await read.ExecuteScalarAsync() ?? throw new Exception("Durable Build state is absent"));
    }
    Check(await ReadPosition() == $"1:1:1:{execution.Digest()}:1:0", "Admission pins policy without creating a job");
    var baseline = new EngineeringSourceBaseline(workspace, build.Run, policy.Repository, policy.SourcePolicy, new('d', 64));
    var open = await store.ReadEngineeringSourceAcquisitionAsync(workspace, actor, build.Operation,
        (_, requested) => Resolve(requested), () => true, default);
    Check(open is { Baseline: null, CaptureTimeRemaining: { } remaining, CaptureCloseBy: not null } &&
        remaining == TimeSpan.FromSeconds(stage.StartToCloseSeconds), "Source capture receives its pinned deadline before starting");
    Check(await store.SealEngineeringSourceAsync(build, baseline, (_, requested) => Resolve(requested), () => false, default)
        is null && await ReadPosition() == $"1:1:1:{execution.Digest()}:1:0", "Denied source seal has no lifecycle transition");
    for (var index = 0; index < 2; index++)
        Check(await store.SealEngineeringSourceAsync(build, baseline, (_, requested) => Resolve(requested), () => true, default)
            == baseline, "Source seal and replay");
    Check(await ReadPosition() == $"2:2:2:{execution.Digest()}:1:0", "Source seal advances the exact run once");
    Check(!await store.RecordBuildRunFaultAsync(build with { Principal = Guid.NewGuid() },
        BuildReasonCode.ArtifactIntegrityError, default), "Only the exact recorded intent can be blocked");
    for (var index = 0; index < 2; index++)
        Check(await store.RecordBuildRunFaultAsync(build, BuildReasonCode.ArtifactIntegrityError, default),
            "A per-run artifact fault is recorded idempotently");
    Check(await ReadPosition() == $"11:2:3:{execution.Digest()}:1:0", "The fault preserves the stage and creates no job");

    var limited = (await store.CreateEngineeringRunIntentAsync(workspace, actor, command with { Operation = Guid.NewGuid() },
        Resolve, () => true, default)).Intent ?? throw new Exception("Output budget fixture");
    Check(await store.SealEngineeringSourceAsync(limited, baseline with { Run = limited.Run },
        (_, requested) => Resolve(requested), () => true, default) is not null, "Output budget fixture source seal");
    for (var index = 0; index < 2; index++)
        Check(await store.RecordBuildRunFaultAsync(limited, BuildReasonCode.BudgetExhausted, default),
            "A proven output limit blocks the run idempotently");
    using (var read = new NpgsqlCommand("""
        SELECT concat_ws(':',state,stage,blocked_reason,resume_to,version)
        FROM orchestration.engineering_runs WHERE run_id=$1
        """, connection))
    {
        read.Parameters.AddWithValue(limited.Run);
        Check((string?)await read.ExecuteScalarAsync() == $"11:2:{(short)BuildReasonCode.BudgetExhausted}:2:3",
            "Budget exhaustion is durable and preserves the stage");
    }

    var brief = policy with { BuildPolicy = execution with
        { Stages = execution.Stages.SetItem(0, new(1, 1, 2, 1, 2)) } };
    EngineeringProfilePolicy? ResolveBrief(EngineeringProfileBinding requested) => requested == binding ? brief : null;
    var expired = (await store.CreateEngineeringRunIntentAsync(workspace, actor, command with { Operation = Guid.NewGuid() },
        ResolveBrief, () => true, default)).Intent ?? throw new Exception("Short source capture fixture");
    var initialCapture = await store.ReadEngineeringSourceAcquisitionAsync(workspace, actor, expired.Operation,
        (_, requested) => ResolveBrief(requested), () => true, default);
    Check(initialCapture?.CaptureCloseBy is not null, "The source deadline is pinned to durable intake");
    await Task.Delay(TimeSpan.FromSeconds(2.1));
    var expiredCapture = await store.ReadEngineeringSourceAcquisitionAsync(workspace, actor, expired.Operation,
        (_, requested) => ResolveBrief(requested), () => true, default);
    Check(expiredCapture is { Baseline: null, CaptureTimeRemaining: { Ticks: 0 } } &&
        expiredCapture.CaptureCloseBy == initialCapture!.CaptureCloseBy &&
        await store.SealEngineeringSourceAsync(expired, baseline with { Run = expired.Run },
            (_, requested) => ResolveBrief(requested), () => true, default) is null,
        "Reopening cannot move a source deadline or seal an expired capture");

    var workSource = new WorkSourceKey(workspace, Guid.NewGuid(), "fixture-repository");
    var sourcePolicy = new WorkSourceRegistration(workSource, "fixture", TimeSpan.FromMinutes(5), [actor]);
    var observedAt = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero).AddMinutes(-1);
    var issue = new SourceIssue("42", "42", "https://github.com/fixture/project/issues/42", observedAt,
        observedAt, "fixture-provider-revision", "Independent content pin", "Fixture instruction", "open", ["owner-account"])
        { ContentRevision = new string('e', 64) };
    await store.TransactAsync(tx =>
    {
        tx.ConfigureWorkSources([sourcePolicy]);
        Check(tx.ApplyWorkSourcePage(workSource, actor, 0, new([issue]), new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero), null) ==
            SchedulingStatus.Applied, "Import exact fixture issue");
        Check(tx.SetSourceMapping(workSource, actor, "owner-account", actor, 1) == SchedulingStatus.Applied,
            "Map exact fixture source owner");
        return true;
    });
    var projection = (await store.TransactAsync(tx => tx.ReadBacklog(workspace, actor, Guid.Empty, 10)))!.Value.Single();
    var importedProfile = policy with { SourceKind = "remote-git", WorkSource = workSource };
    EngineeringProfilePolicy? ResolveImported(EngineeringProfileBinding requested) => requested == binding ? importedProfile : null;
    var importedCommand = command with { Operation = Guid.NewGuid(), ImportedTask = projection.Id,
        ExpectedTaskRevision = issue.ContentRevision, Prompt = null };
    var imported = (await store.CreateEngineeringRunIntentAsync(workspace, actor, importedCommand, ResolveImported, () => true, default)).Intent
        ?? throw new Exception("Content-bound Build intake");
    Check(imported.TaskContentRevision == issue.ContentRevision, "Persist the exact content revision on intake");

    await store.TransactAsync(tx =>
    {
        tx.ConfigureWorkSources([sourcePolicy with { Freshness = TimeSpan.FromMinutes(6) }]);
        var cursor = tx.ReadWorkSource(workSource, actor) ?? throw new Exception("Fixture source cursor missing");
        Check(tx.ApplyWorkSourcePage(workSource, actor, cursor.Version, new([issue]), new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero), null) ==
            SchedulingStatus.Applied, "Renew the equivalent fixture projection");
        return true;
    });
    var refreshed = (await store.TransactAsync(tx => tx.ReadBacklog(workspace, actor, Guid.Empty, 10)))!.Value.Single();
    Check(projection.Revision != refreshed.Revision && refreshed.Issue?.ContentRevision == issue.ContentRevision,
        "Projection churn preserves exact issue content");
    var readback = await store.ReadEngineeringSourceAcquisitionAsync(workspace, actor, imported.Operation,
        (_, requested) => ResolveImported(requested), () => true, default);
    Check(readback?.Intent == imported && readback.Instruction is { Valid: true, Text: "Fixture instruction" } pinned &&
        pinned.ContentRevision == imported.TaskContentRevision,
        "The same content-bound intent and instruction remain authorized after re-projection");
    if (sourceAuthority)
    {
        var beforeDenial = await store.ReadAsync();
        var staleRequest = importedCommand with { Operation = Guid.NewGuid() };
        await SetFixtureSourceFreshness(new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero).AddMinutes(-1), enabled: true);
        Check(await store.CreateEngineeringRunIntentAsync(workspace, actor, staleRequest, ResolveImported, () => true, default) is
                { Status: SchedulingStatus.Deferred, Intent: null, BuildReason: BuildReasonCode.AuthorityRenewalPending } &&
            await store.CreateEngineeringRunIntentAsync(workspace, Guid.NewGuid(), staleRequest, ResolveImported, () => true, default) is
                { Status: SchedulingStatus.Denied, Intent: null, BuildReason: null },
            "Only the authorized owner receives a structured expiry refusal before admission");
        await SetFixtureSourceFreshness(new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero).AddMinutes(5), enabled: true);
        Check(await store.CreateEngineeringRunIntentAsync(workspace, actor,
                staleRequest with { ExpectedTaskRevision = new string('a', 64) }, ResolveImported, () => true, default) is
                { Status: SchedulingStatus.Conflict, Intent: null, BuildReason: BuildReasonCode.SourceChanged },
            "A changed expected content revision receives a distinct refusal");
        using var savedRefusal = new NpgsqlCommand("""
            SELECT count(*) FROM orchestration.engineering_run_intents WHERE operation_id=$1
            """, connection);
        savedRefusal.Parameters.AddWithValue(staleRequest.Operation);
        var afterDenial = await store.ReadAsync();
        Check((long?)await savedRefusal.ExecuteScalarAsync() == 0 &&
            afterDenial.Jobs.SequenceEqual(beforeDenial.Jobs) && afterDenial.Reservations.SequenceEqual(beforeDenial.Reservations),
            "Source intake refusals leave no durable intent, job or hold");
    }

    var stagePolicy = execution with
    {
        MaximumOutputTokensPerAttempt = 64,
        MaximumOutputTokensPerRun = 76,
        MaximumRunUsd = meteredBudget ? 0.5m : 0,
        MaximumDailyUsd = meteredBudget ? 0.8m : 0,
        Stages = execution.Stages.SetItem((int)BuildStage.Author - 1, stage with { ScheduleToStartSeconds = meteredBudget || verifyResult ? 60 : 2 })
    };
    var intactPolicy = (sourceAuthority || verifyResult ? importedProfile : policy) with { BuildPolicy = stagePolicy };
    EngineeringProfilePolicy? ResolveIntact(EngineeringProfileBinding requested) => requested == binding ? intactPolicy : null;
    var stageCommand = (sourceAuthority || verifyResult ? importedCommand : command) with { Operation = Guid.NewGuid() };
    var intact = (await store.CreateEngineeringRunIntentAsync(workspace, actor, stageCommand,
        ResolveIntact, () => true, default)).Intent ?? throw new Exception("Stage output intake");
    var sourceSeal = baseline with { Run = intact.Run };
    Check(await store.SealEngineeringSourceAsync(intact, sourceSeal, (_, requested) => ResolveIntact(requested),
        () => true, default) == sourceSeal, "Stage output source seal");
    var route = new RouteIdentity("fixture", "fixture-model");
    var qualified = new string('b', 64);
    var executionBinding = new EngineeringIntentExecution(intact, sourceSeal, route,
        verifyResult ? qualified : "fixture-route", verifyResult ? qualified : "fixture-grant", meteredBudget ? 0.5m : 0);
    var stamp = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero).AddSeconds(-2);
    var outputTokens = new ResourceKey(ResourceKind.OutputTokens);
    var concurrency = new ResourceKey(ResourceKind.ConcurrentExecutions);
    var usd = new ResourceKey(ResourceKind.MonetarySpend, "USD");
    var localSlot = new ResourceKey(ResourceKind.LocalComputeSlots);
    var verifierGraph = verifyResult ? new EngineeringStageGraph(1, false,
        [.. EngineeringStageGraph.Roles(false).Select(role => new EngineeringStageGrant(role, route.ProviderId, route.Model, ExecutionFunding.Subscription, 0, 16))])
        {
            QualifiedIntentGrant = qualified, QualifiedGrantExpiresAt = stamp.AddMinutes(4),
            ProviderManagedSubscriptionCompute = true, LocalVerificationWithoutInference = true,
            AdmittedInputs = new(512, 1_024, new(2_048, 8_192), [route.ProviderId])
        } : null;
    var work = new ScheduledWork(intact.Run, route.ProviderId, intact.Task.ToString("D"), intact.Project.ToString("D"),
        "fixture-parent", intact.TaskRevision, ExecutionFunding.Local,
        verifyResult ? [new(localSlot, 1)] : [new(outputTokens, 64), new(concurrency, 1)], stamp);
    await store.TransactAsync(tx =>
    {
        Check(tx.ChangeMemberCredit(workspace, actor, actor, new(Guid.NewGuid(), MemberCreditChange.EnrolPilot,
            meteredBudget ? 5 : 1, "Disposable Build acceptance")) == SchedulingStatus.Applied, "Synthetic member allowance");
        Check(tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, outputTokens, verifyResult ? 256 : 64)).Status == SchedulingStatus.Applied &&
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, concurrency, 1)).Status == SchedulingStatus.Applied &&
            tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, route.ProviderId, concurrency, 1)).Status == SchedulingStatus.Applied,
            "Synthetic Build capacity");
        if (verifyResult)
            Check(tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, route.ProviderId, outputTokens, 256)).Status == SchedulingStatus.Applied &&
                tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, localSlot, 1)).Status == SchedulingStatus.Applied,
                "Synthetic verifier and stage slot provisioning");
        if (meteredBudget)
            Check(tx.Configure(new(Guid.NewGuid(), CapacityScope.Global, null, usd, 5)).Status == SchedulingStatus.Applied &&
                tx.Configure(new(Guid.NewGuid(), CapacityScope.Provider, route.ProviderId, usd, 5)).Status == SchedulingStatus.Applied &&
                tx.Configure(CapacityDefinition.WorkspaceFunding(Guid.NewGuid(), workspace, usd, 5)).Status == SchedulingStatus.Applied,
                "Synthetic metered capacity across all scopes");
        return true;
    });
    var allowance = new MemberUsageQuote("fixture", stamp, stamp.AddMinutes(5), 0, true);
    var prerequisite = new StepInputRequirement("fixture", "Fixture source?", TimeSpan.FromMinutes(5),
        [new(ContextOrigin.Repository, "fixture-source")], ["fixture-version"]);
    ImmutableArray<StepInputEvidence> facts = [new(intact.DirectAuthority().Scope, prerequisite.Key, "fixture-version",
        new(ContextOrigin.Repository, "fixture-source", stamp, "fixture-version"))];
    var parentDefinition = new StepInputDefinition(1, "fixture-definition", "build", WorkflowMode.Build,
        verifyResult ? [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch, WorkflowBoundary.PreparePublication]
            : [WorkflowBoundary.Enqueue, WorkflowBoundary.Dispatch], [prerequisite]);
    var registrationType = typeof(SchedulingMutation).GetNestedType("RegisterEngineering", BindingFlags.NonPublic)!;
    SchedulingMutation Register(ScheduledWork value, StepInputDefinition definition) =>
        (SchedulingMutation)Activator.CreateInstance(registrationType, [value, workspace, intact.Task, actor, definition,
            facts, allowance with { MaximumUsd = value.Resources.FirstOrDefault(item => item.Resource == usd)?.Amount ?? 0 },
            new string('f', 64), null, value.Id == work.Id ? verifierGraph : null, null, null, null, (Func<bool>)(() => true)])!;
    var admission = (SchedulingMutation.RegisterEngineeringIntent)Activator.CreateInstance(
        typeof(SchedulingMutation.RegisterEngineeringIntent), BindingFlags.Instance | BindingFlags.NonPublic, null,
        [Register(work, parentDefinition), executionBinding, (Func<EngineeringProfileBinding, EngineeringProfilePolicy?>)ResolveIntact], null)!;
    var parentRegistration = await ((IEngineeringIntentScheduling)store).RegisterEngineeringIntentAsync(admission, default);
    Check(parentRegistration.Status == SchedulingStatus.Applied,
        $"Register the exact verified parent: {parentRegistration.Status}/{parentRegistration.Reason}/{parentRegistration.RefusedResource?.Kind}");
    var checkpoint = (await store.ReadEngineeringRunAsync(intact.Run, default)).Current ?? throw new Exception("Build checkpoint");
    var readyClock = await store.ReadBuildStageClockAsync(intact, default);
    Check(readyClock is { State: BuildRunState.SourceSealed, Stage: BuildStage.Author } &&
        readyClock.Value.Deadlines(stagePolicy, BuildStage.Author) is { } sourceWindow &&
        sourceWindow.FinishBy - readyClock.Value.ObservedAt == TimeSpan.FromSeconds(stage.StartToCloseSeconds),
        "The durable position yields the exact stage horizon");
    var promptDigest = new string('a', 64);
    var child = work with { Id = Guid.NewGuid(), WorkReference = $"v02-stage:{intact.Run:N}:{checkpoint.Id:N}:author:{promptDigest}" };
    if (sourceAuthority) child = child with { Funding = ExecutionFunding.Subscription };
    if (adoptResult) child = child with { Funding = ExecutionFunding.Subscription,
        Resources = [new(outputTokens, 16), new(concurrency, 1)] };
    var definition = parentDefinition with { Mode = WorkflowMode.Analyze, Step = "author",
        DefinitionRevision = adoptResult ? EngineeringStageGraph.QualifiedStageRevision(qualified, child.Id, "author")
            : parentDefinition.DefinitionRevision };
    if (verifyResult && !adoptResult)
    {
        var ledger = new DurableScheduling(store);
        var authorDispatch = await CompleteStage("author");
        var reviewerDispatch = await CompleteStage("review", authorDispatch);
        await SetFixtureSourceFreshness(stamp.AddMinutes(-1), enabled: true);
        Check(!await ((IEngineeringIntentScheduling)store).IsEngineeringIntentCurrentAsync(intact, executionBinding.Source, default) &&
            await ((IEngineeringIntentScheduling)store).IsAdmittedBuildCurrentAsync(intact, executionBinding.Source, default),
            "Expired source freshness blocks new dispatch authority while preserving the exact admitted verifier and draft");
        var acquire = new SchedulingMutation.Acquire(work.Id, "fixture-verifier", Guid.NewGuid(), TimeSpan.FromSeconds(30));
        typeof(SchedulingMutation.Acquire).GetProperty(nameof(SchedulingMutation.Acquire.EngineeringIntent))!.SetValue(acquire, executionBinding);
        var local = await store.ApplyAsync(acquire, default);
        var verifierJob = local is { Status: SchedulingStatus.Applied, Job: { } verifier } ? verifier
            : throw new Exception($"Synthetic verifier lease: {local.Status}/{local.Reason}");
        var artifact = "t04-candidate:" + new string('e', 64);
        Check((await store.ApplyAsync(new SchedulingMutation.CompleteIntentBuild(verifierJob, checkpoint.Id, artifact,
            authorDispatch, authorDispatch, null, true, executionBinding, () => true), default)).Status != SchedulingStatus.Applied &&
            (await store.ReadEngineeringRunAsync(work.Id, default)).AcceptedIntegratedCandidate is null,
            "Verification cannot accept the author dispatch as independent review");
        Check((await store.ApplyAsync(new SchedulingMutation.CompleteIntentBuild(verifierJob, checkpoint.Id, artifact,
            authorDispatch, reviewerDispatch, null, true, executionBinding, () => true), default)).Status == SchedulingStatus.Applied,
            "Validated local result commits");
        var restarted = new PostgreSqlOrchestrationPersistence(source);
        var snapshot = await restarted.ReadAsync();
        Check(await restarted.ReadBuildStageClockAsync(intact, default) is
            { State: BuildRunState.CandidateReady, Stage: BuildStage.CreateCommit } &&
            (await restarted.ReadEngineeringRunAsync(work.Id, default)).AcceptedIntegratedCandidate == artifact &&
            snapshot.Reservations.Where(row => row.JobId == work.Id).ToArray() is [{ Reserved: 1, Held: 0 }] &&
            snapshot.Accounts.Single(account => account.Definition.Resource == localSlot).Reserved == 0,
            "Reopened storage agrees on the durable position, verified candidate and local slot settlement");
        Console.WriteLine("PASS exact local verification, accepted result and durable candidate stage");
        var verifiedCheckpoint = (await restarted.ReadEngineeringRunAsync(intact.Run, default)).Current!;
        Check(verifiedCheckpoint.Inputs.StageGraph?.AdmittedInputs is { MaximumExcerptBytes: 512, MaximumResponseBytes: 1_024,
            EffectiveSubscriptionInputLimits: { MaximumWords: 2_048, MaximumSerializedBytes: 8_192 } } sealedInputs &&
            sealedInputs.Egress.SequenceEqual([route.ProviderId]), "Reopened verification retains the exact admitted inputs");
        var reviewedCommit = new DraftReviewManifest(workspace, intact.Task, intact.Run, actor, intact.TaskRevision,
            new("fixture", "7", "fixture/repository", "main", new('a', 40), new('b', 40)) { CandidateTree = new('c', 40) },
            new('d', 64), new('e', 64), verifiedCheckpoint.Inputs.EngineeringPolicyDigest!, artifact, ["fixture-check"]);
        IBuildCommitStore commits = restarted;
        Check(!await commits.RecordBuildCommitAsync(executionBinding, Guid.NewGuid(), reviewedCommit, default) &&
            !await commits.RecordBuildCommitAsync(executionBinding, verifiedCheckpoint.Id, reviewedCommit with { AcceptedEvidence = artifact + "a" }, default),
            "Commit preparation refuses a different checkpoint and artifact");
        Check(await commits.RecordBuildCommitAsync(executionBinding, verifiedCheckpoint.Id, reviewedCommit, default), "Record exact local commit materialization");
        var reopenedCommit = new PostgreSqlOrchestrationPersistence(source);
        Check(await reopenedCommit.ReadBuildStageClockAsync(intact, default) is { State: BuildRunState.AwaitingApproval, Stage: BuildStage.PushBranch } &&
            await reopenedCommit.RecordBuildCommitAsync(executionBinding, verifiedCheckpoint.Id, reviewedCommit, default) &&
            !await reopenedCommit.RecordBuildCommitAsync(executionBinding, verifiedCheckpoint.Id,
                reviewedCommit with { Git = reviewedCommit.Git with { CandidateTree = new('f', 40) } }, default) &&
            (await reopenedCommit.ReadAsync()).DraftIntents.All(row => row.Manifest.Run != intact.Run),
            "Commit materialization survives restart, pins the tree and confers no publication approval");
        Console.WriteLine("PASS durable exact Build commit identity and replay without publication approval");
        var exactSeal = reviewedCommit.Seal();
        var wrongManifest = reviewedCommit with { Git = reviewedCommit.Git with { CandidateTree = new('f', 40) } };
        Check((await reopenedCommit.ApplyAsync(new SchedulingMutation.ClaimDraft(intact.Run, exactSeal, () => true), default)).Status !=
                SchedulingStatus.Applied &&
            (await reopenedCommit.ApplyAsync(new SchedulingMutation.ApproveDraft(wrongManifest, wrongManifest.Seal(), () => true), default)).Status !=
                SchedulingStatus.Applied,
            "A local commit permits neither an immediate draft claim nor approval of a changed manifest");
        var approvedDraft = await reopenedCommit.ApplyAsync(new SchedulingMutation.ApproveDraft(reviewedCommit, exactSeal, () => true), default);
        Check(approvedDraft.Status == SchedulingStatus.Applied &&
            await reopenedCommit.ReadBuildStageClockAsync(intact, default) is { State: BuildRunState.Publishing, Stage: BuildStage.PushBranch },
            $"Explicit exact approval advances to the branch stage: {approvedDraft.Status}/{approvedDraft.Reason}");
        Check((await reopenedCommit.ApplyAsync(new SchedulingMutation.ClaimDraft(intact.Run, exactSeal, () => true)
            { Continuable = true }, default)).Status == SchedulingStatus.Applied &&
            (await reopenedCommit.ApplyAsync(new SchedulingMutation.AdvanceDraft(intact.Run, exactSeal,
                DraftContinuationStage.BranchReconciled, () => true), default)).Status == SchedulingStatus.Applied,
            "Only controlled exact branch reconciliation advances the draft position");
        var resumedDraft = new PostgreSqlOrchestrationPersistence(source);
        Check(await resumedDraft.ReadBuildStageClockAsync(intact, default) is { State: BuildRunState.Publishing, Stage: BuildStage.CreateDraft } &&
            (await resumedDraft.ApplyAsync(new SchedulingMutation.AdvanceDraft(intact.Run, exactSeal,
                DraftContinuationStage.DraftIntent, () => true), default)).Status == SchedulingStatus.Applied,
            "Restart recovers the branch result and allows the explicit draft fence");
        var remoteReceipt = new PublishedDraft(10, 2, "https://example.invalid/fixture/repository/pull/2", "draft");
        var recordReceipt = new SchedulingMutation.DraftReceipt(intact.Run, exactSeal, remoteReceipt) { IsReconciliation = true };
        Check((await resumedDraft.ApplyAsync(recordReceipt, default)).Status == SchedulingStatus.Applied &&
            (await resumedDraft.ApplyAsync(recordReceipt, default)).Status == SchedulingStatus.Applied &&
            await resumedDraft.ReadBuildStageClockAsync(intact, default) is { State: BuildRunState.Published, Stage: BuildStage.CreateDraft } &&
            (await resumedDraft.ReadDraftHistoryAsync(exactSeal, default)).Events.Count(row => row.Receipt == remoteReceipt) == 1,
            "Exact remote draft reconciliation records one receipt and advances the same run idempotently");
        Console.WriteLine("PASS exact approval and recovered branch through one reconciled draft receipt");
        await SetFixtureSourceFreshness(stamp.AddMinutes(-1), enabled: false);
        Check(!await ((IEngineeringIntentScheduling)store).IsAdmittedBuildCurrentAsync(intact, executionBinding.Source, default),
            "A genuine source withdrawal still invalidates the exact admitted source authority");
        Console.WriteLine("PASS stale source continuation through verification and publication with real withdrawal preserved");
        return;

        async Task<Guid> CompleteStage(string role, Guid? priorDispatch = null)
        {
            var stageWork = child with { Id = Guid.NewGuid(), Funding = ExecutionFunding.Subscription,
                WorkReference = $"v02-stage:{intact.Run:N}:{checkpoint.Id:N}:{role}:{promptDigest}",
                Resources = [new(outputTokens, 16), new(concurrency, 1)] };
            var stageDefinition = definition with
            {
                Step = role, DefinitionRevision = EngineeringStageGraph.QualifiedStageRevision(qualified, stageWork.Id, role)
            };
            Check((await store.ApplyAsync(Register(stageWork, stageDefinition), default)).Status == SchedulingStatus.Applied,
                "Qualified synthetic stage registration");
            var stageLease = (await ledger.AcquireAsync(stageWork.Id, "fixture-stage", Guid.NewGuid(), TimeSpan.FromSeconds(30))).Job!;
            var inputs = (await store.ReadEngineeringRunAsync(stageWork.Id, default)).Current!.Inputs;
            var send = Guid.NewGuid();
            var dispatchInputs = inputs with
            {
                ContextReceipt = new(1, sourceSeal.Digest, inputs.EngineeringPolicyDigest!, route.Model, route.ProviderId,
                    role, new(1024, 1024, 16, 0), [], promptDigest)
            };
            SchedulingMutation.GovernedDispatch BuildDispatch(Guid dispatch)
            {
                var effect = new SchedulingMutation.GovernedDispatch(stageLease, dispatch, dispatchInputs);
                typeof(SchedulingMutation.GovernedDispatch).GetProperty("Provider", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(effect, new ProviderDispatchBinding(workspace, actor, stageWork.Id, dispatch, stageLease.Lease!.Epoch,
                        route.ProviderId, route.Model, stageWork.Funding, qualified, null, stageWork.WorkVersion, "")
                        { PersonalProviderManagedSubscription = true });
                return effect;
            }
            if (priorDispatch is { } prior)
                Check((await store.ApplyAsync(BuildDispatch(prior), default)).Status != SchedulingStatus.Applied &&
                    (await store.ReadEngineeringRunAsync(stageWork.Id, default)).Job is { State: ScheduledState.Leased, DispatchId: null },
                    "A reviewer cannot claim the prior author's dispatch identity");
            Check((await store.ApplyAsync(BuildDispatch(send), default)).Status == SchedulingStatus.Applied &&
                (await ledger.SettleAsync(stageLease.Lease, new(Guid.NewGuid(), stageWork.Id, true,
                    [new(outputTokens, 8), new(new(ResourceKind.MemberAllowanceUsd), 0)], $"execution:{send:N}"))).Job is
                        { State: ScheduledState.Completed }, "Qualified synthetic stage settlement");
            var reviewStage = role == "review";
            if (reviewStage)
                Check(await store.RecordReviewAsync(new(workspace, intact.Task, intact.Run, send, new('c', 64), "accept", 0, 0, 0), default),
                    "The review has an independent disposition");
            Check(await store.AcceptBuildStageOutputAsync(executionBinding, checkpoint.Id,
                new(inputs.BuildAttempt!, stageWork.Id, send, new('d', 64)),
                reviewStage ? BuildRunEventKind.ReviewAccepted : BuildRunEventKind.StageSucceeded, () => true, default),
                "Exact synthetic stage acceptance");
            return send;
        }
    }
    if (meteredBudget)
    {
        var budgetLedger = new DurableScheduling(store);
        var priorAuthority = await store.ReadBacklogAuthorityAsync(workspace, refreshed.Id, actor, default)
            ?? throw new Exception("Independent fixture source authority");
        var earlier = work with { Id = Guid.NewGuid(), WorkReference = "prior-fixture-metered", Funding = ExecutionFunding.MeteredMonetary,
            TaskId = priorAuthority.Scope.Task, WorkVersion = priorAuthority.Scope.Revision, ProjectId = null,
            Resources = [new(outputTokens, 2), new(concurrency, 1), new(usd, 0.45m)] };
        var historicalInputs = new ScheduledStepInputs(definition, priorAuthority, earlier.Id.ToString("N"),
            [.. facts.Select(fact => fact with { Scope = priorAuthority.Scope })])
            { UsageQuote = allowance with { MaximumUsd = 0.45m }, EngineeringPolicyDigest = new('f', 64) };
        var earlierRegistration = await budgetLedger.EnqueueWorkspaceAsync(earlier, historicalInputs);
        Check(earlierRegistration.Status == SchedulingStatus.Applied,
            $"Independent metered fixture admission: {earlierRegistration.Status}/{earlierRegistration.Reason}");
        var (oldLease, _) = await CommitSyntheticMetered(earlier, "author", 2);
        var competing = earlier with { Id = Guid.NewGuid(), TaskId = Guid.NewGuid().ToString("D"),
            WorkReference = "independent-concurrency-fixture", Funding = ExecutionFunding.Local,
            Resources = [new(outputTokens, 1), new(concurrency, 1)] };
        Check(await store.RegisterTaskAsync(new TaskMetadata(competing.TaskId, null, stamp), default) ==
            PersistenceWriteResult.Applied &&
            (await store.TransactAsync(tx => tx.Enqueue(competing))).Status == SchedulingStatus.Applied,
            "A distinct task can queue with enough output budget while an earlier dispatch uses the only concurrency slot");
        Check(await budgetLedger.AcquireAsync(competing.Id, "fixture-competing-concurrency", Guid.NewGuid(), TimeSpan.FromSeconds(30)) is
            { Status: SchedulingStatus.Deferred, Reason: SchedulingReason.CapacityExhausted,
              RefusedResource.Kind: ResourceKind.ConcurrentExecutions, Job: { DispatchId: null, Lease: null } } &&
            (await store.ReadAsync()).Reservations.All(row => row.JobId != competing.Id),
            "Concurrent acquisition is limited separately from output and money, without creating a lease, reservation or send");
        Check((await budgetLedger.SettleAsync(oldLease, new(Guid.NewGuid(), earlier.Id, false, [], "metered-unknown-fixture"))).Job is
            { State: ScheduledState.ReconciliationRequired }, "An independent metered attempt keeps its original reservations");
        using (var date = new NpgsqlCommand("""
            UPDATE orchestration.scheduled_jobs SET dispatched_at=date_trunc('day',clock_timestamp(),'UTC')-interval '1 second'
            WHERE job_id=$1
            """, connection))
        {
            date.Parameters.AddWithValue(earlier.Id);
            Check(await date.ExecuteNonQueryAsync() == 1, "Move only the disposable fixture's dispatch clock across UTC midnight");
        }
        var meteredAuthor = child with { Funding = ExecutionFunding.MeteredMonetary,
            Resources = [new(outputTokens, 32), new(concurrency, 1), new(usd, 0.4m)] };
        Check((await store.ApplyAsync(Register(meteredAuthor, definition), default)).Status == SchedulingStatus.Applied,
            "Policy-bound metered author registration");
        Check(await budgetLedger.AcquireAsync(meteredAuthor.Id, "metered-author", Guid.NewGuid(), TimeSpan.FromSeconds(30)) is
            { Status: SchedulingStatus.Deferred, RefusedResource.Kind: ResourceKind.MonetarySpend, RefusalScope: CapacityScope.Daily } &&
            (await store.ReadAsync()).Reservations.Count(row => row.JobId == meteredAuthor.Id) == 0,
            "Metered exposure crosses UTC midnight and blocks admission without a partial lease");
        Check((await budgetLedger.ReconcileAsync(new(Guid.NewGuid(), earlier.Id, true,
            [new(outputTokens, 2), new(usd, 0.45m)], "metered-fixture-terminal"))).Job is { State: ScheduledState.Completed },
            "An exact earlier-day receipt settles the previous metered reservation once");
        var (authorLease, authorDispatch) = await CommitSyntheticMetered(meteredAuthor, "author", 32);
        Check((await budgetLedger.SettleAsync(authorLease, new(Guid.NewGuid(), meteredAuthor.Id, true,
            [new(outputTokens, 32), new(usd, 0.4m)], $"execution:{authorDispatch:N}"))).Job is { State: ScheduledState.Completed },
            "A prior-day confirmed charge remains in its own day and permits the new author");
        var authorAttempt = BuildStageAttempt.First(intact.Run, "author", promptDigest)!;
        Check(await store.AcceptBuildStageOutputAsync(executionBinding, checkpoint.Id,
            new(authorAttempt, meteredAuthor.Id, authorDispatch, new('a', 64)), BuildRunEventKind.StageSucceeded, () => true, default),
            "The synthetic settled author advances to independent review");
        var reviewWork = meteredAuthor with { Id = Guid.NewGuid(),
            WorkReference = $"v02-stage:{intact.Run:N}:{checkpoint.Id:N}:review:{promptDigest}",
            Resources = [new(outputTokens, 16), new(concurrency, 1), new(usd, 0.2m)] };
        Check((await store.ApplyAsync(Register(reviewWork, definition with { Step = "review" }), default)).Status == SchedulingStatus.Applied &&
            await budgetLedger.AcquireAsync(reviewWork.Id, "metered-review", Guid.NewGuid(), TimeSpan.FromSeconds(30)) is
                { Status: SchedulingStatus.Deferred, RefusedResource.Kind: ResourceKind.MonetarySpend, RefusalScope: CapacityScope.Task },
            "Confirmed per-run spend constrains the next stage independently of the workspace daily limit");
        Console.WriteLine("PASS exact metered run and UTC-day budgets preserve unresolved exposure");
        return;

        async Task<(LeaseIdentity Lease, Guid Dispatch)> CommitSyntheticMetered(ScheduledWork selected, string role, int tokens)
        {
            var acquired = await budgetLedger.AcquireAsync(selected.Id, $"metered-{role}", Guid.NewGuid(), TimeSpan.FromSeconds(30));
            var leasedJob = acquired.Job is { State: ScheduledState.Leased, Lease: { } selectedLease }
                ? acquired.Job : throw new Exception($"Synthetic metered lease unavailable: {acquired.Status}/{acquired.Reason}");
            var inputs = (await store.ReadEngineeringRunAsync(selected.Id, default)).Current!.Inputs;
            var request = Guid.NewGuid();
            var boundInputs = inputs with
            {
                ContextReceipt = new(1, sourceSeal.Digest, inputs.EngineeringPolicyDigest!, route.Model, route.ProviderId,
                    role, new(1024, 1024, tokens, 0), [], promptDigest)
            };
            Check((await budgetLedger.DispatchGovernedAsync(leasedJob, request, boundInputs)).Status == SchedulingStatus.Applied,
                "Synthetic committed metered dispatch");
            return (selectedLease, request);
        }
    }
    Check((await store.ApplyAsync(Register(child, definition), default)).Status == SchedulingStatus.Applied,
        "Durable generated author registration");
    if (!adoptResult)
        Check((await store.ApplyAsync(Register(child with { Id = Guid.NewGuid() }, definition), default)).Status ==
            SchedulingStatus.Conflict, "Distinct author job cannot claim the existing attempt");
    var expected = BuildStageAttempt.First(intact.Run, "author", promptDigest)!;
    var registered = (await store.ReadEngineeringRunAsync(child.Id, default)).Current!.Inputs;
    Check(registered.BuildAttempt == expected, "Durable exact stage-attempt readback");
    Check(await store.ReadBuildStageClockAsync(intact, default) is { State: BuildRunState.Authoring } started &&
        started.StageAvailableAt == readyClock!.Value.StageAvailableAt,
        "Registering work cannot renew the stage deadline");
    var scheduler = new DurableScheduling(store);
    var acquisition = await scheduler.AcquireAsync(child.Id, "fixture-worker", Guid.NewGuid(), TimeSpan.FromMinutes(2));
    var leased = acquisition is { Status: SchedulingStatus.Applied, Job: { State: ScheduledState.Leased } job }
        ? job : throw new Exception("Synthetic stage lease");
    var dispatch = Guid.NewGuid();
    var stageDispatch = new SchedulingMutation.GovernedDispatch(leased, dispatch, registered with
    {
        ContextReceipt = new(1, sourceSeal.Digest, registered.EngineeringPolicyDigest!, route.Model, route.ProviderId,
            "author", new(1024, 1024, adoptResult ? 16 : 64, 0), [], promptDigest),
        BuildAttempt = adoptResult ? registered.BuildAttempt : null
    });
    var credentialGeneration = Guid.NewGuid();
    if (sourceAuthority || adoptResult)
    {
        var bindingForDispatch = new ProviderDispatchBinding(workspace, actor, child.Id, dispatch, leased.Lease!.Epoch,
            route.ProviderId, route.Model, child.Funding, adoptResult ? qualified : "fixture-qualification", null,
            child.WorkVersion, "")
            { CredentialGeneration = adoptResult ? null : credentialGeneration,
                PersonalProviderManagedSubscription = true };
        typeof(SchedulingMutation.GovernedDispatch).GetProperty("Provider", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(stageDispatch, bindingForDispatch);
    }
    Check((await store.ApplyAsync(stageDispatch, default)).Status == SchedulingStatus.Applied,
        "Synthetic dispatch preserves the durable registration identity");
    var output = new BuildStageOutput(expected, child.Id, dispatch, new string('e', 64));
    Check(!await store.AcceptBuildStageOutputAsync(executionBinding, checkpoint.Id, output,
        BuildRunEventKind.StageSucceeded, () => true, default), "An unsettled dispatch cannot advance the run");
    await Task.Delay(TimeSpan.FromSeconds(2.1));
    if (!adoptResult)
        Check(await store.ReadBuildStageClockAsync(intact, default) is { } afterStart &&
            afterStart.Deadlines(stagePolicy, BuildStage.Author, leased.EnqueuedAt) is null &&
            await store.ReadDispatchAuthorityAsync(leased.Lease!, dispatch, default) is not null,
            "Passing the launch deadline cannot withdraw an admitted in-flight dispatch");
    async Task SetFixtureSourceFreshness(DateTimeOffset freshUntil, bool enabled)
    {
        using var update = new NpgsqlCommand("""
            UPDATE orchestration.work_sources SET payload=jsonb_set(jsonb_set(payload,'{Checkpoint,FreshUntil}',to_jsonb($1::timestamptz)),
                '{Enabled}',to_jsonb($2::boolean)) WHERE workspace_id=$3 AND connection_id=$4 AND container_id=$5
            """, connection);
        update.Parameters.AddWithValue(freshUntil);
        update.Parameters.AddWithValue(enabled);
        update.Parameters.AddWithValue(workSource.Workspace);
        update.Parameters.AddWithValue(workSource.Connection);
        update.Parameters.AddWithValue(workSource.Container);
        Check(await update.ExecuteNonQueryAsync() == 1, "Change only the disposable fixture source observation");
    }
    if (sourceAuthority)
    {
        using var saved = new NpgsqlCommand("""
            SELECT credential_generation FROM orchestration.scheduled_jobs
            WHERE job_id=$1 AND dispatch_id=$2 AND dispatched_at IS NOT NULL
            """, connection);
        saved.Parameters.AddWithValue(child.Id);
        saved.Parameters.AddWithValue(dispatch);
        Check(await saved.ExecuteScalarAsync() is Guid generation && generation == credentialGeneration,
            "The existing job row records the opaque credential generation and exact dispatch time");
        var maintenanceWorker = new PostgreSqlOrchestrationPersistence(source);
        var initialCustody = await maintenanceWorker.BindBuildRuntimeAsync(default);
        var installation = Guid.NewGuid();
        Check(initialCustody is { Enabled: false, Epoch: 0, ActiveLeases: > 0 } &&
            (await store.ChangeBuildMaintenanceAsync(installation, actor, Guid.NewGuid(), 0, true, () => true, default)) is
                { Status: SchedulingStatus.Deferred, Reason: BuildReasonCode.ResourceBusy },
            "Maintenance refuses to acquire custody while the original provider dispatch is active");
        await SetFixtureSourceFreshness(stamp.AddMinutes(-1), enabled: true);
        Check(await scheduler.MayInvokeTeamDispatchAsync(leased.Lease!, dispatch, TimeProvider.System, committedDispatch: true) &&
            !await scheduler.MayInvokeTeamDispatchAsync(leased.Lease!, dispatch, TimeProvider.System) &&
            await store.ReadImportedBuildSourceRefusalAsync(intact, default) == BuildReasonCode.AuthorityRenewalPending,
            "Expired source projection preserves invocation but denies fresh handoff under the same scheduler identity");
        var staleGraph = await store.ReadPresentationRowsAsync(workspace, intact.Task, actor, intact.Run,
            EngineeringPresentationKind.Graph, default);
        Check(staleGraph is { Binding.BuildVersion: > 0, Lifecycle: { State: "Authoring", Stage: "Author" },
                Attempts: [{ Stage: "Author", Attempt: 1, State: "Dispatching" }] } &&
            staleGraph.Attempts[0].Dispatch == dispatch &&
            await store.ReadPresentationRowsAsync(workspace, intact.Task, Guid.NewGuid(), intact.Run,
                EngineeringPresentationKind.Graph, default) is null,
            "The authenticated durable graph remains readable after source expiry and preserves the exact in-flight attempt");
        await SetFixtureSourceFreshness(stamp.AddMinutes(-1), enabled: false);
        Check(!await scheduler.MayInvokeTeamDispatchAsync(leased.Lease!, dispatch, TimeProvider.System, committedDispatch: true) &&
            await store.ReadImportedBuildSourceRefusalAsync(intact, default) is null,
            "Withdrawing the configured source revokes the original in-flight authorization");
        Check(await store.ReadPresentationRowsAsync(workspace, intact.Task, actor, intact.Run,
            EngineeringPresentationKind.Graph, default) is { Attempts: [{ State: "Dispatching" }] },
            "Source withdrawal fences execution while current project read permission retains progress visibility");
        await SetFixtureSourceFreshness(stamp.AddMinutes(5), enabled: true);
        async Task RevokeFixtureGeneration(Guid target)
        {
            using var revoke = new NpgsqlCommand("""
                INSERT INTO orchestration.engineering_revocations
                    (revocation_id,scope_kind,scope_id,reason,revoked_at,revoked_by)
                VALUES ($1,3,$2,3,clock_timestamp(),$3)
                """, connection);
            revoke.Parameters.AddWithValue(Guid.NewGuid());
            revoke.Parameters.AddWithValue(target.ToString("D"));
            revoke.Parameters.AddWithValue(actor);
            Check(await revoke.ExecuteNonQueryAsync() == 1, "Insert exact fixture credential revocation");
        }
        await RevokeFixtureGeneration(Guid.NewGuid());
        Check(await scheduler.MayInvokeTeamDispatchAsync(leased.Lease!, dispatch, TimeProvider.System, committedDispatch: true),
            "Revoking another credential does not affect the original attempt");
        await RevokeFixtureGeneration(credentialGeneration);
        Check(!await scheduler.MayInvokeTeamDispatchAsync(leased.Lease!, dispatch, TimeProvider.System, committedDispatch: true),
            "Genuine revocation applies to the exact credential selected for this dispatch");
        Check((await scheduler.SettleAsync(leased.Lease!, new(Guid.NewGuid(), child.Id, false, [], "fixture-uncertain"))).Job
            is { State: ScheduledState.ReconciliationRequired, DispatchId: var retained } && retained == dispatch,
            "Revocation preserves the original uncertain dispatch");
        var originalEvidence = await store.ReadEngineeringRunAsync(child.Id, default);
        var original = originalEvidence.Current?.ProviderDispatch
            ?? throw new Exception("Exact original dispatch binding");
        Check((await scheduler.ReconcileAsync(new(Guid.NewGuid(), child.Id, true, [new(outputTokens, 0)],
            $"build-not-sent:{dispatch:N}"))).Status == SchedulingStatus.Conflict,
            "An ordinary settlement cannot manufacture a sender non-send disposition");
        var nonSendReceipt = new AuthoritativeProviderOutcome(original, dispatch, ProviderTerminalOutcome.Failed, [])
            { SenderAttestedNotSent = true };
        var outcomeConstructor = typeof(SchedulingMutation.RecordProviderOutcome).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic, null, [typeof(AuthoritativeProviderOutcome)], null)!;
        var record = (SchedulingMutation.RecordProviderOutcome)outcomeConstructor.Invoke([nonSendReceipt]);
        var nonSendJournal = new FixtureSubscriptionOutcome(original) { Observed = nonSendReceipt };
        await using var nonSendRegistry = OutcomeRegistry(nonSendJournal);
        Check(await OperatorRecovery(nonSendRegistry).ResolveAsync(workspace, actor, child.Id, dispatch,
                originalEvidence.Job!.Version, () => true, default) is
                { Status: SchedulingStatus.Applied, State: ScheduledState.Completed } &&
            (await store.ApplyAsync(record, default)).Status == SchedulingStatus.AlreadyApplied,
            "Both operator and scheduler recognize the same exact sender non-send and only one disposition");
        using var outcome = new NpgsqlCommand("""
            SELECT j.outcome_class=1 AND j.dispatch_id=$2 AND j.terminal_confirmed AND NOT EXISTS(
                SELECT FROM accounting.resource_reservations r WHERE r.job_id=j.job_id
                    AND (r.held_amount<>0 OR r.actual_amount IS DISTINCT FROM 0))
            FROM orchestration.scheduled_jobs j WHERE j.job_id=$1
            """, connection);
        outcome.Parameters.AddWithValue(child.Id);
        outcome.Parameters.AddWithValue(dispatch);
        Check(await outcome.ExecuteScalarAsync() is true &&
            (await store.ReadEngineeringRunAsync(child.Id, default)) is { HasExactReceipt: false, LastTerminalReference: var reference } &&
            reference == $"build-not-sent:{dispatch:N}", "Durable non-send accounting cannot stand in for an accepted result");

        var stopped = (await store.ReadEngineeringRunAsync(child.Id, default)).Job!;
        var freshChild = child with { Id = Guid.NewGuid() };
        var allowed = new BuildStageRecovery(Guid.NewGuid(), actor, child.Id, dispatch, stopped.Version,
            freshChild.Id, 2, new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero).AddSeconds(35));
        async Task<SchedulingResult> RegisterFromProof(ScheduledWork next, BuildStageRecovery recovery)
        {
            var registration = Register(next, definition);
            registrationType.GetProperty("BuildRecovery", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(registration, recovery);
            return await store.ApplyAsync(registration, default);
        }
        Check((await RegisterFromProof(freshChild, allowed with { PredecessorVersion = stopped.Version - 1 })).Status ==
            SchedulingStatus.Denied, "Pre-disposition approval cannot authorize a new attempt against a changed predecessor");
        Check((await RegisterFromProof(freshChild, allowed)).Status == SchedulingStatus.Applied &&
            (await store.ReadPriorStageAsync(child.WorkReference[..^promptDigest.Length], default))?.Job == freshChild.Id,
            "The explicit successor is current after a proven non-send without accepting the earlier attempt");
        var competitor = freshChild with { Id = Guid.NewGuid() };
        Check((await RegisterFromProof(competitor, allowed with { SuccessorJob = competitor.Id, Approval = Guid.NewGuid() })).Status ==
            SchedulingStatus.Denied, "A distinct competitor cannot reuse the prior proof");
        var acquiredSuccessor = await scheduler.AcquireAsync(freshChild.Id, "fixture-successor", Guid.NewGuid(), TimeSpan.FromSeconds(30));
        Check(acquiredSuccessor.Job is { State: ScheduledState.Leased, DispatchId: null },
            $"The exact successor acquires new capacity: {acquiredSuccessor.Status} / {acquiredSuccessor.Reason}");
        var nextJob = acquiredSuccessor.Job!;
        var nextInputs = (await store.ReadEngineeringRunAsync(freshChild.Id, default)).Current!.Inputs with
            { ContextReceipt = stageDispatch.Inputs.ContextReceipt };
        var nextDispatch = Guid.NewGuid();
        var sending = new SchedulingMutation.GovernedDispatch(nextJob, nextDispatch, nextInputs);
        var nextBinding = original with
        {
            Job = freshChild.Id, Dispatch = nextDispatch, LeaseEpoch = nextJob.Lease!.Epoch,
            CredentialGeneration = Guid.NewGuid(), ReservationDigest = ""
        };
        typeof(SchedulingMutation.GovernedDispatch).GetProperty("Provider", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(sending, nextBinding);
        typeof(SchedulingMutation.GovernedDispatch).GetProperty("RetainsEngineeringOutput", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(sending, true);
        Check((await store.ApplyAsync(sending, default)).Status == SchedulingStatus.Applied,
            "The successor reaches only the synthetic committed-dispatch boundary");
        var operation = Guid.NewGuid();
        Check((await store.RevokeBuildRunAsync(workspace, intact.Task, intact.Run, Guid.NewGuid(), operation, () => true, default)).Status ==
            SchedulingStatus.NotFound && await store.ReadDispatchAuthorityAsync(nextJob.Lease!, nextDispatch, default) is not null,
            "An unauthorized principal cannot revoke a committed dispatch");
        Check((await store.RevokeBuildRunAsync(workspace, intact.Task, intact.Run, actor, operation, () => true, default)).Status ==
            SchedulingStatus.Applied &&
            (await store.RevokeBuildRunAsync(workspace, intact.Task, intact.Run, actor, operation, () => true, default)).Status ==
                SchedulingStatus.AlreadyApplied &&
            await store.ReadDispatchAuthorityAsync(nextJob.Lease!, nextDispatch, default) is null &&
            await store.ReadBuildStageClockAsync(intact, default) is { Revoked: true, State: BuildRunState.Blocked },
            "An exact administrator revocation atomically closes handoff and persists across replay");
        var afterRevocation = await store.ReadAsync();
        Check(afterRevocation.Jobs.Single(entry => entry.Work.Id == freshChild.Id) is
            { State: ScheduledState.ReconciliationRequired, TerminalConfirmed: false, DispatchId: var retainedDispatch } &&
            retainedDispatch == nextDispatch, "Revocation preserves the successor's exact unresolved dispatch");
        Check(afterRevocation.Reservations.Any(row => row.JobId == freshChild.Id &&
            row.Actual is null && row.AssumedCeilingExposure == 64), "Revocation preserves unknown usage and the full assumed exposure");
        Check(await store.ReadPersonalCapacityAsync(actor, actor, default) is null,
            "A personal capacity read requires its own bootstrapped workspace");
        using (var personalWorkspace = new NpgsqlCommand("""
            INSERT INTO orchestration.personal_workspace VALUES(true,$1,$2,1,$3,$4,'Disposable Build workspace')
            """, connection))
        {
            personalWorkspace.Parameters.AddWithValue(workspace);
            personalWorkspace.Parameters.AddWithValue(actor);
            personalWorkspace.Parameters.AddWithValue(Guid.NewGuid());
            personalWorkspace.Parameters.AddWithValue(Guid.NewGuid());
            Check(await personalWorkspace.ExecuteNonQueryAsync() == 1, "Seed the fixture's already-provisioned personal workspace");
        }
        var personalGlobal = afterRevocation.Accounts.Single(row => row.Definition.Scope == CapacityScope.Global &&
            row.Definition.Resource == outputTokens).Definition.Id;
        var capacityReader = new PostgreSqlOrchestrationPersistence(source)
        {
            ReadPersonalOutputPolicy = () => new(1, actor, workspace, route.ProviderId, personalGlobal, Guid.NewGuid(), 64, 128)
        };
        var capacityPage = await capacityReader.ReadPersonalCapacityAsync(actor, actor, default);
        Check(await capacityReader.ReadPersonalCapacityAsync(actor, Guid.NewGuid(), default) is null &&
            capacityPage is { ConfiguredOutputOverlay: { OriginalOutputTokens: 64, ConfiguredOutputTokens: 128 } } &&
            capacityPage.Accounts.Single(row => row.Scope == "Global" && row.Resource == "OutputTokens") is
                { Capacity: 64, ConfirmedConsumed: 0, AssumedCeilingExposure: 64, Reserved: 0, EffectiveCommitted: 64,
                    UnknownActualUsageCount: 1 },
            "Owner capacity distinguishes confirmed usage, conservative exposure, effective commitment and the overlay");
        var historical = afterRevocation.Jobs.Single(entry => entry.Work.Id == child.Id);
        Check((historical with { Work = historical.Work with { Resources = stopped.Work.Resources } }) == stopped &&
            historical.Work.Resources.SequenceEqual(stopped.Work.Resources),
            "Revocation preserves the original proven non-send attempt");
        Check((await store.ChangeBuildMaintenanceAsync(installation, actor, Guid.NewGuid(), 0, true, () => false, default)).Status ==
            SchedulingStatus.Denied, "Withdrawn owner authority cannot change maintenance custody");
        Check((await store.ChangeBuildMaintenanceAsync(installation, actor, Guid.NewGuid(), 0, true, () => true, default)) is
            { Status: SchedulingStatus.Applied, State: { Enabled: true, Epoch: 1, ActiveLeases: 0, UnresolvedDispatches: > 0 } },
            "Maintenance drains active leases but does not require clearing unresolved historical dispatches");
        var liveDuringMaintenance = await store.ApplyAsync(new SchedulingMutation.Acquire(Guid.NewGuid(), "fixture-maintenance", Guid.NewGuid(),
            TimeSpan.FromSeconds(15)), default);
        var staleDuringMaintenance = await maintenanceWorker.ApplyAsync(new SchedulingMutation.Acquire(Guid.NewGuid(), "fixture-stale", Guid.NewGuid(),
            TimeSpan.FromSeconds(15)), default);
        Check(liveDuringMaintenance.BuildReason == BuildReasonCode.CustodyMaintenance &&
            staleDuringMaintenance.BuildReason == BuildReasonCode.CustodyLost &&
            (await store.ReadAsync()).Reservations.SequenceEqual(afterRevocation.Reservations),
            "Maintenance and stale runtime epochs refuse acquisition without altering historical accounting");
        Check((await store.ChangeBuildMaintenanceAsync(installation, actor, Guid.NewGuid(), 0, false, () => true, default)).Status ==
            SchedulingStatus.Conflict && (await store.ChangeBuildMaintenanceAsync(installation, actor, Guid.NewGuid(), 1, false, () => true, default)) is
            { Status: SchedulingStatus.Applied, State: { Enabled: false, Epoch: 2, UnresolvedDispatches: > 0 } } &&
            (await maintenanceWorker.ApplyAsync(new SchedulingMutation.Acquire(Guid.NewGuid(), "fixture-stale", Guid.NewGuid(),
                TimeSpan.FromSeconds(15)), default)).BuildReason == BuildReasonCode.CustodyLost,
            "Exact maintenance exit leaves the old worker fenced and preserves uncertainty");
        var retainedBinding = (await store.ReadEngineeringRunAsync(freshChild.Id, default)).Current?.ProviderDispatch
            ?? throw new Exception("Exact unsettled successor binding");
        var unsettled = afterRevocation.Jobs.Single(row => row.Work.Id == freshChild.Id);
        var verifiedJournal = new FixtureSubscriptionOutcome(retainedBinding);
        await using var registry = OutcomeRegistry(verifiedJournal);
        var operatorRecovery = OperatorRecovery(registry);
        Task<ReceiptResolution> ResolveSenderOutcome(Guid who, Guid selectedDispatch, long version) =>
            operatorRecovery.ResolveAsync(workspace, who, freshChild.Id, selectedDispatch, version, () => true, default);
        Check((await ResolveSenderOutcome(Guid.NewGuid(), nextDispatch, unsettled.Version)).Status == SchedulingStatus.NotFound &&
            (await ResolveSenderOutcome(actor, dispatch, unsettled.Version)).Status == SchedulingStatus.Conflict &&
            (await ResolveSenderOutcome(actor, nextDispatch, unsettled.Version - 1)).Status == SchedulingStatus.Conflict &&
            verifiedJournal.Reads == 0, "Unauthorised or mismatched recovery never reads the sender");
        Check((await ResolveSenderOutcome(actor, nextDispatch, unsettled.Version)).Status == SchedulingStatus.Conflict &&
            verifiedJournal.Reads == 1 && (await store.ReadAsync()).Reservations.SequenceEqual(afterRevocation.Reservations),
            "Missing authenticated outcome preserves all historical accounting");
        verifiedJournal.Observed = new(retainedBinding, nextDispatch, ProviderTerminalOutcome.Succeeded,
            [new(new(ResourceKind.Attempts), 1), new(new(ResourceKind.InputTokens), 17), new(outputTokens, 31),
                new(new(ResourceKind.TotalTokens), 48)])
            { RetainedEngineeringOutputVerified = true };
        var settledByOperator = await ResolveSenderOutcome(actor, nextDispatch, unsettled.Version);
        Check(settledByOperator is { Status: SchedulingStatus.Applied, State: ScheduledState.Completed },
            $"Exact authenticated sender recovery survives qualification rotation: {settledByOperator.Status}/{settledByOperator.State}");
        var replayedByOperator = await ResolveSenderOutcome(actor, nextDispatch, unsettled.Version);
        Check(replayedByOperator.Status == SchedulingStatus.AlreadyApplied && verifiedJournal.Reads == 2,
            $"Exact authenticated receipt replay does not reread the sender: {replayedByOperator.Status}/{verifiedJournal.Reads}");
        Check((await store.ReadEngineeringRunAsync(freshChild.Id, default)) is { HasExactReceipt: true } observed &&
            observed.LastTerminalReference == $"execution:{nextDispatch:N}", "Receipt recovery preserves exact engineering output authority");
        Check((await capacityReader.ReadPersonalCapacityAsync(actor, actor, default))!.Accounts
            .Single(row => row.Scope == "Global" && row.Resource == "OutputTokens") is
                { ConfirmedConsumed: 31, AssumedCeilingExposure: 0, EffectiveCommitted: 31, UnknownActualUsageCount: 0 },
            "The read-only capacity view switches from an assumed ceiling to exact reported consumption");
        var ledgerBeforeChange = await store.ReadAsync();
        await store.TransactAsync(tx =>
        {
            var cursor = tx.ReadWorkSource(workSource, actor) ?? throw new Exception("Fixture source cursor missing");
            var changed = issue with { Title = "Changed after the original seal", Revision = "fixture-next-revision",
                UpdatedAt = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero), ContentRevision = new string('a', 64) };
            Check(tx.ApplyWorkSourcePage(workSource, actor, cursor.Version, new([changed]), new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero), null) ==
                SchedulingStatus.Applied, "Observe changed content under the same authorized source and issue");
            return true;
        });
        var ledgerAfterChange = await store.ReadAsync();
        using var originalSeal = new NpgsqlCommand("""
            SELECT count(*) FROM orchestration.engineering_source_baselines
            WHERE workspace_id=$1 AND run_id=$2 AND repository_id=$3 AND source_policy=$4 AND artifact_digest=$5
            """, connection);
        originalSeal.Parameters.AddWithValue(sourceSeal.Workspace);
        originalSeal.Parameters.AddWithValue(sourceSeal.Run);
        originalSeal.Parameters.AddWithValue(sourceSeal.Repository);
        originalSeal.Parameters.AddWithValue(sourceSeal.SourcePolicy);
        originalSeal.Parameters.AddWithValue(sourceSeal.Digest);
        Check(await store.ReadImportedBuildSourceRefusalAsync(intact, default) == BuildReasonCode.SourceChanged,
            "Changed source content exposes a structured refusal");
        var beforeSettlements = ledgerBeforeChange.Settlements.OrderBy(s => s.Evidence.Id);
        var afterSettlements = ledgerAfterChange.Settlements.OrderBy(s => s.Evidence.Id);
        Check((long?)await originalSeal.ExecuteScalarAsync() == 1 &&
            ledgerAfterChange.Reservations.SequenceEqual(ledgerBeforeChange.Reservations) &&
            ledgerBeforeChange.Settlements.Length == ledgerAfterChange.Settlements.Length &&
            beforeSettlements.Zip(afterSettlements).All(pair =>
                pair.First with { Evidence = pair.First.Evidence with { Observations = pair.Second.Evidence.Observations } } ==
                    pair.Second && pair.First.Evidence.Observations.SequenceEqual(pair.Second.Evidence.Observations)),
            "Changed source content preserves the original seal and accounting");
        Console.WriteLine("PASS scoped operator recovery from the authenticated subscription journal");
        Console.WriteLine("PASS durable maintenance epoch excludes fresh effects and retains unresolved operations and accounting");
        Console.WriteLine("PASS source expiry, strict launch, genuine source and credential revocation, and preserved uncertain dispatch");
        return;

        ProviderRegistry OutcomeRegistry(FixtureSubscriptionOutcome journal)
        {
            var providers = new ProviderRegistry();
            providers.Register(new(route.ProviderId, ImmutableDictionary<ExecutionMode, CapabilitySupport>.Empty,
                CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown, CapabilitySupport.Unknown,
                CapabilitySupport.Unknown, ImmutableDictionary<ExecutionSandbox, CapabilitySupport>.Empty,
                ImmutableDictionary<ToolIsolationGuarantee, CapabilitySupport>.Empty) { Funding = ExecutionFunding.Subscription },
                false, _ => throw new Exception("Receipt recovery must not invoke inference."),
                monetaryEvidence: null, outcomeAuthority: journal);
            return providers;
        }

        WorkspaceReconciliation OperatorRecovery(ProviderRegistry providers) => new(store,
            (_, _) => throw new Exception("A coordinator receipt cannot stand in for a sender observation."), TimeProvider.System)
            { Providers = providers };
    }
    if (adoptResult)
    {
        Check((await scheduler.SettleAsync(leased.Lease!, new(Guid.NewGuid(), child.Id, true,
            [new(outputTokens, 8), new(new(ResourceKind.MemberAllowanceUsd), 0)],
            $"execution:{dispatch:N}"))).Job is { State: ScheduledState.Completed },
            "Original author settles exactly once");
        Check(await store.AcceptBuildStageOutputAsync(executionBinding, checkpoint.Id, output,
            BuildRunEventKind.StageSucceeded, () => true, default),
            "Original completed author advances to independent review");
        if (carryResult)
        {
            await CarriedAuthorScenario();
            return;
        }
        var historicReview = child with { Id = Guid.NewGuid(),
            WorkReference = $"v02-stage:{intact.Run:N}:{checkpoint.Id:N}:review:{promptDigest}",
            Resources = [new(outputTokens, 16), new(concurrency, 1)] };
        var historicReviewDefinition = definition with { Step = "review",
            DefinitionRevision = EngineeringStageGraph.QualifiedStageRevision(qualified, historicReview.Id, "review") };
        Check((await store.ApplyAsync(Register(historicReview, historicReviewDefinition), default)).Status == SchedulingStatus.Applied,
            "Original independent review registers once");
        var reviewer = await scheduler.AcquireAsync(historicReview.Id, "fixture-reviewer", Guid.NewGuid(), TimeSpan.FromMinutes(2));
        Check(reviewer is { Status: SchedulingStatus.Applied, Job: { State: ScheduledState.Leased } },
            "Original independent reviewer has capacity");
        var reviewInputs = (await store.ReadEngineeringRunAsync(historicReview.Id, default)).Current!.Inputs;
        var historicReviewDispatch = Guid.NewGuid();
        var reviewSend = new SchedulingMutation.GovernedDispatch(reviewer.Job!, historicReviewDispatch, reviewInputs with
        {
            ContextReceipt = new(1, sourceSeal.Digest, reviewInputs.EngineeringPolicyDigest!, route.Model,
                route.ProviderId, "review", new(1024, 1024, 16, 0), [], promptDigest)
        });
        typeof(SchedulingMutation.GovernedDispatch).GetProperty("Provider", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(reviewSend, new ProviderDispatchBinding(workspace, actor, historicReview.Id, historicReviewDispatch,
                reviewer.Job!.Lease!.Epoch, route.ProviderId, route.Model, historicReview.Funding, qualified, null,
                historicReview.WorkVersion, "") { PersonalProviderManagedSubscription = true });
        Check((await store.ApplyAsync(reviewSend, default)).Status == SchedulingStatus.Applied,
            "Original independent review dispatches once");
        Check((await scheduler.SettleAsync(reviewer.Job!.Lease!, new(Guid.NewGuid(), historicReview.Id, false, [],
            "fixture-uncertain-review"))).Job is { State: ScheduledState.ReconciliationRequired },
            "Original review remains uncertain with accounting exposure");
        // This fixture constructs the pre-52 lifecycle projection after the legacy dispatches.
        // Production adoption never edits that predecessor or any reservation.
        using (var legacy = new NpgsqlCommand("""
            UPDATE orchestration.engineering_runs
            SET state=14,stage=3,blocked_reason=NULL,resume_to=NULL,policy_digest=NULL,version=version+1
            WHERE run_id=$1
            """, connection))
        {
            legacy.Parameters.AddWithValue(intact.Run);
            Check(await legacy.ExecuteNonQueryAsync() == 1, "Disposable historical lifecycle projection");
        }
        var beforeAdoption = await store.ReadAsync();
        var retainedReview = (await store.ReadEngineeringRunAsync(historicReview.Id, default)).Job!;
        // Only the new typed successor gets a short review window. The predecessor
        // and its uncertain dispatch keep their original immutable policy.
        stagePolicy = stagePolicy with { Stages = stagePolicy.Stages.SetItem(
            (int)BuildStage.Review - 1, new(1, 1, 2, 1, 2)) };
        intactPolicy = intactPolicy with { BuildPolicy = stagePolicy };
        var newProfile = (await store.SaveEngineeringCodeProfileAsync(workspace, project.Id, actor, null,
            Guid.NewGuid(), 0, "Adoption successor fixture", binding, false, () => true, default)).Profile
            ?? throw new Exception("Independent successor profile fixture");
        var successorCommand = stageCommand with { Operation = Guid.NewGuid(), Profile = newProfile.Id,
            ProfileRevision = newProfile.Revision, Supersedes = intact.Run };
        var successor = (await store.CreateEngineeringRunIntentAsync(workspace, actor, successorCommand,
            ResolveIntact, () => true, default)).Intent ?? throw new Exception("Typed successor intent");
        // Run and capture time are part of the immutable artifact hash even when
        // authenticated source content is identical.
        var successorSource = sourceSeal with { Run = successor.Run, Digest = new string('a', 64) };
        Check(await store.SealEngineeringSourceAsync(successor, successorSource, (_, requested) => ResolveIntact(requested),
            () => true, default) == successorSource, "Successor seals the exact historical source");
        var successorBinding = executionBinding with { Intent = successor, Source = successorSource };
        var successorWork = work with { Id = successor.Run };
        var successorRegistration = (SchedulingMutation)Activator.CreateInstance(registrationType,
            [successorWork, workspace, successor.Task, actor, parentDefinition, facts, allowance,
             new string('f', 64), null, verifierGraph, null, null, null, (Func<bool>)(() => true)])!;
        var successorAdmission = (SchedulingMutation.RegisterEngineeringIntent)Activator.CreateInstance(
            typeof(SchedulingMutation.RegisterEngineeringIntent), BindingFlags.Instance | BindingFlags.NonPublic,
            null, [successorRegistration, successorBinding,
                   (Func<EngineeringProfileBinding, EngineeringProfilePolicy?>)ResolveIntact], null)!;
        Check((await ((IEngineeringIntentScheduling)store).RegisterEngineeringIntentAsync(successorAdmission, default)).Status ==
            SchedulingStatus.Applied, "One typed successor becomes the task head");
        var successorCheckpoint = (await store.ReadEngineeringRunAsync(successor.Run, default)).Current!;
        Check(successor.TaskRevision == intact.TaskRevision &&
            successorCheckpoint.Inputs.Authority.Scope == checkpoint.Inputs.Authority.Scope &&
            successorCheckpoint.Inputs.EngineeringIntent?.Intent.Run == successor.Run,
            "Successor keeps the imported task and authority scope");
        var adoption = new LegacyBuildAuthorAdoption(successor.Run, intact.Run, child.Id, dispatch, historicReview.Id,
            historicReviewDispatch, successorSource.Digest, new string('d', 64));
        var adoptionStore = (ILegacyBuildAuthorAdoptionStore)store;
        Check(!await adoptionStore.AdoptLegacyBuildAuthorAsync(successorBinding, successorCheckpoint.Id,
            adoption with { SourceDigest = new string('e', 64) }, sourceSeal.Digest, () => true, default) &&
            !await adoptionStore.AdoptLegacyBuildAuthorAsync(successorBinding, successorCheckpoint.Id,
                adoption, new string('e', 64), () => true, default),
            "Changed predecessor or successor source identities cannot import the author");
        Check(await adoptionStore.AdoptLegacyBuildAuthorAsync(successorBinding, successorCheckpoint.Id,
            adoption, sourceSeal.Digest, () => true, default) &&
            await adoptionStore.AdoptLegacyBuildAuthorAsync(successorBinding, successorCheckpoint.Id,
                adoption, sourceSeal.Digest, () => true, default) &&
            !await adoptionStore.AdoptLegacyBuildAuthorAsync(successorBinding, successorCheckpoint.Id,
                adoption with { OutputDigest = new string('c', 64) }, sourceSeal.Digest, () => true, default),
            "Exact adoption is durable, idempotent and rejects a conflicting artifact");
        Check(!await adoptionStore.AdoptLegacyBuildAuthorAsync(successorBinding, successorCheckpoint.Id,
            adoption, new string('e', 64), () => true, default),
            "Adoption replay must still verify the predecessor's separate artifact hash");
        var reopenedAdoption = new PostgreSqlOrchestrationPersistence(source);
        var afterAdoption = await reopenedAdoption.ReadAsync();
        var originalAfter = (await reopenedAdoption.ReadEngineeringRunAsync(historicReview.Id, default)).Job;
        Check(await reopenedAdoption.ReadLegacyBuildAuthorAdoptionAsync(successor.Run, default) == adoption,
            "Exact adoption receipt survives reopen");
        Check(afterAdoption.AdoptedBuildAuthors.GetValueOrDefault(successor.Run) == adoption,
            "Scheduler snapshot retains the imported author prerequisite");
        Check(await reopenedAdoption.ReadBuildStageClockAsync(successor, default) is
                { State: BuildRunState.Reviewing, Stage: BuildStage.Review },
            "Adopted successor starts at independent review");
        Check(originalAfter is { State: ScheduledState.ReconciliationRequired, TerminalConfirmed: false } &&
            originalAfter.DispatchId == retainedReview.DispatchId && originalAfter.Version == retainedReview.Version &&
            originalAfter.Lease == retainedReview.Lease && originalAfter.Work.Id == retainedReview.Work.Id,
            "Original uncertain review identity is unchanged");
        Check(beforeAdoption.Reservations.SequenceEqual(afterAdoption.Reservations),
            "Original capacity reservations are unchanged");
        var settledBefore = beforeAdoption.Settlements.OrderBy(row => row.Evidence.Id).ToArray();
        var settledAfter = afterAdoption.Settlements.OrderBy(row => row.Evidence.Id).ToArray();
        Check(settledBefore.Length == settledAfter.Length && settledBefore.Zip(settledAfter).All(pair =>
            pair.First with { Evidence = pair.First.Evidence with
                { Observations = pair.Second.Evidence.Observations } } == pair.Second &&
            pair.First.Evidence.Observations.SequenceEqual(pair.Second.Evidence.Observations)),
            "Original settlement evidence is unchanged");
        // Exercise the real database clock with an expired, undispatched stage.
        await Task.Delay(2400);
        var elapsedReviewClock = await reopenedAdoption.ReadBuildStageClockAsync(successor, default);
        Check(elapsedReviewClock is { State: BuildRunState.Reviewing, Stage: BuildStage.Review } &&
            elapsedReviewClock.Value.Deadlines(stagePolicy, BuildStage.Review) is null,
            "Admitted review has no dispatchable deadline before recovery");
        Check(await reopenedAdoption.RecordBuildRunFaultAsync(successor,
                BuildReasonCode.ExecutionDeadlineExceeded, default) &&
            await reopenedAdoption.ReadBuildStageClockAsync(successor, default) is
                { State: BuildRunState.Blocked, Stage: BuildStage.Review },
            "The expired review is blocked without creating a child attempt");
        var renewalStore = (IAdmittedBuildReviewRenewalStore)reopenedAdoption;
        var renewedGraph = verifierGraph! with { QualifiedGrantExpiresAt = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero).AddMinutes(8) };
        var renewedBinding = successorBinding with { RouteVersion = new string('c', 64) };
        Check(!await renewalStore.RenewAdmittedReviewAsync(successorBinding,
                renewedBinding with { GrantRevision = new string('f', 64) }, successorCheckpoint.Id,
                renewedGraph, new string('e', 64), actor, Guid.NewGuid(), () => true, default) &&
            !await renewalStore.RenewAdmittedReviewAsync(successorBinding, renewedBinding,
                successorCheckpoint.Id, renewedGraph with { Grants = [] }, new string('e', 64),
                actor, Guid.NewGuid(), () => true, default),
            "Renewal cannot change the admitted grant identity or stage scope");
        Check(!await renewalStore.RenewAdmittedReviewAsync(successorBinding, renewedBinding, successorCheckpoint.Id,
                renewedGraph, new string('e', 64), actor, Guid.NewGuid(), () => false, default),
            "Withdrawn operator identity cannot renew the review");
        var renewalOperation = Guid.NewGuid();
        Check(await renewalStore.RenewAdmittedReviewAsync(successorBinding, renewedBinding, successorCheckpoint.Id,
                renewedGraph, new string('e', 64), actor, renewalOperation, () => true, default),
            "Exact admitted review renewal advances its durable parent checkpoint");
        successorCheckpoint = (await reopenedAdoption.ReadEngineeringRunAsync(successor.Run, default)).Current!;
        var renewedReviewClock = await reopenedAdoption.ReadBuildStageClockAsync(successor, default);
        Check(successorCheckpoint.Kind == ClarificationEventKind.AuthorityRenewed &&
            successorCheckpoint.Inputs.EngineeringIntent == renewedBinding &&
            successorCheckpoint.Inputs.StageGraph is { } recordedRenewal &&
            recordedRenewal.QualifiedIntentGrant == renewedGraph.QualifiedIntentGrant &&
            recordedRenewal.QualifiedGrantExpiresAt == renewedGraph.QualifiedGrantExpiresAt &&
            recordedRenewal.Grants.SequenceEqual(renewedGraph.Grants) &&
            renewedReviewClock is { State: BuildRunState.Reviewing, Stage: BuildStage.Review } &&
            renewedReviewClock.Value.Deadlines(stagePolicy, BuildStage.Review) is not null &&
            await renewalStore.RenewAdmittedReviewAsync(successorBinding, renewedBinding, successorCheckpoint.Id,
                renewedGraph, new string('e', 64), actor, renewalOperation, () => true, default) &&
            !await renewalStore.RenewAdmittedReviewAsync(successorBinding, renewedBinding, successorCheckpoint.Id,
                renewedGraph, new string('e', 64), actor, Guid.NewGuid(), () => true, default),
            "Recovery is durable and cannot reuse the same grant window");
        Check(beforeAdoption.Reservations.SequenceEqual((await reopenedAdoption.ReadAsync()).Reservations),
            "Deadline recovery changes no historical reservations");
        var nextReview = historicReview with { Id = Guid.NewGuid(),
            WorkReference = $"v02-stage:{successor.Run:N}:{successorCheckpoint.Id:N}:review:{promptDigest}" };
        var nextReviewDefinition = definition with { Step = "review",
            DefinitionRevision = EngineeringStageGraph.QualifiedStageRevision(qualified, nextReview.Id, "review") };
        var reviewRegistration = await reopenedAdoption.ApplyAsync(Register(nextReview, nextReviewDefinition), default);
        Check(reviewRegistration.Status == SchedulingStatus.Applied,
            $"Imported author unlocks only independent successor review: {reviewRegistration.Status}/{reviewRegistration.Reason}/{reviewRegistration.BuildReason}");
        Check(!await renewalStore.RenewAdmittedReviewAsync(renewedBinding, renewedBinding,
                successorCheckpoint.Id, renewedGraph with { QualifiedGrantExpiresAt = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero).AddMinutes(10) },
                new string('e', 64), actor, Guid.NewGuid(), () => true, default),
            "An existing successor review child fences another review-window reset");
        Check((await new DurableScheduling(reopenedAdoption).AcquireAsync(nextReview.Id, "fixture-successor-review",
            Guid.NewGuid(), TimeSpan.FromMinutes(2))) is { Status: SchedulingStatus.Applied,
                Job: { State: ScheduledState.Leased } },
            "Independent successor review acquires capacity with original exposure retained");
        Check((await reopenedAdoption.ReadAsync()).Jobs.All(job =>
            !job.Work.WorkReference.StartsWith($"v02-stage:{successor.Run:N}:{successorCheckpoint.Id:N}:author:",
                StringComparison.Ordinal)), "Successor cannot repeat completed author inference");
        Console.WriteLine("PASS typed legacy author adoption and unchanged original accounting");
        return;
    }
    async Task CarriedAuthorScenario()
    {
        // An exact input-limit fault is durable under the widened lifecycle constraint.
        var inputLimited = (await store.CreateEngineeringRunIntentAsync(workspace, actor, command with { Operation = Guid.NewGuid() },
            Resolve, () => true, default)).Intent ?? throw new Exception("Input limit fixture");
        Check(await store.SealEngineeringSourceAsync(inputLimited, baseline with { Run = inputLimited.Run },
            (_, requested) => Resolve(requested), () => true, default) is not null, "Input limit fixture source seal");
        for (var index = 0; index < 2; index++)
            Check(await store.RecordBuildRunFaultAsync(inputLimited, BuildReasonCode.InputLimitExceeded, default),
                "An exact input-limit refusal blocks the run idempotently");
        using (var read = new NpgsqlCommand("""
            SELECT concat_ws(':',state,stage,blocked_reason,resume_to) FROM orchestration.engineering_runs WHERE run_id=$1
            """, connection))
        {
            read.Parameters.AddWithValue(inputLimited.Run);
            Check((string?)await read.ExecuteScalarAsync() == $"11:2:{(short)BuildReasonCode.InputLimitExceeded}:2",
                "InputLimitExceeded is recorded as its own durable reason");
        }

        var beforeCarry = await store.ReadAsync();
        Check(await store.RecordBuildRunFaultAsync(intact, BuildReasonCode.ExecutionDeadlineExceeded, default) &&
            await store.ReadBuildStageClockAsync(intact, default) is { State: BuildRunState.Blocked, Stage: BuildStage.Review },
            "The undispatched review blocks without a child attempt");
        var carryStore = (IAdmittedBuildReviewRenewalStore)store;
        var carryGraph = verifierGraph! with { QualifiedGrantExpiresAt = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero).AddMinutes(8) };
        var carryBinding = executionBinding with { RouteVersion = new string('c', 64) };
        const string evidenceText = "regression-and-docs exit 1: test_parser_contract_and_coverage <mismatch> \"route\"";
        Task<bool> Renew(EngineeringIntentExecution renewed, EngineeringStageGraph graph, Guid operation,
            string? evidence = null, Func<bool>? identity = null) =>
            carryStore.RenewAdmittedReviewAsync(executionBinding, renewed, checkpoint.Id, graph, new string('e', 64), actor,
                operation, identity ?? (() => true), default, evidence);
        async Task SetBlockedReason(BuildReasonCode reason)
        {
            using var update = new NpgsqlCommand("""
                UPDATE orchestration.engineering_runs SET blocked_reason=$2 WHERE run_id=$1 AND state=11
                """, connection);
            update.Parameters.AddWithValue(intact.Run);
            update.Parameters.AddWithValue((short)reason);
            Check(await update.ExecuteNonQueryAsync() == 1, "Disposable blocked-reason fixture");
        }
        async Task<short?> ReadBlockedReason()
        {
            using var read = new NpgsqlCommand("SELECT blocked_reason FROM orchestration.engineering_runs WHERE run_id=$1", connection);
            read.Parameters.AddWithValue(intact.Run);
            return await read.ExecuteScalarAsync() is short value ? value : null;
        }
        Check(!await Renew(carryBinding, carryGraph, Guid.NewGuid(), new string('x', 4097)) &&
            !await Renew(carryBinding, carryGraph, Guid.NewGuid(), "Authorization: Bearer abcdefgh") &&
            !await Renew(carryBinding, carryGraph, Guid.NewGuid(), "nul\0byte") &&
            !await Renew(carryBinding, carryGraph, Guid.NewGuid(), " "),
            "Oversized, credential-bearing, NUL or blank evidence is refused");
        Check(!await Renew(carryBinding with { GrantRevision = new string('f', 64) }, carryGraph, Guid.NewGuid()) &&
            !await Renew(carryBinding, carryGraph with { Grants = [] }, Guid.NewGuid()) &&
            !await Renew(carryBinding, carryGraph, Guid.NewGuid(), identity: () => false),
            "A carried renewal keeps the grant identity, stage scope and operator identity");
        await SetBlockedReason(BuildReasonCode.ArtifactIntegrityError);
        Check(!await Renew(carryBinding, carryGraph, Guid.NewGuid()), "An integrity fault is not an undispatched review");
        await SetBlockedReason(BuildReasonCode.InputLimitExceeded);
        Check(await ReadBlockedReason() == (short)BuildReasonCode.InputLimitExceeded, "The input-limit reason is accepted at review");
        await SetBlockedReason(BuildReasonCode.ExecutionDeadlineExceeded);
        static string JobState(SchedulingSnapshot snapshot) => string.Join(';', snapshot.Jobs.OrderBy(job => job.Work.Id)
            .Select(job => $"{job.Work.Id:N}:{job.State}:{job.Version}:{job.DispatchId}"));
        var afterRefusals = await store.ReadAsync();
        Check(JobState(afterRefusals) == JobState(beforeCarry) && afterRefusals.Reservations.SequenceEqual(beforeCarry.Reservations),
            "Refused renewals leave every job and reservation unchanged");

        var carryOperation = Guid.NewGuid();
        Check(await Renew(carryBinding, carryGraph, carryOperation, evidenceText), "The completed author is carried by the renewal");
        var renewedCheckpoint = (await store.ReadEngineeringRunAsync(intact.Run, default)).Current!;
        var carriedAuthor = renewedCheckpoint.Inputs.CarriedBuildAuthor;
        Check(renewedCheckpoint.Kind == ClarificationEventKind.AuthorityRenewed && carriedAuthor is { Valid: true } &&
            carriedAuthor.Checkpoint == checkpoint.Id && carriedAuthor.Job == child.Id && carriedAuthor.Dispatch == dispatch &&
            carriedAuthor.OutputDigest == output.Digest && carriedAuthor.SourceDigest == sourceSeal.Digest &&
            carriedAuthor.ReviewEvidence == evidenceText &&
            carriedAuthor.ReviewEvidenceSha256 == BuildAuthorCarryover.Sha256(evidenceText) &&
            renewedCheckpoint.Inputs.EngineeringIntent == carryBinding &&
            renewedCheckpoint.Inputs.StageGraph?.QualifiedGrantExpiresAt == carryGraph.QualifiedGrantExpiresAt,
            "The renewed checkpoint carries the exact author, original checkpoint, output digest and evidence digest");
        Check(await store.ReadBuildStageClockAsync(intact, default) is { State: BuildRunState.Reviewing, Stage: BuildStage.Review } carriedClock &&
            carriedClock.Deadlines(stagePolicy, BuildStage.Review) is not null && await ReadBlockedReason() is null,
            "The renewal reopens the review window");
        var afterCarry = await store.ReadAsync();
        Check(beforeCarry.Reservations.SequenceEqual(afterCarry.Reservations) &&
            beforeCarry.Settlements.Length == afterCarry.Settlements.Length &&
            afterCarry.Jobs.Count(job => job.Work.WorkReference.StartsWith($"v02-stage:{intact.Run:N}:", StringComparison.Ordinal)) == 1,
            "Carrying the author changes no reservation, settlement or stage job");
        Check(await Renew(carryBinding, carryGraph, carryOperation, evidenceText) && await Renew(carryBinding, carryGraph, carryOperation) &&
            !await Renew(carryBinding, carryGraph, carryOperation, evidenceText + " changed") &&
            !await carryStore.RenewAdmittedReviewAsync(carryBinding, carryBinding, renewedCheckpoint.Id, carryGraph,
                new string('e', 64), actor, Guid.NewGuid(), () => true, default),
            "The exact renewal replays; it cannot change its evidence or reuse the same grant window");
        var laterGraph = carryGraph with { QualifiedGrantExpiresAt = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero).AddMinutes(9) };
        Check(await carryStore.RenewAdmittedReviewAsync(carryBinding, carryBinding, renewedCheckpoint.Id, laterGraph,
                new string('e', 64), actor, Guid.NewGuid(), () => true, default, "second evidence") &&
            (await store.ReadEngineeringRunAsync(intact.Run, default)).Current?.Inputs.CarriedBuildAuthor is { } secondCarry &&
            secondCarry.WithReviewEvidence(null) == carriedAuthor.WithReviewEvidence(null) &&
            secondCarry.ReviewEvidence == "second evidence",
            "A later renewal keeps the same carried author and original checkpoint and may replace the evidence");
        renewedCheckpoint = (await store.ReadEngineeringRunAsync(intact.Run, default)).Current!;
        Check(await store.ReadEngineeringCheckpointAsync(intact.Run, checkpoint.Id, default) is { } originalCheckpoint &&
            originalCheckpoint.Id == checkpoint.Id && originalCheckpoint.Inputs.CarriedBuildAuthor is null &&
            SchedulingTransaction.CarriedAuthorCheckpointMatches(renewedCheckpoint, originalCheckpoint) &&
            await store.ReadEngineeringCheckpointAsync(intact.Run, Guid.NewGuid(), default) is null,
            "The original checkpoint is read back exactly and matches the renewed authority");
        var carriedAuthorRetry = child with { Id = Guid.NewGuid(),
            WorkReference = $"v02-stage:{intact.Run:N}:{renewedCheckpoint.Id:N}:author:{promptDigest}" };
        var retry = await store.ApplyAsync(Register(carriedAuthorRetry, definition with
            { DefinitionRevision = EngineeringStageGraph.QualifiedStageRevision(qualified, carriedAuthorRetry.Id, "author") }), default);
        Check(retry.Status != SchedulingStatus.Applied, $"The carried author is never registered again: {retry.Status}/{retry.Reason}");
        var carriedReview = child with { Id = Guid.NewGuid(),
            WorkReference = $"v02-stage:{intact.Run:N}:{renewedCheckpoint.Id:N}:review:{promptDigest}" };
        var carriedReviewDefinition = definition with { Step = "review",
            DefinitionRevision = EngineeringStageGraph.QualifiedStageRevision(qualified, carriedReview.Id, "review") };
        var reviewRegistration = await store.ApplyAsync(Register(carriedReview, carriedReviewDefinition), default);
        Check(reviewRegistration.Status == SchedulingStatus.Applied,
            $"The carried author unlocks the independent review: {reviewRegistration.Status}/{reviewRegistration.Reason}/{reviewRegistration.BuildReason}");
        Check(!await carryStore.RenewAdmittedReviewAsync(carryBinding, carryBinding, renewedCheckpoint.Id,
                laterGraph with { QualifiedGrantExpiresAt = new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero).AddMinutes(10) },
                new string('e', 64), actor, Guid.NewGuid(), () => true, default),
            "A registered review fences another renewal");
        Check((await new DurableScheduling(store).AcquireAsync(carriedReview.Id, "fixture-carried-review", Guid.NewGuid(),
                TimeSpan.FromMinutes(2))) is { Status: SchedulingStatus.Applied, Job: { State: ScheduledState.Leased } },
            "The independent review acquires capacity with the author's settled exposure retained");
        Check((await store.ReadAsync()).Reservations.Where(row => row.JobId == child.Id)
                .SequenceEqual(beforeCarry.Reservations.Where(row => row.JobId == child.Id)),
            "The carried author's historical reservation is unchanged");
        Console.WriteLine("PASS carried typed author recovery, durable input-limit reason and unchanged accounting");
    }

    Check((await scheduler.SettleAsync(leased.Lease!, new(Guid.NewGuid(), child.Id, false, [], "fixture-uncertain"))).Job
        is { State: ScheduledState.ReconciliationRequired }, "An uncertain stage retains its original dispatch");
    var uncertain = (await store.ReadEngineeringRunAsync(child.Id, default)).Job!;
    var replacement = child with { Id = Guid.NewGuid() };
    var proposedRecovery = new BuildStageRecovery(Guid.NewGuid(), actor, child.Id, dispatch, uncertain.Version,
        replacement.Id, 2, stamp.AddMinutes(2));
    async Task<SchedulingResult> RegisterRecovery(ScheduledWork candidate, BuildStageRecovery recovery, StepInputDefinition stageDefinition)
    {
        var registration = Register(candidate, stageDefinition);
        registrationType.GetProperty("BuildRecovery", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(registration, recovery);
        return await store.ApplyAsync(registration, default);
    }
    Check((await RegisterRecovery(replacement, proposedRecovery with { PredecessorDispatch = Guid.NewGuid() }, definition)).Status ==
        SchedulingStatus.Denied, "A mismatched predecessor dispatch cannot authorize recovery");
    Check((await RegisterRecovery(replacement, proposedRecovery, definition)).Status == SchedulingStatus.Applied &&
        (await store.ReadEngineeringRunAsync(replacement.Id, default)).Current?.Inputs.BuildAttempt is
            { Number: 2, Recovery: { } recovery } && recovery == proposedRecovery,
        "The authorized successor has an explicit durable attempt identity");
    var duplicate = replacement with { Id = Guid.NewGuid() };
    Check((await RegisterRecovery(duplicate, proposedRecovery with { SuccessorJob = duplicate.Id }, definition)).Status ==
        SchedulingStatus.Denied, "Two successors cannot replace the same stage attempt");
    using var held = new NpgsqlCommand("""
        SELECT count(*) FILTER (WHERE reservation_class=1 AND held_amount=0 AND released_at IS NOT NULL)=2
            AND count(*) FILTER (WHERE reservation_class=2 AND reserved_amount=64 AND held_amount=0
                AND actual_amount IS NULL AND settlement_basis=2)=1
        FROM accounting.resource_reservations WHERE job_id=$1
        """, connection);
    held.Parameters.AddWithValue(child.Id);
    Check(await held.ExecuteScalarAsync() is true, "Occupancy release and assumed token exposure are persisted together");
    Check((await store.ReadAsync()).Accounts.Any(account => account.Definition.Resource == outputTokens &&
        account is { Consumed: 0, Reserved: 0, AssumedCeilingExposure: 64, EffectiveCommitted: 64 }),
        "Assumed exposure is committed and remains separate from actual usage after reload");
    Check(await scheduler.AcquireAsync(replacement.Id, "fixture-successor", Guid.NewGuid(), TimeSpan.FromSeconds(30)) is
        { Status: SchedulingStatus.Deferred, Reason: SchedulingReason.CapacityExhausted, RefusalScope: CapacityScope.Task,
          RefusedResource.Kind: ResourceKind.OutputTokens, Job.State: ScheduledState.Queued },
        "The run budget counts a prior assumed ceiling without acquiring a new lease");
    var independent = work with { Id = Guid.NewGuid(), WorkReference = "fixture-independent",
        Resources = [new(outputTokens, 48), new(concurrency, 1)] };
    Check((await store.TransactAsync(tx => tx.Enqueue(independent))).Status == SchedulingStatus.Applied,
        "Independent work can queue while token exposure is unresolved");
    Check(await scheduler.AcquireAsync(independent.Id, "fixture-independent", Guid.NewGuid(), TimeSpan.FromMinutes(1)) is
        { Status: SchedulingStatus.Deferred, Reason: SchedulingReason.CapacityExhausted, RefusedResource.Kind: ResourceKind.OutputTokens },
        "Scoped lease admission counts assumed token exposure from another job");
    var settlement = new SettlementEvidence(Guid.NewGuid(), child.Id, true,
        [new(outputTokens, 12), new(new(ResourceKind.MemberAllowanceUsd), 0)], $"execution:{dispatch:N}");
    Check((await scheduler.ReconcileAsync(settlement)).Job is { State: ScheduledState.Completed },
        "Exact synthetic settlement");
    Check((await scheduler.AcquireAsync(replacement.Id, "fixture-successor", Guid.NewGuid(), TimeSpan.FromMinutes(1))) is
        { Status: SchedulingStatus.Denied, Reason: SchedulingReason.PolicyDenied } &&
        (await store.ReadPriorStageAsync(child.WorkReference[..^promptDigest.Length], default))?.Job == child.Id,
        "A late exact predecessor result fences a queued successor before dispatch");
    Check((await store.ReadAsync()).Accounts.Any(account => account.Definition.Resource == outputTokens &&
        account is { Consumed: 12, Reserved: 0, AssumedCeilingExposure: 0, EffectiveCommitted: 12 }),
        "Exact usage replaces conservative exposure without decreasing confirmed usage");
    Check(!await store.AcceptBuildStageOutputAsync(executionBinding, checkpoint.Id, output,
        BuildRunEventKind.StageSucceeded, () => false, default), "Withdrawn identity cannot advance the run");
    Check(await store.AcceptBuildStageOutputAsync(executionBinding, checkpoint.Id, output,
        BuildRunEventKind.StageSucceeded, () => true, default), "Author output and next stage commit atomically");
    var reopened = new PostgreSqlOrchestrationPersistence(source);
    Check(await reopened.ReadBuildStageOutputAsync(executionBinding, BuildStage.Author, 0, default) == output &&
        await reopened.AcceptBuildStageOutputAsync(executionBinding, checkpoint.Id, output,
            BuildRunEventKind.StageSucceeded, () => true, default) &&
        !await reopened.AcceptBuildStageOutputAsync(executionBinding, checkpoint.Id, output with { Digest = new string('c', 64) },
            BuildRunEventKind.StageSucceeded, () => true, default), "A reopened store reuses exact output and rejects replacement");
    using var position = new NpgsqlCommand("SELECT concat_ws(':',state,stage,version) FROM orchestration.engineering_runs WHERE run_id=$1", connection);
    position.Parameters.AddWithValue(intact.Run);
    Check((string?)await position.ExecuteScalarAsync() == "4:3:4", "Settlement advances exactly once to independent review");

    var reviewDefinition = definition with { Step = "review" };
    var review = child with { Id = Guid.NewGuid(), WorkReference = $"v02-stage:{intact.Run:N}:{checkpoint.Id:N}:review:{promptDigest}",
        Resources = [new(outputTokens, 16), new(concurrency, 1)] };
    Check((await reopened.ApplyAsync(Register(review, reviewDefinition), default)).Status == SchedulingStatus.Applied,
        "The accepted author unlocks review after reopening storage");
    var (reviewLease, reviewDispatch) = await DispatchReviewer(review);
    Check((await scheduler.SettleAsync(reviewLease, new(Guid.NewGuid(), review.Id, false, [], "fixture-uncertain-review"))).Job
        is { State: ScheduledState.ReconciliationRequired }, "Original review is uncertain");
    var reviewPredecessor = (await reopened.ReadEngineeringRunAsync(review.Id, default)).Job!;
    var replacementReview = review with { Id = Guid.NewGuid() };
    var reviewRecovery = proposedRecovery with { PredecessorJob = review.Id, PredecessorDispatch = reviewDispatch,
        PredecessorVersion = reviewPredecessor.Version, SuccessorJob = replacementReview.Id };
    Check((await RegisterRecovery(replacementReview, reviewRecovery, reviewDefinition)).Status == SchedulingStatus.Denied,
        "An approval identity cannot be re-used for another stage");
    Check((await RegisterRecovery(replacementReview, reviewRecovery with { Approval = Guid.NewGuid() }, reviewDefinition)).Status ==
        SchedulingStatus.Applied, "An explicit reviewer successor can be admitted without repeating author work");
    var (replacementLease, replacementDispatch) = await DispatchReviewer(replacementReview);
    var reviewReceipt = new SettlementEvidence(Guid.NewGuid(), replacementReview.Id, true,
        [new(outputTokens, 8), new(new(ResourceKind.MemberAllowanceUsd), 0)], $"execution:{replacementDispatch:N}");
    Check((await scheduler.SettleAsync(replacementLease, reviewReceipt)).Job is { State: ScheduledState.Completed },
        "The distinct reviewer successor settles once");
    var replacementEvidence = await reopened.ReadEngineeringRunAsync(replacementReview.Id, default);
    var reviewOutput = new BuildStageOutput(replacementEvidence.Current!.Inputs.BuildAttempt!, replacementReview.Id,
        replacementDispatch, new string('b', 64));
    Check(!await reopened.AcceptBuildStageOutputAsync(executionBinding, checkpoint.Id, reviewOutput,
        BuildRunEventKind.ReviewAccepted, () => true, default), "Review requires an independent durable decision");
    Check(await reopened.RecordReviewAsync(new(workspace, intact.Task, intact.Run, replacementDispatch, new string('c', 64),
        "accept", 0, 0, 0), default) && await reopened.AcceptBuildStageOutputAsync(executionBinding, checkpoint.Id, reviewOutput,
        BuildRunEventKind.ReviewAccepted, () => true, default), "The exact reviewer successor advances to local verification");
    var originalReview = (await reopened.ReadEngineeringRunAsync(review.Id, default)).Job;
    Check(originalReview is { State: ScheduledState.ReconciliationRequired } && originalReview.DispatchId == reviewDispatch &&
        originalReview.Version == reviewPredecessor.Version && originalReview.Lease == reviewPredecessor.Lease,
        "Original reviewer identity and version remain in custody");
    Check((await reopened.ReadAsync()).Accounts.Any(account => account.Definition.Resource == outputTokens &&
        account is { Consumed: 20, AssumedCeilingExposure: 16, EffectiveCommitted: 36 }),
        "The original reviewer exposure remains after accepting the successor");
    Check(await reopened.ReadBuildStageOutputAsync(executionBinding, BuildStage.Author, 0, default) == output &&
        (string?)await position.ExecuteScalarAsync() == "6:6:5", "The accepted author remains bound and verification is ready");
    Check(await reopened.ReadBuildStageOutputAsync(executionBinding, BuildStage.Review, 0, default) == reviewOutput &&
        await reopened.AcceptBuildStageOutputAsync(executionBinding, checkpoint.Id, reviewOutput,
            BuildRunEventKind.ReviewAccepted, () => true, default), "Exact reviewer successor approval survives output replay");
    var recoveredGraph = await reopened.ReadPresentationRowsAsync(workspace, intact.Task, actor, intact.Run,
        EngineeringPresentationKind.Graph, default);
    Check(recoveredGraph?.Lifecycle is { State: "Verifying", Stage: "Verify" } &&
        recoveredGraph.Attempts.Where(item => item.Stage == "Review").ToArray() is
            [{ Attempt: 1, State: "ReconciliationRequired" } uncertainReview, { Attempt: 2, TerminalConfirmed: true } acceptedReview] &&
        uncertainReview.Dispatch == reviewDispatch && acceptedReview.Dispatch == replacementDispatch,
        "The durable graph preserves the original uncertain reviewer and separately identifies the accepted successor");
    using var revoke = new NpgsqlCommand("""
        INSERT INTO orchestration.engineering_revocations (revocation_id,scope_kind,scope_id,reason,revoked_at,revoked_by)
        VALUES ($1,6,$2,4,clock_timestamp(),$3)
        """, connection);
    revoke.Parameters.AddWithValue(Guid.NewGuid());
    revoke.Parameters.AddWithValue(intact.Run.ToString("D"));
    revoke.Parameters.AddWithValue(actor);
    await revoke.ExecuteNonQueryAsync();
    Check(await reopened.ReadBuildStageClockAsync(intact, default) is { Revoked: true } revoked &&
        revoked.Deadlines(execution, BuildStage.Verify) is null &&
        await reopened.ReadBuildStageClockAsync(build, default) is { Revoked: false } &&
        await reopened.ReadBuildStageOutputAsync(executionBinding, BuildStage.Author, 0, default) == output &&
        !await reopened.AcceptBuildStageOutputAsync(executionBinding, checkpoint.Id, reviewOutput,
            BuildRunEventKind.ReviewAccepted, () => true, default),
        "A genuine run revocation fences effects without hiding committed evidence or affecting unrelated runs");

    async Task<(LeaseIdentity Lease, Guid Dispatch)> DispatchReviewer(ScheduledWork candidate)
    {
        var inputs = (await reopened.ReadEngineeringRunAsync(candidate.Id, default)).Current!.Inputs;
        var selected = await scheduler.AcquireAsync(candidate.Id, "fixture-reviewer", Guid.NewGuid(), TimeSpan.FromMinutes(2));
        var reviewer = selected is { Status: SchedulingStatus.Applied, Job: { State: ScheduledState.Leased } leasedReview }
            ? leasedReview : throw new Exception("Synthetic reviewer lease");
        var id = Guid.NewGuid();
        Check((await scheduler.DispatchGovernedAsync(reviewer, id, inputs with
        {
            ContextReceipt = new(1, sourceSeal.Digest, inputs.EngineeringPolicyDigest!, route.Model, route.ProviderId,
                "review", new(1024, 1024, 16, 0), [], promptDigest)
        })).Status == SchedulingStatus.Applied, "Exact reviewer dispatch");
        return (reviewer.Lease!, id);
    }
    return;
}
if (action.StartsWith("outbox-", StringComparison.Ordinal))
{
    var workspace = Guid.Parse("64ad9109-f34e-4fb6-a4cb-d108ee9bfa31");
    var admin = Guid.Parse("038f46cd-6b9c-4f15-b282-391c268e56ae");
    var member = Guid.Parse("7a5891b7-77b1-4c16-b773-92de07b89427");
    var destination = Guid.Parse("134fe816-f2bc-42b5-a57d-3ef5b0e90b05");
    if (action == "outbox-write")
    {
        // Each concurrent application has its own physical connection and transaction.
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            store.TransactAsync(tx => tx.BootstrapWorkspace(workspace, admin))));
        Check(results.Count(r => r == SchedulingStatus.Applied) == 1 &&
            results.Count(r => r == SchedulingStatus.AlreadyApplied) == 3, "Concurrent bootstrap replay");
        Check(await store.TransactAsync(tx => tx.ChangeMembership(workspace, admin, member, 0, MembershipChange.Invite))
            == SchedulingStatus.Applied, "Invite");
        var batch = await store.ReadDeliveryAsync(workspace, destination, 1, default);
        Check(batch.Cursor == 0 && batch.Expired == 0 && batch.Events.Length == 1 &&
            batch.Events[0] is { Sequence: 1, SchemaVersion: 1, Kind: "membership" } &&
            batch.Events[0].SourceId == admin, "Ordered durable outbox");
        var again = await store.ReadDeliveryAsync(workspace, destination, 1, default);
        Check(again.Events.SequenceEqual(batch.Events), "Unacknowledged destination must replay the same event");
        Check(!await store.AcknowledgeDeliveryAsync(workspace, destination, 0, 2, default),
            "A destination cannot acknowledge a sequence beyond its offered batch");
        var won = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            store.AcknowledgeDeliveryAsync(workspace, destination, 0, 1, default)));
        Check(won.Count(x => x) == 1, "Concurrent acknowledgement CAS");
    }
    else if (action == "outbox-reopen")
    {
        var remaining = await store.ReadDeliveryAsync(workspace, destination, 1, default);
        Check(remaining.Cursor == 1 && remaining.Events.Length == 1 && remaining.Events[0].Sequence == 2 &&
            remaining.Events[0].SourceId == member, "Different process resumed at the acknowledged sequence");
        Check((await store.ReadEventsAsync(Guid.NewGuid(), null, 0, 512, DateTimeOffset.UnixEpoch, default)).IsEmpty,
            "Workspace filter");
        Check((await store.ReadEventsAsync(workspace, Guid.NewGuid(), 0, 512, DateTimeOffset.UnixEpoch, default)).IsEmpty,
            "Strict task filter");
        var local = await store.ReadEventsAsync(workspace, null, 0, 512, DateTimeOffset.UnixEpoch, default);
        Check(local.Select(e => e.Sequence).SequenceEqual(new long[] {1,2}), "One event per committed effect");
    }
    else if (action == "outbox-rollback")
    {
        var refused = false;
        try { await store.TransactAsync(tx => tx.ChangeMembership(workspace, member, member, 1, MembershipChange.Accept)); }
        catch (PostgreSqlPersistenceException) { refused = true; }
        Check(refused, "Mandatory evidence fault surfaced");
        Check(!(await store.ReadAsync()).MembershipEvents.Any(e => e.Membership.Workspace == workspace &&
            e.Membership.Principal == member && e.Membership.Status == MembershipStatus.Active),
            "Business state must roll back with the failed event write");
    }
    else if (action == "outbox-retention")
    {
        var removed = await store.PruneEventsAsync(new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero).AddDays(-1), 1, default);
        Check(removed == 1, "Bounded expiry batch");
        Check(await store.PruneEventsAsync(new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero).AddDays(-1), 1, default) == 1, "Second expiry batch");
        var remaining = await store.ReadDeliveryAsync(workspace, destination, 1, default);
        Check(remaining.Cursor == 1 && remaining.Expired == 1 && remaining.Events.IsEmpty,
            "Only the expired unacknowledged item counts as lost to this destination");
        Check((await store.ReadAsync()).MembershipEvents.Count(e => e.Membership.Workspace == workspace) == 2,
            "Expiry leaves authority history intact");
        Check(await store.TransactAsync(tx => tx.ChangeMembership(workspace,member,member,1,MembershipChange.Accept))
            == SchedulingStatus.Applied, "Failed transition can be retried");
        Check((await store.ReadDeliveryAsync(workspace, destination, 1, default)).Events.Single().Sequence == 3,
            "The persisted sequence survives deletion and rolls back on failure");
    }
    else throw new Exception("Unknown outbox check");
    Console.WriteLine($"PASS {args[0]} {action}");
    return;
}
if (action == "reject-extra")
{
    var rejected = false;
    try { await using var unexpected = await source.OpenConnectionAsync(); }
    catch (InvalidOperationException) { rejected = true; }
    Check(rejected, "Portable runtime accepted an unexpected application table");
    Console.WriteLine("PASS portable unexpected application table rejected");
    return;
}
if (action == "seed")
{
    await using var connection = await source.OpenConnectionAsync();
    using var task = new NpgsqlCommand("INSERT INTO orchestration.tasks(task_key,task_id,project_id,registered_at) VALUES ($1,'fixture-task',NULL,'2026-01-01Z')", connection);
    task.Parameters.AddWithValue(run);
    await task.ExecuteNonQueryAsync();
    using var job = new NpgsqlCommand("""
        INSERT INTO orchestration.scheduled_jobs(job_id,task_key,provider_id,work_reference,work_version,format_version,
          funding,resource_bounds,requested_eligible_at,priority,maximum_claims,enqueued_at,eligible_at,state,claims,version,terminal_confirmed,reason)
        VALUES($1,$1,'fixture','fixture','v1',1,4,'[]','2026-01-01Z',0,3,'2026-01-01Z','2026-01-01Z',0,0,1,false,0)
        """, connection);
    job.Parameters.AddWithValue(run);
    await job.ExecuteNonQueryAsync();
    using var seed = new NpgsqlCommand("INSERT INTO orchestration.draft_publication_intents(digest,job_id,payload) VALUES ($2,$1,$3)", connection);
    seed.Parameters.AddWithValue(run); seed.Parameters.AddWithValue(digest);
    seed.Parameters.AddWithValue(NpgsqlDbType.Jsonb, JsonSerializer.Serialize(intent, FixtureJson.Default.DraftPublicationIntent));
    await seed.ExecuteNonQueryAsync();
    using var duplicate = new NpgsqlCommand("INSERT INTO orchestration.draft_publication_intents SELECT * FROM orchestration.draft_publication_intents", connection);
    try { await duplicate.ExecuteNonQueryAsync(); throw new Exception("Duplicate intent admitted"); }
    catch (PostgresException error) when (error.SqlState == "23505") { }
    var snapshot = await store.ReadAsync();
    Check(snapshot.DraftIntents.Single().Manifest.Seal() == digest, "Typed Npgsql intent read mismatch");
    Console.WriteLine($"PASS {args[0]} runtime intent insert and reflection-disabled scheduler read");
}
else if (action == "claim")
{
    // SQL fixture data is not a reviewed workflow: the application must not grant publication.
    var claimMethod = typeof(SchedulingTransaction).GetMethod("ClaimDraftCreate",
        BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string), typeof(bool)])!;
    Check(!await store.TransactAsync(tx => (bool)claimMethod.Invoke(tx, [digest, false])!),
        "Incomplete fixture workflow unexpectedly acquired publication authority");
    async Task<bool> Claim()
    {
        await using var connection = await source.OpenConnectionAsync();
        using var command = new NpgsqlCommand("INSERT INTO orchestration.draft_publication_events VALUES ($1,false,$2)", connection);
        command.Parameters.AddWithValue(digest);
        command.Parameters.AddWithValue(NpgsqlDbType.Jsonb, JsonSerializer.Serialize(new DraftPublicationEvent(digest, null), FixtureJson.Default.DraftPublicationEvent));
        try { await command.ExecuteNonQueryAsync(); return true; }
        catch (PostgresException e) when (e.SqlState == "23505") { return false; }
    }
    var outcomes = await Task.WhenAll(Claim(), Claim());
    Check(outcomes.Count(v => v) == 1, "Concurrent claims must admit exactly one durable row");
    Check((await store.ReadAsync()).DraftEvents.Single().Receipt is null, "Claim-only readback mismatch");
    Console.WriteLine($"PASS {args[0]} concurrent unique claim; no receipt inferred");
}
else if (action == "receipt")
{
    var snapshot = await store.ReadAsync();
    Check(snapshot.DraftIntents.Single().Manifest.Seal() == digest && snapshot.DraftEvents.Single().Receipt is null,
        "Claim-only restart recovery failed");
    var record = typeof(SchedulingTransaction).GetMethod("RecordDraftReceipt",
        BindingFlags.Instance | BindingFlags.NonPublic, [typeof(Guid), typeof(string), typeof(PublishedDraft)])!;
    Task<bool> Save(PublishedDraft value) => store.TransactAsync(tx => (bool)record.Invoke(tx, [run, digest, value])!);
    Check(await Save(receipt), "Scheduler receipt persistence failed");
    Check(await Save(receipt), "Receipt replay should succeed");
    Check(!await Save(receipt with { Id = 18 }), "Conflicting receipt was accepted");
    Console.WriteLine($"PASS {args[0]} restart claim recovery; Npgsql receipt transition/replay/conflict");
}
else if (action == "verify")
{
    var snapshot = await store.ReadAsync();
    Check(snapshot.DraftIntents.Length == 1 && snapshot.DraftEvents.Length == 2 &&
        snapshot.DraftEvents.Count(e => e.Receipt is null) == 1 && snapshot.DraftEvents.Single(e => e.Receipt is not null).Receipt == receipt,
        "Restart intent/claim/receipt cardinality changed");
    Console.WriteLine($"PASS {args[0]} second restart retained exact intent, claim and receipt");
}
else if (action == "read")
{
    _ = await store.ReadAsync();
    Console.WriteLine("PASS portable restored valid schema accepted");
}
else throw new Exception("Unknown fixture action");

[JsonSerializable(typeof(DraftPublicationIntent))]
[JsonSerializable(typeof(DraftPublicationEvent))]
internal partial class FixtureJson : JsonSerializerContext;

internal sealed class FixtureSubscriptionOutcome(ProviderDispatchBinding dispatch) : IProviderOutcomeAuthority
{
    public string Qualification => new('f', 64);
    public int Reads { get; private set; }
    public AuthoritativeProviderOutcome? Observed { get; set; }
    public bool CanRead(ProviderDispatchBinding binding) => binding == dispatch;
    public Task<AuthoritativeProviderOutcome?> LookupAsync(ProviderDispatchBinding binding, CancellationToken token)
    {
        Reads++;
        return Task.FromResult(CanRead(binding) ? Observed : null);
    }
}
'''

if __name__ == '__main__':
    unittest.main()
