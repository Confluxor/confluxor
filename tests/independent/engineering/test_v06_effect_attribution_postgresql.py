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
        status, _ = self.api("POST", source + "/sync" + query, subject="admin")
        if status != 200:
            raise self.http_failure("source-sync", 200, status)
        version = self.api("GET", source + query, subject="admin")[1]["version"]
        self.assertEqual(204, self.api("PUT", source + "/mapping" + query +
                                      f"&account=17&verifiedPrincipal={self.owner}&version={version}", subject="admin")[0])
        self.task = next(task["id"] for task in self.api("GET", workspace + "/backlog")[1]
                         if task["source"]["connection"] == self.pilot_connection)
        self.stop()
        clients.IntegratedClients.test_shared_run_across_restart(self)
        review_path = self.build + "/candidate/publication"
        try:
            review = self.api("GET", review_path)[1]
        except TimeoutError:
            raise TimeoutError("Publication manifest response timed out.") from None
        path = review_path + "/" + review["digest"]
        try:
            publication_status = self.api("POST", path + "/publish", wait_for_publication=True)[0]
        except TimeoutError:
            raise TimeoutError("Publication attempt response timed out.") from None
        self.assertEqual(503, publication_status)
        self.stop()
        self.start_worker()
        try:
            reconciliation_status = self.api("POST", path + "/reconcile")[0]
        except TimeoutError:
            raise TimeoutError("Publication reconciliation response timed out.") from None
        self.assertEqual(200, reconciliation_status)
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

        def request(stage, rule, outcome):
            matching = [event for event in events if event["stage"] == stage
                        and event["attribution"]["rule"] == rule
                        and event["attribution"]["outcome"] == outcome]
            self.assertEqual(1, len(matching),
                             f"Expected one governance row for stage {stage}, rule {rule}, outcome {outcome}.")
            return matching[0]["attribution"]["request"]

        publication = request(10, 5, 1)
        self.assertEqual(publication, request(None, 5, 1))  # Atomic claim.
        self.assertEqual(publication, request(4, 5, 4))     # Unknown acknowledgement.
        reconciliation = request(5, 6, 1)
        self.assertEqual(reconciliation, request(7, 6, 5))   # Atomic resolution with the receipt.
        self.assertNotEqual(publication, reconciliation)
        replay = request(7, 6, 7)  # Existing receipt, with an independent request identity.
        self.assertNotIn(replay, (publication, reconciliation))
        self.assertCountEqual([(10, 5, 1), (None, 5, 1), (4, 5, 4), (5, 6, 1), (7, 6, 5), (7, 6, 7)],
                              [(event["stage"], event["attribution"]["rule"], event["attribution"]["outcome"])
                               for event in events])


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([EffectAttribution("test_effect_attribution")])
