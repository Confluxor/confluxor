"""Execute native migration assertions against fresh, fixture-owned PostgreSQL 17 only."""
import json
from pathlib import Path
import select
import subprocess
import sys
import time
import unittest
from xml.sax.saxutils import escape

PACKAGE = Path(__file__).resolve().parent
ROOT = Path.cwd()
BASE = Path(sys.argv.pop(1)).resolve(strict=True)
BASE_REVISION = (PACKAGE / "starting-revision.txt").read_text().strip()
if subprocess.check_output(["git", "-C", str(BASE), "rev-parse", "HEAD"], text=True).strip() != BASE_REVISION:
    raise SystemExit("Migration baseline checkout must be at the exact protected base.")
if subprocess.check_output(["git", "-C", str(BASE), "status", "--porcelain=v1", "--untracked-files=all"]):
    raise SystemExit("Migration baseline checkout must be clean.")
sys.path.insert(0, str(ROOT / "tests/independent/persistence"))
from test_t05_postgresql import DisposablePostgreSqlFixture

LINEAGES = {
    "legacy": ("engineering_orchestrator_test", "orchestrator_test", 1),
    "portable": ("orchestrix_test", "orchestrix_test", 1001),
}
TABLE = "orchestration.draft_publication_continuations"


class MigrationFixture(DisposablePostgreSqlFixture):
    log_directory = "v06/continuation-native-migrations"

    @classmethod
    def prepare_databases(cls):
        for database, prefix, _ in LINEAGES.values():
            cls.create_database(database, prefix + "_owner", prefix + "_migrator", prefix)
        cls.candidate_probe = cls.build_probe(ROOT, "candidate")

    @classmethod
    def build_probe(cls, checkout, label):
        directory = cls.root / label
        directory.mkdir(mode=0o700)
        reference = checkout / "src/Orchestrix.Persistence.PostgreSql/Orchestrix.Persistence.PostgreSql.csproj"
        project = directory / "MigrationProbe.csproj"
        project.write_text(f'''
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup><ProjectReference Include="{escape(str(reference))}" /></ItemGroup>
</Project>
''')
        (directory / "Program.cs").write_bytes((PACKAGE / "MigrationProbe.cs").read_bytes())
        artifacts = directory / "artifacts"
        cls.command("dotnet", "build", str(project), "--artifacts-path", str(artifacts),
                    "--disable-build-servers", "-m:1")
        return artifacts / "bin/MigrationProbe/debug/MigrationProbe.dll"

    def invoke(self, lineage, action, probe=None):
        result = self.command("dotnet", str(probe or self.candidate_probe), lineage, action, str(self.port),
                              data=self.password + "\n")
        return json.loads(result.stdout)

    def result(self, value, applied, pending, committed):
        self.assertEqual({"Error": "None", "FailedMigrationId": None, "CleanupUncertain": False,
                          "Applied": applied, "Pending": pending, "Committed": committed}, value)

    def history(self, database):
        return json.loads(self.sql(database, """
            SELECT json_agg(m ORDER BY migration_id) FROM metadata.schema_migrations m;
            """).stdout)

    def verify_runtime(self, lineage):
        database, role, _ = LINEAGES[lineage]
        self.assertEqual({"Runtime": True}, self.invoke(lineage, "runtime"))
        privileges = self.sql(database, f"""
            SELECT has_table_privilege(current_user, '{TABLE}', 'SELECT')
               AND has_table_privilege(current_user, '{TABLE}', 'INSERT')
               AND NOT has_table_privilege(current_user, '{TABLE}', 'UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER')
               AND NOT has_schema_privilege(current_user, 'orchestration', 'CREATE');
            """, role)
        self.assertEqual("t", privileges.stdout.strip())
        self.sql(database, f"SELECT stage FROM {TABLE} WHERE false;", role)
        for sql in (f"UPDATE {TABLE} SET stage=stage WHERE false;",
                    f"DELETE FROM {TABLE} WHERE false;", f"TRUNCATE {TABLE};",
                    "SELECT migration_id FROM metadata.schema_migrations;"):
            denied = self.sql(database, sql, role, expected=None)
            self.assertEqual(3, denied.returncode)
            self.assertIn("42501", denied.stdout)
        other, = (entry[0] for key, entry in LINEAGES.items() if key != lineage)
        denied = self.sql(other, "SELECT 1;", role, expected=None)
        self.assertNotEqual(0, denied.returncode)
        self.assertIn("permission denied for database", denied.stdout)

    def verify_replay(self, lineage, ids):
        database, _, _ = LINEAGES[lineage]
        before = self.history(database)
        self.result(self.invoke(lineage, "validate"), ids, [], [])
        self.result(self.invoke(lineage, "apply"), ids, [], [])
        self.assertEqual(before, self.history(database))
        self.verify_runtime(lineage)


