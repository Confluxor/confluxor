"""Verify reporting source invalidation and delivery serialization with both existing disposable PostgreSQL lineages."""
from pathlib import Path
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[4]
sys.path.insert(0, str(ROOT / "tests/independent/persistence"))
from test_t05_postgresql import DisposablePostgreSqlFixture


class NativeReportingReads(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/reporting-read-authority"
    project = Path(__file__).with_name("ReportingReadAuthority.csproj")

    @classmethod
    def prepare_databases(cls):
        cls.create_database("engineering_orchestrator_test", "orchestrator_test_owner",
                            "orchestrator_test_migrator", "orchestrator_test")
        cls.create_database("orchestrix_test", "orchestrix_test_owner", "orchestrix_test_migrator", "orchestrix_test")
        cls.command("dotnet", "build", "-m:1", "--nologo", str(cls.project))

    def check_lineage(self, lineage, database):
        run = subprocess.run([self.tools["dotnet"], "run", "--no-build", "--project", str(self.project),
                              "--", "native", lineage, str(self.port)], input=self.password + "\n", env=self.env,
                             capture_output=True, text=True, timeout=120)
        self.assertEqual(0, run.returncode, f"{lineage} failed after {run.stdout.count('PASS ')} checks")
        self.assertIn(f"Reporting native {lineage}: 12 passed.", run.stdout)
        audit = self.sql(database, """SELECT count(*) FROM observability.governance_archive
            WHERE governance->>'actor'=governance->>'recipient'
              AND governance->>'outcome'='5' AND governance->>'artifactDigest'=
                  '97b0560280ed60a5a1eaa1bc45492543c8a986ad5a25b468c427eb83c3e88191'""").stdout.strip()
        self.assertEqual("1", audit, "missing resolved evidence for the only successfully disclosed report")

    def test_legacy_reporting_source_withdrawal(self):
        self.check_lineage("legacy", "engineering_orchestrator_test")

    def test_portable_reporting_source_withdrawal(self):
        self.check_lineage("portable", "orchestrix_test")


if __name__ == "__main__":
    unittest.main()
