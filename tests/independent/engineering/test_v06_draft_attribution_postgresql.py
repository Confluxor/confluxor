"""Exercise review and stale/committed approval attribution on a prepared candidate."""
import json
import re
import unittest

import test_v06_clients_postgresql as clients


class DraftAttribution(clients.IntegratedClients):
    log_directory = "v06/draft-attribution"

    def api(self, method, path, body=None, subject="owner"):
        if method == "GET" and path.endswith("/candidate/publication"):
            self.review_path = path
        return super().api(method, path, body, subject)

    def test_draft_attribution(self):
        # The existing installed journey prepares the exact candidate and submits its approval.
        super().test_shared_run_across_restart()
        status, preview = self.api("GET", self.review_path)
        self.assertEqual(200, status)
        self.assertEqual(409, self.api("POST", self.review_path + "/" + "F" * 64 + "/approve")[0])
        run = re.search(r"/runs/([^/]+)/", self.review_path)[1]
        result = self.sql("orchestrix_test", f"""SELECT governance::text FROM observability.governance_archive
            WHERE run_id='{run}' AND governance->>'rule' IN ('3','4') ORDER BY sequence""").stdout
        events = [json.loads(row) for row in result.splitlines()]
        self.assertTrue({(3, 1), (4, 1), (4, 3)}.issubset({(row["rule"], row["outcome"]) for row in events}))
        for row in events:
            self.assertEqual(self.owner, row["actor"])
            self.assertEqual(preview["digest"], row["artifactDigest"])
            self.assertEqual(preview["manifest"]["policyDigest"], row["policyDigest"])
        self.assertEqual(len(events), len({row["request"] for row in events}))


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([DraftAttribution("test_draft_attribution")])
