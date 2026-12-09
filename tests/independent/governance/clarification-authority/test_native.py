"""Exercise clarification transaction rollback through the original disposable PostgreSQL fixture."""
import pathlib
import subprocess
import sys
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[4]
sys.path.insert(0, str(ROOT / "tests/independent/persistence"))
from test_t05_postgresql import DisposablePostgreSqlFixture


class NativeClarificationAuthority(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/clarification-authority"
    project = pathlib.Path(__file__).with_name("Clarification.csproj")

    @classmethod
    def prepare_databases(cls):
        cls.create_database("engineering_orchestrator_test", "orchestrator_test_owner",
                            "orchestrator_test_migrator", "orchestrator_test")
        cls.create_database("orchestrix_test", "orchestrix_test_owner", "orchestrix_test_migrator", "orchestrix_test")
        cls.command("dotnet", "build", "-m:1", "--nologo", str(cls.project))

    def run_lineage(self, lineage):
        run = subprocess.run([self.tools["dotnet"], "run", "--no-build", "--project", str(self.project),
                              "--", "native", lineage, str(self.port)], input=self.password+"\n",
                             env=self.env, capture_output=True, text=True, timeout=600)
        self.assertEqual(run.returncode, 0, f"{lineage} failed after {run.stdout.count('PASS ')} completed checks")
        self.assertIn("Clarification authority checks: 17 passed, 0 failed, 0 skipped.", run.stdout)

    def test_legacy(self):
        self.run_lineage("legacy")

    def test_portable(self):
        self.run_lineage("portable")


if __name__ == "__main__":
    unittest.main()