class Fresh(MigrationFixture, unittest.TestCase):
    def fresh(self, lineage):
        _, _, first = LINEAGES[lineage]
        ids = list(range(first, first + 35))
        self.result(self.invoke(lineage, "plan"), [], ids, [])
        self.result(self.invoke(lineage, "apply"), ids, [], ids)
        self.verify_replay(lineage, ids)

    def test_legacy_fresh(self):
        self.fresh("legacy")

    def test_portable_fresh(self):
        self.fresh("portable")


class Upgrade(MigrationFixture, unittest.TestCase):
    @classmethod
    def prepare_databases(cls):
        super().prepare_databases()
        cls.baseline_probe = cls.build_probe(BASE, "baseline")

    def interrupt(self, lineage, database, role, last):
        # SHARE permits boundary reads and blocks the FOREIGN KEY's stronger lock.
        args = [self.tools["psql"], "-X", "-qAt", "-v", "ON_ERROR_STOP=1"]
        child_env = {**self.env, "PGDATABASE": database}
        with subprocess.Popen(args, env=child_env, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                              stderr=subprocess.DEVNULL, text=True) as holder:
            probe = None
            try:
                holder.stdin.write("BEGIN; LOCK TABLE orchestration.draft_publication_intents IN SHARE MODE; SELECT 'locked';\n")
                holder.stdin.flush()
                self.assertTrue(select.select([holder.stdout], [], [], 10)[0])
                self.assertEqual("locked", holder.stdout.readline().strip())
                probe = subprocess.Popen([self.tools["dotnet"], str(self.candidate_probe), lineage, "apply", str(self.port)],
                                         env=self.env, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                         stderr=subprocess.DEVNULL, text=True)
                probe.stdin.write(self.password + "\n")
                probe.stdin.flush()
                deadline = time.monotonic() + 20
                while time.monotonic() < deadline and probe.poll() is None:
                    cancelled = self.sql(database, f"""
                        SELECT pg_cancel_backend(pid) FROM pg_stat_activity
                        WHERE datname=current_database() AND usename='{role}_migrator'
                          AND wait_event_type='Lock'
                          AND ltrim(query) LIKE 'CREATE TABLE {TABLE} (%';
                        """).stdout.strip()
                    if cancelled:
                        self.assertEqual("t", cancelled)
                        break
                    time.sleep(.05)
                else:
                    self.fail("The owned migration never waited inside continuation DDL.")
                stdout, _ = probe.communicate(timeout=15)
                self.assertEqual(0, probe.returncode)
                self.assertEqual({"Error": "Timeout", "FailedMigrationId": last, "CleanupUncertain": False,
                                  "Applied": None, "Pending": None, "Committed": []}, json.loads(stdout))
            finally:
                if probe is not None and probe.poll() is None:
                    probe.terminate()
                    probe.communicate(timeout=10)
                if holder.poll() is None:
                    holder.stdin.write("ROLLBACK;\n\\q\n")
                    holder.stdin.flush()
                    holder.wait(timeout=10)

    def upgrade(self, lineage):
        database, role, first = LINEAGES[lineage]
        last = first + 18  # original interruption remains inside draft-continuation DDL
        prior = list(range(first, last))
        tail = list(range(last, first + 35))
        self.result(self.invoke(lineage, "apply", self.baseline_probe), prior, [], prior)
        old = self.history(database)
        self.result(self.invoke(lineage, "plan"), prior, tail, [])
        self.interrupt(lineage, database, role, last)
        self.assertEqual(old, self.history(database))
        self.assertEqual("t", self.sql(database, f"SELECT to_regclass('{TABLE}') IS NULL;").stdout.strip())
        self.result(self.invoke(lineage, "plan"), prior, tail, [])
        self.result(self.invoke(lineage, "apply"), prior + tail, [], tail)
        self.assertEqual(old, self.history(database)[:len(prior)])
        self.verify_replay(lineage, prior + tail)

    def test_legacy_upgrade_interrupt_and_retry(self):
        self.upgrade("legacy")

    def test_portable_upgrade_interrupt_and_retry(self):
        self.upgrade("portable")


if __name__ == "__main__":
    unittest.main()
