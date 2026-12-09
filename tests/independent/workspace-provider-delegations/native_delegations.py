"""Run the actual recipient delegation lifecycle against both disposable PostgreSQL lineages."""
from pathlib import Path
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "tests/independent/persistence"))
from test_t05_postgresql import DisposablePostgreSqlFixture


class NativeDelegatedWorkspace(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/workspace-provider-delegations"
    project = Path(__file__).with_name("WorkspaceProviderDelegationChecks.csproj")

    @classmethod
    def prepare_databases(cls):
        cls.create_database("engineering_orchestrator_test", "orchestrator_test_owner",
                            "orchestrator_test_migrator", "orchestrator_test")
        cls.create_database("orchestrix_test", "orchestrix_test_owner", "orchestrix_test_migrator", "orchestrix_test")
        cls.command("dotnet", "build", "-m:1", "-c", "Release", "--nologo", str(cls.project))

    def check_lineage(self, lineage, database):
        run = subprocess.run([self.tools["dotnet"], "run", "--no-build", "-c", "Release",
                              "--project", str(self.project), "--", "native", lineage, str(self.port)],
                             input=self.password + "\n", capture_output=True, text=True, env=self.env, timeout=180)
        labels = [line for line in run.stdout.splitlines() if line.startswith("PASS ")]
        self.assertEqual(0, run.returncode, f"{lineage} exited {run.returncode} after {len(labels)} checks")
        self.assertIn("PASS canonical member withdrawal denies previously issued read", labels)
        self.assertIn("PASS competing native exact commands append a single grant", labels)
        self.assertEqual("3", self.sql(database, """SELECT count(*) FROM orchestration.workspace_provider_read_delegations d
            WHERE d.active = (d.revision IN (1,3)) AND EXISTS (
                SELECT FROM observability.operational_events e WHERE e.kind='security-decision'
                AND e.governance->>'request'=d.operation_id::text AND e.governance->>'actor'=d.actor_id::text
                AND e.governance->>'recipient'=d.principal_id::text AND e.governance->>'workspace'=d.workspace_id::text
                AND e.governance->>'outcome'='6' AND e.governance->>'rule'='16')""").stdout.strip())

    def test_legacy_workspace_delegation(self):
        self.check_lineage("legacy", "engineering_orchestrator_test")

    def test_portable_workspace_delegation(self):
        self.check_lineage("portable", "orchestrix_test")


if __name__ == "__main__":
    unittest.main()
