"""Real portable PostgreSQL workflow restart and pg_dump/pg_restore rehearsal.

Everything is synthetic and confined to two new disposable clusters. The local
archive is private plaintext test data; this does not verify encrypted cloud backup.
"""
import hashlib
import importlib.util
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
SPEC = importlib.util.spec_from_file_location("t05_pg_helpers", ROOT / "tests/independent/persistence/test_t05_postgresql.py")
HELPERS = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(HELPERS)
BASE = HELPERS.T05PostgreSqlAcceptance


class PilotPostgreSqlRehearsal(unittest.TestCase):
    # Reuse the previously verified process/role/private-socket setup without inheriting its tests.
    command = classmethod(BASE.command.__func__)
    sql = classmethod(BASE.sql.__func__)
    start = classmethod(BASE.start.__func__)
    create_database = classmethod(BASE.create_database.__func__)

    @classmethod
    def setUpClass(cls):
        if os.name == "nt":
            raise unittest.SkipTest("Private Unix-socket rehearsal requires macOS or Linux")
        cls.tools = {name: shutil.which(name) for name in ("initdb", "pg_ctl", "psql", "pg_dump", "pg_restore", "dotnet", "git")}
        if not all(cls.tools.values()):
            raise unittest.SkipTest("Installed PostgreSQL17, .NET10 and Git required")
        if " 17." not in subprocess.check_output([cls.tools["psql"], "--version"], text=True):
            raise unittest.SkipTest("This rehearsal verifies PostgreSQL17")
        cls.tmp = tempfile.TemporaryDirectory(prefix="t07-pg-", dir="/private/tmp" if sys.platform == "darwin" else None)
        cls.root = Path(cls.tmp.name).resolve()
        cls.root.chmod(0o700)
        cls.password = secrets.token_hex(32)
        cls.env = {key: value for key, value in os.environ.items() if not key.upper().startswith(("PG", "ORCHESTRIX_SECRET_"))}
        cls.env.update(PGUSER="t05_fixture_admin", PGDATABASE="postgres", DOTNET_GENERATE_ASPNET_CERTIFICATE="false", DOTNET_CLI_TELEMETRY_OPTOUT="1")
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            cls.port = listener.getsockname()[1]
        cls.env["PGPORT"] = str(cls.port)
        cls.started = False
        cls.hashes = {p: hashlib.sha256(p.read_bytes()).hexdigest() for p in HELPERS.MIGRATIONS.glob("*.sql")}
        try:
            cls.new_cluster("source")
            cls.artifacts = cls.root / "artifacts"
            cls.artifacts.mkdir(mode=0o700)
            project = cls.root / "Journey.csproj"
            worker = escape(str(ROOT / "src/Orchestrix.Worker/Orchestrix.Worker.csproj"))
            fixtures = escape(str(ROOT / "tests/Orchestrix.Workflows.Tests/WorkflowFixtures.cs"))
            project.write_text(f'''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
<OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
<JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>
</PropertyGroup><ItemGroup><ProjectReference Include="{worker}"/><Compile Include="{fixtures}"/></ItemGroup></Project>''')
            (cls.root / "Program.cs").write_text(Path(__file__).with_name("T07PostgreSqlJourney.cs").read_text())
            cls.command("dotnet", "build", str(project), "--disable-build-servers", "-m:1")
            cls.dll = cls.root / "bin/Debug/net10.0/Journey.dll"
        except Exception:
            cls.tearDownClass()
            raise

    @classmethod
    def new_cluster(cls, name):
        cls.data = cls.root / (name + "-cluster")
        cls.socket = cls.root / (name + "-socket")
        cls.socket.mkdir(mode=0o700)
        cls.env["PGHOST"] = str(cls.socket)
        cls.command("initdb", "-D", str(cls.data), "-U", "t05_fixture_admin", "--auth-local=trust", "--auth-host=scram-sha-256", "--no-locale", "--encoding=UTF8")
        with (cls.data / "postgresql.conf").open("a") as file:
            file.write(f"\nlisten_addresses='127.0.0.1'\nport={cls.port}\n")
            file.write("unix_socket_directories='" + str(cls.socket) + "'\npassword_encryption='scram-sha-256'\nfsync=on\n")
        cls.start()
        cls.create_database("t07_pilot_test", "t07_pilot_owner", "t07_pilot_migrator", "t07_pilot_runtime")

    @classmethod
    def stop(cls):
        cls.command("pg_ctl", "-D", str(cls.data), "-m", "fast", "-w", "stop")
        cls.started = False

    @classmethod
    def phase(cls, name):
        result = cls.command("dotnet", str(cls.dll), name, str(cls.port), str(cls.root), str(cls.artifacts), data=cls.password + "\n")
        print(result.stdout.strip())
        return result.stdout

    @classmethod
    def tearDownClass(cls):
        if getattr(cls, "started", False):
            cls.stop()
        diagnostics = ROOT / "diagnostics/t07-postgresql"
        diagnostics.mkdir(parents=True, exist_ok=True)
        if (cls.root / "verification.log").exists():
            shutil.copyfile(cls.root / "verification.log", diagnostics / "verification.log")
        cls.tmp.cleanup()

    def test_restart_and_isolated_restore(self):
        self.assertIn("PASS initial", self.phase("initial"))
        type(self).stop()
        type(self).start()
        self.assertIn("PASS resumed", self.phase("resumed"))
        archive = self.root / "pilot.dump"
        self.command("pg_dump", "-Fc", "--file", str(archive), "--dbname", "t07_pilot_test")
        archive.chmod(0o600)
        self.assertGreater(archive.stat().st_size, 0)
        original_assets = self.artifacts
        restored_assets = self.root / "restored-artifacts"
        shutil.copytree(original_assets, restored_assets)
        original_hashes = {p.relative_to(original_assets): hashlib.sha256(p.read_bytes()).hexdigest()
                           for p in original_assets.rglob("*") if p.is_file()}
        self.assertEqual(original_hashes, {p.relative_to(restored_assets): hashlib.sha256(p.read_bytes()).hexdigest()
                                         for p in restored_assets.rglob("*") if p.is_file()})
        type(self).stop()
        type(self).new_cluster("restored")
        type(self).artifacts = restored_assets
        self.command("pg_restore", "--exit-on-error", "--dbname", "t07_pilot_test", str(archive))
        self.assertIn("PASS restored", self.phase("restored"))
        self.assertEqual(self.hashes, {p: hashlib.sha256(p.read_bytes()).hexdigest() for p in self.hashes})
        operational_log = (self.root / "verification.log").read_text()
        for sentinel in ("T07_TICKET_PAYLOAD_SENTINEL", "T07_CODE_BEFORE_SENTINEL", "T07_CODE_AFTER_SENTINEL", "T07_GITHUB_CREDENTIAL_SENTINEL", self.password):
            self.assertNotIn(sentinel, operational_log, "Sensitive synthetic content appeared in operational logs")
        print("T07 PostgreSQL rehearsal: source restart, real archive restore into new cluster, copied artifact verification and immutable SQL passed.")


del BASE  # unittest must not discover the imported historical TestCase alias.


if __name__ == "__main__":
    unittest.main(verbosity=2)
