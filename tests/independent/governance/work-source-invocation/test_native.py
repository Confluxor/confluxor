"""Exercise source invocation authority with both existing disposable PostgreSQL lineages."""
from pathlib import Path
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[4]
sys.path.insert(0, str(ROOT / "tests/independent/persistence"))
from test_t05_postgresql import DisposablePostgreSqlFixture


class NativeWorkSourceInvocation(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/work-source-invocation"
    project = Path(__file__).with_name("SourceInvocation.csproj")

    @classmethod
    def prepare_databases(cls):
        cls.create_database("engineering_orchestrator_test", "orchestrator_test_owner",
                            "orchestrator_test_migrator", "orchestrator_test")
        cls.create_database("orchestrix_test", "orchestrix_test_owner", "orchestrix_test_migrator", "orchestrix_test")
        cls.command("dotnet", "build", "-m:1", "--nologo", str(cls.project))

    def check_lineage(self, lineage):
        run = subprocess.run([self.tools["dotnet"], "run", "--no-build", "--project", str(self.project),
                              "--", "native", lineage, str(self.port)], input=self.password + "\n", env=self.env,
                             capture_output=True, text=True, timeout=120)
        self.assertEqual(0, run.returncode, f"{lineage} failed after {run.stdout.count('PASS ')} checks")
        self.assertIn("Work source invocation checks: 12 passed, 0 failed, 0 skipped.", run.stdout)

    def test_legacy_work_source_invocation(self):
        self.check_lineage("legacy")

    def test_portable_work_source_invocation(self):
        self.check_lineage("portable")


if __name__ == "__main__":
    unittest.main()
