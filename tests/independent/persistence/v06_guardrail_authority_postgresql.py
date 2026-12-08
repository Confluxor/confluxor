"""Run bounded, independent synthetic restoration checks without altering legacy oracles."""
import re
import unittest

import test_v06_governance_postgresql as retention


class GuardrailAuthority(retention.GovernanceRetention):
    log_directory = "v06/guardrail-authority"

    @classmethod
    def prepare_databases(cls):
        super().prepare_databases()
        project = retention.ROOT / "tests/independent/persistence/V06GuardrailAuthority"
        cls.command("dotnet", "build", str(project), "--disable-build-servers", "-m:1")
        cls.driver = project / "bin/Debug/net10.0/V06GuardrailAuthority.dll"

    def exercise(self, database, lineage):
        state = self.root / f"guardrail-{lineage}.json"

        def run(phase):
            result = self.command("dotnet", str(self.driver), phase, lineage, str(self.port), str(state),
                                  data=self.password + "\n", expected=None)
            for line in result.stdout.splitlines():
                if re.fullmatch(
                    r"guardrail-native (?:phase=(?:restore|restart|journal-refusal|expiry) "
                    r"(?:outcome=passed|category=invalid-state|category=persistence "
                    r"sqlstate=(?:23514|42501|40001|40P01|unreported) commit=(?:uncertain|rollback))"
                    r"|invariant=(?:cancel-before-transaction category=cancelled commit=not-attempted"
                    r"|mandatory-journal-denied category=(?:persistence sqlstate=42501 commit=rollback"
                    r"|checkout sqlstate=unreported commit=not-attempted)))", line
                ):
                    print(line, flush=True)
            self.assertEqual(0, result.returncode)
            self.assertIn(f"guardrail-native phase={phase} outcome=passed", result.stdout)

        login, _ = self.configs[database]
        run("restore")
        type(self).stop_database()
        type(self).start()
        self.sql(database, f"SET ROLE {login}_owner; REVOKE INSERT ON "
                 f"observability.guardrail_exception_events FROM {login}")
        try:
            run("journal-refusal")
        finally:
            self.sql(database, f"SET ROLE {login}_owner; GRANT INSERT ON "
                     f"observability.guardrail_exception_events TO {login}")
        run("restart")
        run("expiry")
        events = self.sql(database, """
            SELECT count(*) FILTER (WHERE recorded_at<expires_at), count(*)
            FROM observability.guardrail_exception_events WHERE kind=5 AND request_id=grant_id
            """).stdout.strip()
        self.assertEqual("1|2", events)
        denials = self.sql(database, """
            SELECT count(*)
            FROM observability.governance_archive AS archived
            JOIN observability.guardrail_exception_events AS event
              ON (archived.governance->>'request')::uuid=event.grant_id AND event.kind=5
            WHERE archived.kind='security-decision' AND (archived.governance->>'before')::int=6
            """).stdout.strip()
        # Seven denied requests reused the successful restoration key after its first denial.
        self.assertEqual(7, int(denials))

    def test_legacy_restoration(self):
        self.exercise("engineering_orchestrator_test", "legacy")

    def test_portable_restoration(self):
        self.exercise("orchestrix_test", "portable")


def load_tests(loader, tests, pattern):
    return unittest.TestSuite(GuardrailAuthority(name) for name in
                              ("test_legacy_restoration", "test_portable_restoration"))
