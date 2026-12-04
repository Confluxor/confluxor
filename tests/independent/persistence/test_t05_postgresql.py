"""Disposable PostgreSQL acceptance for both T05 migration lineages.

Requires installed PostgreSQL 17 and .NET 10. Uses a new private cluster only,
loopback SCRAM authentication and synthetic credentials. No existing database,
credential store, hosted service, migration bytes or machine configuration is used.
"""
import hashlib
import os
from pathlib import Path
import secrets
import shutil
import socket
import subprocess
import sys
import tempfile
import unittest
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[3]
MIGRATIONS = ROOT / 'src/Orchestrix.Persistence.PostgreSql/Migrations/Sql'


class DisposablePostgreSqlFixture:
    log_directory = "t05-postgresql"

    @classmethod
    def setUpClass(cls):
        if os.name == 'nt':
            raise unittest.SkipTest('Private Unix-socket fixture requires macOS or Linux')
        cls.tools = {name: shutil.which(name) for name in ('initdb', 'pg_ctl', 'psql', 'dotnet')}
        if not all(cls.tools.values()):
            raise unittest.SkipTest('PostgreSQL 17 and .NET 10 executables are required')
        if ' 17.' not in subprocess.check_output([cls.tools['psql'], '--version'], text=True):
            raise unittest.SkipTest('This fixture verifies the PostgreSQL 17 boundary')
        cls.tmp = tempfile.TemporaryDirectory(prefix='t05-pg-', dir='/private/tmp' if sys.platform == 'darwin' else None)
        cls.root = Path(cls.tmp.name).resolve()
        cls.root.chmod(0o700)
        cls.data = cls.root / 'cluster'
        cls.socket = cls.root / 'socket'
        cls.socket.mkdir(mode=0o700)
        cls.password = secrets.token_hex(32)
        cls.env = {key: value for key, value in os.environ.items()
                   if not key.upper().startswith(('PG', 'ORCHESTRIX_SECRET_'))}
        cls.env.update(PGHOST=str(cls.socket), PGUSER='t05_fixture_admin', PGDATABASE='postgres',
                       DOTNET_GENERATE_ASPNET_CERTIFICATE='false', DOTNET_CLI_TELEMETRY_OPTOUT='1')
        cls.hashes = {p: hashlib.sha256(p.read_bytes()).hexdigest() for p in MIGRATIONS.glob('*.sql')}
        with socket.socket() as listener:
            listener.bind(('127.0.0.1', 0))
            cls.port = listener.getsockname()[1]
        cls.env['PGPORT'] = str(cls.port)
        cls.started = False
        try:
            cls.command('initdb', '-D', str(cls.data), '-U', 't05_fixture_admin', '--auth-local=trust',
                        '--auth-host=scram-sha-256', '--no-locale', '--encoding=UTF8')
            with (cls.data / 'postgresql.conf').open('a') as file:
                file.write(f"\nlisten_addresses = '127.0.0.1'\nport = {cls.port}\n")
                file.write("unix_socket_directories = '" + str(cls.socket).replace("'", "''") + "'\n")
                file.write("password_encryption = 'scram-sha-256'\nfsync = on\n")
            cls.start()
            cls.prepare_databases()
        except Exception:
            cls.tearDownClass()
            raise

    @classmethod
    def command(cls, tool, *arguments, data=None, env=None, expected=0):
        result = subprocess.run([cls.tools[tool], *arguments], input=data, text=True,
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, env=env or cls.env, timeout=120)
        # No credentials or raw protocol payloads are printed on fixture failures.
        safe = result.stdout.replace(cls.password, '[synthetic credential redacted]')
        with (cls.root / 'verification.log').open('a') as file:
            file.write(f'{tool}: exit {result.returncode}\n' + safe + '\n')
        if expected is not None and result.returncode != expected:
            raise AssertionError(f'{tool} failed with exit {result.returncode}: {safe[-2500:]}')
        return result

    @classmethod
    def sql(cls, database, query, runtime=None, expected=0):
        env = {**cls.env, 'PGDATABASE': database}
        if runtime:
            env.update(PGHOST='127.0.0.1', PGUSER=runtime, PGPASSWORD=cls.password)
        return cls.command('psql', '-X', '-qAt', '-v', 'ON_ERROR_STOP=1', data=query, env=env, expected=expected)

    @classmethod
    def start(cls):
        try:
            cls.command('pg_ctl', '-D', str(cls.data), '-l', str(cls.root / 'postgres.log'), '-w', 'start')
        except AssertionError as error:
            log = (cls.root / 'postgres.log').read_text().replace(cls.password, '[redacted]')
            raise AssertionError(str(error) + '\n' + log[-1500:]) from error
        cls.started = True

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
        result = cls.command('dotnet', str(cls.dll), lineage, action, str(cls.port), data=cls.password + '\n')
        print(result.stdout.strip())

    @classmethod
    def tearDownClass(cls):
        if getattr(cls, 'started', False):
            cls.command('pg_ctl', '-D', str(cls.data), '-m', 'fast', '-w', 'stop')
            cls.started = False
        # Preserve sanitized detailed evidence locally; raw PostgreSQL log stays disposable.
        diagnostics = ROOT / 'diagnostics' / cls.log_directory
        diagnostics.mkdir(parents=True, exist_ok=True)
        if (cls.root / 'verification.log').exists():
            shutil.copyfile(cls.root / 'verification.log', diagnostics / 'verification.log')
        cls.tmp.cleanup()


