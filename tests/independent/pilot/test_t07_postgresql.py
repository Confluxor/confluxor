"""Real portable PostgreSQL workflow restart and pg_dump/pg_restore rehearsal.

Everything is synthetic and confined to two new disposable clusters. The local
archive is private plaintext test data; this does not verify encrypted cloud backup.
"""
import hashlib
import importlib.util
from pathlib import Path
import shutil
import unittest
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[3]
SPEC = importlib.util.spec_from_file_location("t05_pg_helpers", ROOT / "tests/independent/persistence/test_t05_postgresql.py")
HELPERS = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(HELPERS)


class PilotPostgreSqlRehearsal(HELPERS.DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "t07-postgresql"
    extra_postgres_tools = ("pg_dump", "pg_restore")
    extra_tools = ("git",)

    @classmethod
    def prepare_databases(cls):
        cls.create_database("t07_pilot_test", "t07_pilot_owner", "t07_pilot_migrator", "t07_pilot_runtime")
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

    @classmethod
    def phase(cls, name):
        result = cls.command("dotnet", str(cls.dll), name, str(cls.port), str(cls.root), str(cls.artifacts),
                             data=cls.password + "\n", lineage="portable", driver_step=name)
        print(result.stdout.strip())
        return result.stdout

    def test_restart_and_isolated_restore(self):
        self.assertIn("PASS initial", self.phase("initial"))
        type(self).stop_database()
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
        type(self).stop_database()
        type(self).new_cluster("restored")
        self.create_database("t07_pilot_test", "t07_pilot_owner", "t07_pilot_migrator", "t07_pilot_runtime")
        type(self).artifacts = restored_assets
        self.command("pg_restore", "--exit-on-error", "--dbname", "t07_pilot_test", str(archive))
        self.assertIn("PASS restored", self.phase("restored"))
        self.assertEqual(self.hashes, {p: hashlib.sha256(p.read_bytes()).hexdigest() for p in self.hashes})
        operational_log = (self.root / "verification.log").read_text()
        for sentinel in ("T07_TICKET_PAYLOAD_SENTINEL", "T07_CODE_BEFORE_SENTINEL", "T07_CODE_AFTER_SENTINEL", "T07_GITHUB_CREDENTIAL_SENTINEL", self.password):
            self.assertNotIn(sentinel, operational_log, "Sensitive synthetic content appeared in operational logs")
        print("T07 PostgreSQL rehearsal: source restart, real archive restore into new cluster, copied artifact verification and immutable SQL passed.")


if __name__ == "__main__":
    unittest.main(verbosity=2)
