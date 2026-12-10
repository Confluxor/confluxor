"""Qualify the new exception lifecycle in isolated PostgreSQL databases."""
from pathlib import Path
import sys
import unittest

ROOT = Path(__file__).resolve().parents[4]
sys.path.insert(0, str(ROOT / "tests/independent/persistence"))
from test_t05_postgresql import DisposablePostgreSqlFixture


class ExceptionNative(DisposablePostgreSqlFixture, unittest.TestCase):
    log_directory = "v06/operation-exception"

    @classmethod
    def prepare_databases(cls):
        project = Path(__file__).with_name("StrictTransportChecks.csproj")
        output = cls.root / "exception"
        cls.command("dotnet", "build", str(project), "--disable-build-servers", "-m:1", "-o", str(output))
        cls.dll = output / "Orchestrix.Workflows.Tests.dll"
        for lineage, database, role in (("legacy", "engineering_orchestrator_test", "orchestrator_test"),
                                        ("portable", "orchestrix_test", "orchestrix_test")):
            cls.create_database(database, role + "_owner", role + "_migrator", role)
            cls.invoke("migrate", lineage)

    @classmethod
    def invoke(cls, phase, lineage):
        return cls.command("dotnet", str(cls.dll), "--native-exception", phase, lineage, str(cls.port),
                           str(cls.root / (lineage + "-registry.json")), data=cls.password + "\n", lineage=lineage)

    def test_legacy(self):
        self.exercise("legacy", "engineering_orchestrator_test", "orchestrator_test")

    def test_portable(self):
        self.exercise("portable", "orchestrix_test", "orchestrix_test")

    def exercise(self, lineage, database, role):
        normal = self.invoke("lifecycle", lineage)
        self.assertIn("PASS synthetic exception authority, restoration, replay and observation", normal.stdout)
        self.sql(database, f"SET ROLE {role}_owner; REVOKE INSERT ON observability.guardrail_exception_events FROM {role}")
        try:
            unavailable = self.invoke("journal-refusal", lineage)
            self.assertIn("PASS synthetic exception journal refusal", unavailable.stdout)
        finally:
            self.sql(database, f"SET ROLE {role}_owner; GRANT INSERT ON observability.guardrail_exception_events TO {role}")
        self.assertEqual("1|1", self.sql(database, """
            SELECT count(*) FILTER (WHERE kind=3), count(*) FILTER (WHERE kind=5)
            FROM observability.guardrail_exception_events WHERE rule_id='synthetic-exception';
            """).stdout.strip())


if __name__ == "__main__":
    unittest.main(verbosity=2)
