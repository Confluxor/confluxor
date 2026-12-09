"""Compare installed HTTP publication receipt bytes with the independent durable governance record."""
import hashlib
import http.client
import json
from pathlib import Path
import sys
import unittest
import uuid

ROOT = Path(__file__).resolve().parents[4]
sys.path.insert(0, str(ROOT / "tests/independent/engineering"))
from test_v06_pilot_postgresql import IntegratedPilot


class InstalledPublishedReceipt(IntegratedPilot):
    log_directory = "v06/installed-published-draft-receipt"

    def test_committed_publication_response(self):
        self.test_integrated_pilot()
        route = self.build + "/candidate/publication"
        digest = self.api("GET", route)[1]["digest"]
        self.assertRegex(digest, r"^[A-F0-9]{64}$")
        workspace, reviewer = uuid.UUID(str(self.workspace)), uuid.UUID(str(self.owner))
        remote = self.remote / "pull.json"
        before = hashlib.sha256(remote.read_bytes()).hexdigest()
        path = route + "/" + digest + "/reconcile"
        connection = http.client.HTTPSConnection("127.0.0.1", self.web_port, context=self.tls, timeout=6)
        try:
            connection.request("POST", path, headers={"Authorization": "Bearer " + self.jwt("owner")})
            response = connection.getresponse()
            raw = response.read(4096)
            self.assertEqual(200, response.status)
            self.assertEqual(len(raw), int(response.getheader("Content-Length")))
            self.assertEqual("no-store", response.getheader("Cache-Control"))
        finally:
            connection.close()
        observed = json.loads(raw)
        self.assertEqual("Published", observed["state"])
        self.assertGreater(observed["pullRequest"]["number"], 0)
        receipt_hash = hashlib.sha256(raw).hexdigest()
        rows = self.sql("orchestrix_test", f"""SELECT count(*)
            FROM observability.governance_archive WHERE governance->>'rule'='22'
              AND governance->>'outcome'='5' AND governance->>'workspace'='{workspace}'
              AND governance->>'actor'='{reviewer}' AND governance->>'recipient'='{reviewer}'
              AND governance->>'artifactDigest'='{receipt_hash}'""").stdout.strip()
        self.assertGreaterEqual(int(rows), 3, "two concurrent reconciliations and the exact replay require separately resolved receipts")
        self.assertIn(self.api("POST", path, subject="outsider")[0], (401, 404, 409))
        self.assertEqual(before, hashlib.sha256(remote.read_bytes()).hexdigest())


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([InstalledPublishedReceipt("test_committed_publication_response")])


if __name__ == "__main__":
    unittest.main()
