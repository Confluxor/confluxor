"""Verify committed report mutation receipts on both disposable PostgreSQL lineages."""
import hashlib
from pathlib import Path
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[4]
sys.path.insert(0, str(ROOT / "tests/independent/persistence"))
from test_t05_postgresql import DisposablePostgreSqlFixture


class NativeReportReceipts(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/reporting-mutation-receipts"
    project = Path(__file__).with_name("ReportingMutationReceipts.csproj")

    @classmethod
    def prepare_databases(cls):
        cls.create_database("engineering_orchestrator_test", "orchestrator_test_owner",
                            "orchestrator_test_migrator", "orchestrator_test")
        cls.create_database("orchestrix_test", "orchestrix_test_owner", "orchestrix_test_migrator", "orchestrix_test")
        cls.command("dotnet", "build", "-m:1", "-c", "Release", "--nologo", str(cls.project))

    def check_lineage(self, lineage, database):
        result = subprocess.run([self.tools["dotnet"], "run", "--no-build", "-c", "Release",
                                 "--project", str(self.project), "--", "native", lineage, str(self.port)],
                                input=self.password + "\n", capture_output=True, text=True, env=self.env, timeout=120)
        labels = {line for line in result.stdout.splitlines() if line.startswith("PASS ")}
        self.assertEqual(0, result.returncode, f"{lineage} exited {result.returncode} with {len(labels)} distinct checks")
        self.assertEqual(10, len(labels))
        self.assertIn("PASS expired authority rolls back the prepared row at the final database clock", labels)
        self.assertIn("PASS database scheduler revision fences a previously observed receipt", labels)
        digest = hashlib.sha256(b'{"status":"Applied","revision":1}').hexdigest()
        counts = self.sql(database, f"""WITH resolved AS (
            SELECT governance FROM observability.governance_archive
             WHERE governance->>'rule'='19' AND governance->>'outcome'='5'
        ) SELECT (SELECT count(*) FROM resolved), count(*), count(DISTINCT e.event_id)
            FROM resolved r JOIN observability.reporting_events e ON e.event_id::text=r.governance->>'request'
            WHERE e.workspace_id::text=r.governance->>'workspace' AND e.revision=1
              AND r.governance->>'actor'=r.governance->>'recipient'
              AND r.governance->>'actor'=CASE e.kind WHEN 0 THEN e.payload->'signal'->>'actor'
                  WHEN 2 THEN e.payload->>'actor' END AND r.governance->>'artifactDigest'='{digest}'""").stdout.strip()
        self.assertEqual("2|2|2", counts, "expected one confirmed disclosure for each exact stored operation")

    def test_legacy_committed_report_receipts(self):
        self.check_lineage("legacy", "engineering_orchestrator_test")

    def test_portable_committed_report_receipts(self):
        self.check_lineage("portable", "orchestrix_test")


if __name__ == "__main__":
    unittest.main()
