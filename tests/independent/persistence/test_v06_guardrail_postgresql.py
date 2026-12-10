"""Run the production exception endpoint with a fixture-only diagnostic policy and native storage."""
import time
import unittest

import test_v06_governance_postgresql as retention


class GuardrailLifecycle(retention.GovernanceRetention):
    log_directory = "v06/guardrail-exceptions"

    @classmethod
    def prepare_databases(cls):
        super().prepare_databases()
        project = retention.ROOT / "tests/independent/persistence/V06Guardrail"
        cls.command("dotnet", "build", str(project / "V06Guardrail.csproj"),
                    "--disable-build-servers", "-m:1")
        cls.driver = project / "bin/Debug/net10.0/Orchestrix.Workflows.Tests.dll"

    def test_privileged_exception_lifecycle(self):
        def run(stage):
            output = self.command("dotnet", str(self.driver), stage, str(self.port),
                                  str(self.root / "synthetic-state.json"), data=self.password + "\n")
            self.assertIn("PASS guardrail " + stage, output.stdout)

        db = "orchestrix_test"
        run("activate")
        self.sql(db, "SET ROLE orchestrix_test_owner; REVOKE INSERT ON "
                 "observability.guardrail_exception_events FROM orchestrix_test")
        try:
            run("journal-unavailable")
        finally:
            self.sql(db, "SET ROLE orchestrix_test_owner; GRANT INSERT ON "
                     "observability.guardrail_exception_events TO orchestrix_test")
        run("restart")
        time.sleep(31)
        run("expired")
        counts = self.sql(db, """
            SELECT kind, count(*) FROM observability.guardrail_exception_events
            GROUP BY kind ORDER BY kind
            """).stdout.splitlines()
        self.assertEqual(["1|1", "2|1", "3|2", "4|4", "5|1"], counts)
        login, _ = self.configs[db]
        for verb in ("DELETE FROM", "TRUNCATE"):
            result = self.sql(db, f"{verb} observability.guardrail_exception_events", login, expected=None)
            self.assertNotEqual(0, result.returncode)
            self.assertIn("42501", result.stdout)


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([GuardrailLifecycle("test_privileged_exception_lifecycle")])
