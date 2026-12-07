"""Correlate newly attributed draft claims and reconciliation through the installed adapter."""
import json
import unittest

import test_v06_clients_postgresql as clients
import test_v06_pilot_postgresql as pilot


class EffectAttribution(pilot.IntegratedPilot):
    log_directory = "v06/effect-attribution"

    def test_effect_attribution(self):
        self.start_worker()
        workspace = f"/api/v1/workspaces/{self.workspace}"
        source = f"{workspace}/work-sources/{self.pilot_connection}"
        query = "?container=team/release"
        self.assertEqual(200, self.api("POST", source + "/sync" + query, subject="admin")[0])
        version = self.api("GET", source + query, subject="admin")[1]["version"]
        self.assertEqual(204, self.api("PUT", source + "/mapping" + query +
                                      f"&account=17&verifiedPrincipal={self.owner}&version={version}", subject="admin")[0])
        self.task = next(task["id"] for task in self.api("GET", workspace + "/backlog")[1]
                         if task["source"]["connection"] == self.pilot_connection)
        self.stop()
        clients.IntegratedClients.test_shared_run_across_restart(self)
        review_path = self.build + "/candidate/publication"
        review = self.api("GET", review_path)[1]
        path = review_path + "/" + review["digest"]
        self.assertEqual(503, self.api("POST", path + "/publish")[0])
        self.stop()
        self.start_worker()
        self.assertEqual(200, self.api("POST", path + "/reconcile")[0])

        run = self.build.rsplit("/", 1)[-1]
        result = self.sql("orchestrix_test", f"""SELECT jsonb_build_object('stage',state,'attribution',governance)::text
            FROM observability.governance_archive WHERE run_id='{run}' AND governance->>'rule' IN ('5','6')
            ORDER BY sequence""").stdout
        events = [json.loads(row) for row in result.splitlines()]
        for event in events:
            row = event["attribution"]
            self.assertEqual((row["actor"], row["artifactDigest"], row["policyDigest"]),
                             (self.owner, review["digest"], review["manifest"]["policyDigest"]))

        def request(stage, rule):
            (event,) = [event for event in events if event["stage"] == stage and event["attribution"]["rule"] == rule]
            return event["attribution"]["request"]

        self.assertEqual(request(10, 5), request(None, 5))  # Publication request and atomic claim.
        self.assertEqual(request(10, 5), request(4, 5))    # Unknown acknowledgement for that request.
        self.assertEqual(request(5, 6), request(7, 6))     # Reconciliation request and outcome.
        self.assertNotEqual(request(10, 5), request(5, 6))


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([EffectAttribution("test_effect_attribution")])
