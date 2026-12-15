"""Verify that failure to persist a real draft claim prevents both external effects."""
import re
import unittest

import test_v06_pilot_postgresql as pilot


class GovernanceEffect(pilot.IntegratedPilot):
    log_directory = "v06/governance-effect"
    injected = False

    def api(self, method, path, body=None, subject="owner", *, wait_for_publication=False):
        match = re.search(r"/([A-F0-9]{64})/publish$", path)
        if (method == "POST" and subject == "owner" and match and
                match[1] != "A" * 64 and not self.injected):
            self.injected = True
            constraint = "fixture_deny_publication_claim"
            self.sql("orchestrix_test", f"""ALTER TABLE observability.governance_archive ADD CONSTRAINT {constraint}
                CHECK (kind <> 'draft-publication' OR state <> 0)""")
            try:
                status, _ = super().api(method, path, body, subject)
                self.assertIn(status, (500, 503))
                self.assertEqual([], list(self.remote.iterdir()))
                self.assertEqual("0", self.sql("orchestrix_test", f"""SELECT count(*) FROM
                    orchestration.draft_publication_events WHERE digest='{match[1]}'""").stdout.strip())
            finally:
                self.sql("orchestrix_test", f"ALTER TABLE observability.governance_archive DROP CONSTRAINT {constraint}")
        return super().api(method, path, body, subject, wait_for_publication=wait_for_publication)

    def test_governance_effect(self):
        db = "orchestrix_test"
        grant = "7a9b7700-a303-4b61-a581-e6d000000004"
        self.sql(db, f"""INSERT INTO observability.guardrail_exception_events
            VALUES ('{grant}','{grant}','{grant}','fixture-diagnostic','read-diagnostic',1,2,
                    '{grant}',repeat('a',64),now()-interval '2 minutes',now()-interval '1 minute')""")
        super().test_integrated_pilot()
        self.assertEqual("1", self.sql(db, f"""SELECT count(*) FROM observability.guardrail_exception_events
            WHERE grant_id='{grant}' AND kind=5""").stdout.strip())
        self.assertTrue(self.injected)
        run = self.build.rsplit("/", 1)[-1]
        states = self.sql("orchestrix_test", f"""SELECT DISTINCT state FROM observability.governance_archive
            WHERE kind='draft-publication' AND run_id='{run}' ORDER BY state""").stdout.split()
        self.assertTrue({"0", "1", "4", "5", "7"}.issubset(states), states)


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([GovernanceEffect("test_governance_effect")])
