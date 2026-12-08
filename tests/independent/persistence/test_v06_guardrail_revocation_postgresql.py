"""Prove early restoration and fresh grants using the real append-only journal."""
import unittest

import test_v06_governance_postgresql as retention


class GuardrailRevocation(retention.GovernanceRetention):
    log_directory = "v06/guardrail-revocation"

    def test_early_restoration(self):
        project = retention.ROOT / "tests/independent/persistence/V06GuardrailRevocation"
        self.command("dotnet", "build", str(project), "--disable-build-servers", "-m:1")
        output = self.command("dotnet", str(project / "bin/Debug/net10.0/V06GuardrailRevocation.dll"),
                              str(self.port), data=self.password + "\n")
        self.assertIn("PASS exact early restoration", output.stdout)
        counts = self.sql("orchestrix_test", """
            SELECT count(*), count(*) FILTER (WHERE request_id=grant_id AND recorded_at<expires_at)
            FROM observability.guardrail_exception_events WHERE kind=5
            """).stdout.strip()
        self.assertEqual("1|1", counts)


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([GuardrailRevocation("test_early_restoration")])
