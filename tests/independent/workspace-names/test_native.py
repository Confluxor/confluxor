"""Run both workspace naming drivers on a fixture-owned PostgreSQL 17 cluster."""
from pathlib import Path
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "tests/independent/persistence"))
from test_t05_postgresql import DisposablePostgreSqlFixture


class NativeWorkspaceNames(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/workspace-names"
    project = ROOT / "tests/independent/workspace-names/WorkspaceNames.csproj"

    @classmethod
    def prepare_databases(cls):
        cls.create_database("engineering_orchestrator_test", "orchestrator_test_owner",
                            "orchestrator_test_migrator", "orchestrator_test")
        cls.create_database("orchestrix_test", "orchestrix_test_owner", "orchestrix_test_migrator", "orchestrix_test")
        cls.command("dotnet", "build", "-m:1", "--nologo", str(cls.project))

    def run_lineage(self, lineage):
        result = subprocess.run([self.tools["dotnet"], "run", "--no-build", "--project", str(self.project),
                                 "--", "native", lineage, str(self.port)],
                                input=self.password + "\n", env=self.env, text=True, capture_output=True, timeout=900)
        self.assertEqual(0, result.returncode, f"{lineage} driver failed after {result.stdout.count('PASS ')} checks")
        self.assertIn("Native workspace name driver checks: 20 passed, 0 failed, 0 skipped.", result.stdout)

    def test_legacy_workspace_names(self):
        self.run_lineage("legacy")

    def test_portable_workspace_names(self):
        self.run_lineage("portable")


if __name__ == "__main__":
    unittest.main()
