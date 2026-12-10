"""Exercise exact exception-grant disclosure through PostgreSQL, HTTP and the CLI."""
import unittest

import test_v06_governance_postgresql as retention


class GuardrailHistory(retention.GovernanceRetention):
    log_directory = "v07/guardrail-history"

    @classmethod
    def prepare_databases(cls):
        super().prepare_databases()
        project = retention.ROOT / "tests/independent/persistence/V07GuardrailHistory/V07GuardrailHistory.csproj"
        cls.command("dotnet", "build", str(project), "--disable-build-servers", "-m:1")
        cls.driver = project.parent / "bin/Debug/net10.0/Confluxor.Workflows.Tests.dll"

    def test_portable_history(self):
        self.exercise("portable")

    def test_legacy_history(self):
        self.exercise("legacy")

    def exercise(self, lineage):
        result = self.command("dotnet", str(self.driver), str(self.port), str(self.root / (lineage + ".revocations")),
                              lineage, data=self.password + "\n")
        self.assertIn("PASS privileged history SQL, HTTP, CLI parity, ordering and redaction", result.stdout)
        self.assertIn("PASS cross-tenant, ordinary credential, owner freshness, membership and identity withdrawal", result.stdout)


def load_tests(loader, tests, pattern):
    return unittest.TestSuite(GuardrailHistory(name) for name in ("test_legacy_history", "test_portable_history"))
