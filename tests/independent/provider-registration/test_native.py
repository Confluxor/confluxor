"""Select real signed stock catalogs using both existing disposable generation ledgers."""
from pathlib import Path
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "tests/independent/persistence"))
from test_t05_postgresql import DisposablePostgreSqlFixture


class NativeProviderRegistration(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06-1/provider-registration"
    project = Path(__file__).with_name("Registration.csproj")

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
        self.assertIn("Provider registration checks: 20 passed, 0 failed, 0 skipped.", run.stdout)
        history = self.sql(database, "SELECT string_agg(action::text,',' ORDER BY version) FROM orchestration.engineering_generation").stdout.strip()
        self.assertEqual("1,2,1,2,1,2", history, "canonical ledger must contain one declaration and one activation per qualification change")
        durable = self.sql(database, """SELECT count(*) FROM orchestration.engineering_generation e
            JOIN observability.governance_archive a ON a.governance->>'request'=e.operation_id::text
              AND a.governance->>'deployment'=e.deployment_id::text AND a.governance->>'actor'=e.actor_id::text
              AND a.governance->>'outcome'='6' AND a.governance->>'rule'='23' AND length(a.governance->>'artifactDigest')=64""").stdout.strip()
        self.assertEqual("6", durable, "operation evidence must be durable in the same generation ledger")

    def test_legacy_provider_registration_lifecycle(self):
        self.check_lineage("legacy", "engineering_orchestrator_test")

    def test_portable_provider_registration_lifecycle(self):
        self.check_lineage("portable", "orchestrix_test")


if __name__ == "__main__":
    unittest.main()
