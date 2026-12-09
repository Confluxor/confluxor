"""Run the actual workspace creation workflow against both disposable PostgreSQL lineages."""
from pathlib import Path
import subprocess
import sys
import unittest

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "tests/independent/persistence"))
from test_t05_postgresql import DisposablePostgreSqlFixture


class NativeTeamWorkspace(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/team-workspace-creation"
    project = Path(__file__).with_name("TeamWorkspaceCreationChecks.csproj")

    @classmethod
    def prepare_databases(cls):
        cls.create_database("engineering_orchestrator_test", "orchestrator_test_owner",
                            "orchestrator_test_migrator", "orchestrator_test")
        cls.create_database("orchestrix_test", "orchestrix_test_owner", "orchestrix_test_migrator", "orchestrix_test")
        cls.command("dotnet", "build", "-m:1", "-c", "Release", "--nologo", str(cls.project))

    def verify_lineage(self, lineage, database):
        run = subprocess.run([self.tools["dotnet"], "run", "--no-build", "-c", "Release",
                              "--project", str(self.project), "--", "native", lineage, str(self.port)],
                             input=self.password + "\n", capture_output=True, text=True, env=self.env, timeout=180)
        labels = [line for line in run.stdout.splitlines() if line.startswith("PASS ")]
        self.assertEqual(0, run.returncode, f"{lineage} exited {run.returncode} after {len(labels)} checks")
        self.assertIn("PASS simultaneous exact commands create once", labels)
        self.assertIn("PASS withdrawal after staging rolls back owner, name, receipt and effect evidence", labels)
        self.assertIn("PASS a new persistence instance replays the original committed receipt", labels)
        self.assertEqual("1", self.sql(database, """SELECT count(*) FROM orchestration.team_workspace_creation c
            JOIN orchestration.workspace_name_events n ON n.workspace_id=c.workspace_id AND n.actor_id=c.actor_id
             AND n.operation_id=c.operation_id AND n.revision=1 WHERE n.display_name='Team reference'""").stdout.strip())

    def test_legacy_team_workspace(self):
        self.verify_lineage("legacy", "engineering_orchestrator_test")

    def test_portable_team_workspace(self):
        self.verify_lineage("portable", "orchestrix_test")


if __name__ == "__main__":
    unittest.main()