class T05PostgreSqlAcceptance(DisposablePostgreSqlFixture, unittest.TestCase):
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
</PropertyGroup><ItemGroup><ProjectReference Include="{escape(str(ROOT / 'src/Orchestrix.Persistence.PostgreSql/Orchestrix.Persistence.PostgreSql.csproj'))}" /></ItemGroup></Project>''')
        (cls.root / 'Program.cs').write_text(SOURCE)
        cls.command('dotnet', 'build', str(project), '--disable-build-servers', '-m:1')
        cls.dll = cls.root / 'bin/Debug/net10.0/Acceptance.dll'
        for lineage in ('legacy', 'portable'):
            cls.probe(lineage, 'apply')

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
        self.command('pg_ctl', '-D', str(self.data), '-m', 'fast', '-w', 'stop')
        type(self).started = False
        type(self).start()
        for lineage in ('legacy', 'portable'):
            self.probe(lineage, 'receipt')
        self.command('pg_ctl', '-D', str(self.data), '-m', 'fast', '-w', 'stop')
        type(self).started = False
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


SOURCE = r'''
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;
using Orchestrix.Core;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Persistence.PostgreSql;
using Orchestrix.Persistence.PostgreSql.Migrations;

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
    var applied = await runner.RunAsync(migrationSource, new(MigrationAction.Apply, AllowMigration: true));
    Check(applied.Error == MigrationError.None && applied.Committed.Length == 10, "Migration application: " + applied.Error + "; failed=" + applied.FailedMigrationId);
    var replay = await runner.RunAsync(migrationSource, new(MigrationAction.Apply, AllowMigration: true));
    Check(replay.Error == MigrationError.None && replay.Committed.IsEmpty, "Migration replay failed");
    var check = await runner.RunAsync(migrationSource, new(MigrationAction.Validate));
    Check(check.Error == MigrationError.None && check.Plan?.Applied.Length == 10, "Migration checksum validation failed");
    Console.WriteLine($"PASS {args[0]} 10 migrations applied; replay and checksum validation");
    return;
}
await using var source = new PostgreSqlConnectionSource(runtime, password);
var store = new PostgreSqlOrchestrationPersistence(source);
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
    var claimMethod = typeof(SchedulingTransaction).GetMethod("ClaimDraftCreate", BindingFlags.Instance | BindingFlags.NonPublic)!;
    Check(!await store.TransactAsync(tx => (bool)claimMethod.Invoke(tx, [digest])!),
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
    var record = typeof(SchedulingTransaction).GetMethod("RecordDraftReceipt", BindingFlags.Instance | BindingFlags.NonPublic)!;
    Task<bool> Save(PublishedDraft value) => store.TransactAsync(tx => (bool)record.Invoke(tx, [digest, value])!);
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
'''

if __name__ == '__main__':
    unittest.main()
