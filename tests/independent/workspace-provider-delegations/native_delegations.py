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
        if run.returncode != 0:
            raise self.native_driver_failure(run, lineage)
        self.assertIn("PASS canonical member withdrawal denies previously issued read", labels)
        self.assertIn("PASS competing native exact commands append a single grant", labels)
        self.assertIn("PASS native persisted policy refuses unauthorized funding, fallback and substituted model before admission", labels)
        self.assertIn("PASS native workspace revision withdraws prepared model before stock provider handoff", labels)
        self.assertIn("PASS native withdrawn delegation fences selected incident bytes at handoff", labels)
        self.assertEqual("3", self.sql(database, """SELECT count(*) FROM orchestration.workspace_provider_read_delegations d
            WHERE d.active = (d.revision IN (1,3)) AND EXISTS (
                SELECT FROM observability.operational_events e WHERE e.kind='security-decision'
                AND e.governance->>'request'=d.operation_id::text AND e.governance->>'actor'=d.actor_id::text
                AND e.governance->>'recipient'=d.principal_id::text AND e.governance->>'workspace'=d.workspace_id::text
                AND e.governance->>'outcome'='6' AND e.governance->>'rule'='16')""").stdout.strip())


        self.assertEqual("2", self.sql(database, """
            SELECT count(*) FROM orchestration.workspace_routing_policy_limits limits
            JOIN orchestration.workspace_provider_policy_events policy USING (workspace_id,revision)
            WHERE limits.explicit_limit AND limits.maximum_fallbacks=0 AND limits.funding_classes=ARRAY['Local']
            AND limits.model_refs=ARRAY[CASE limits.revision WHEN 1 THEN repeat('a',64) WHEN 2 THEN repeat('b',64) END]
            AND EXISTS (SELECT FROM observability.operational_events e WHERE e.kind='security-decision'
              AND e.governance->>'request'=policy.operation_id::text AND e.governance->>'actor'=policy.actor_id::text
              AND e.governance->>'rule'='16' AND e.governance->>'outcome'='6')
            """).stdout.strip(), "both scoped routing versions retain canonical changes with exact actor")
        self.assertEqual("2", self.sql(database, """
            SELECT count(*) FROM orchestration.workspace_governance_delegations d
            WHERE d.policy_version=1 AND d.active=(d.revision=1)
            AND EXISTS (SELECT FROM observability.operational_events e WHERE e.kind='security-decision'
              AND e.governance->>'request'=d.operation_id::text AND e.governance->>'actor'=d.actor_id::text
              AND e.governance->>'recipient'=d.principal_id::text AND e.governance->>'workspace'=d.workspace_id::text
              AND e.governance->>'outcome'='6' AND e.governance->>'rule'='18')
            """).stdout.strip(), "delegation grant and withdrawal each retain one exact audit receipt")

    def test_legacy_workspace_delegation(self):
        self.check_lineage("legacy", "engineering_orchestrator_test")

    def test_portable_workspace_delegation(self):
        self.check_lineage("portable", "orchestrix_test")


if __name__ == "__main__":
    unittest.main()
