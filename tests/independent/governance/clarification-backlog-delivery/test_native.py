"""Exercise scheduler resource delivery with both existing disposable PostgreSQL lineages."""
from pathlib import Path
import re
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[4]
sys.path.insert(0, str(ROOT / "tests/independent/persistence"))
from test_t05_postgresql import DisposablePostgreSqlFixture


class NativeWorkspaceResourceDelivery(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/clarification-backlog-delivery"
    project = Path(__file__).with_name("WorkspaceReads.csproj")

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
        self.assertIn("Clarification and backlog delivery checks: 17 passed, 0 failed, 0 skipped.", run.stdout)
        digests = re.findall(r"^FIXTURE_RESPONSE_SHA256 ([0-9a-f]{64})$", run.stdout, re.MULTILINE)
        self.assertEqual(1, len(digests), "fixture did not seal the positive clarification response")
        recorded = self.sql(database, f"""SELECT count(DISTINCT governance->>'outcome') FROM observability.governance_archive
            WHERE governance->>'outcome' IN ('4','5') AND governance->>'recipient'=governance->>'actor'
              AND governance->>'artifactDigest'='{digests[0]}'""").stdout.strip()
        self.assertEqual("2", recorded, "missing durable intent or resolved handoff for exact sealed response")

    def test_legacy_clarification_and_backlog_delivery(self):
        self.check_lineage("legacy", "engineering_orchestrator_test")

    def test_portable_clarification_and_backlog_delivery(self):
        self.check_lineage("portable", "orchestrix_test")


if __name__ == "__main__":
    unittest.main()
