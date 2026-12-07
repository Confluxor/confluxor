"""Run newly attributed operator policy and receipt paths against a native Worker."""
import json
import unittest
import uuid

import test_installed_runtime as installed


class OperatorAttribution(installed.InstalledEngineeringWorker):
    log_directory = "v06/operator-attribution"

    def test_operator_attribution(self):
        self.start_worker()
        workspace = f"/api/v1/workspaces/{self.workspace}"
        operation = str(uuid.uuid4())
        query = "?funding=MeteredMonetary&limitUsd=10&openingConsumedUsd=0"
        status, _ = self.api("PUT", workspace + "/funding-allowances/" + operation + query, subject="admin")
        self.assertEqual(204, status)
        source = f"{workspace}/work-sources/{self.source}"
        container = "team/release"
        status, checkpoint = self.api("GET", source + "?container=" + container, subject="admin")
        self.assertEqual(200, status)
        version = checkpoint["version"]
        before = int(self.sql("orchestrix_test", f"""SELECT COALESCE(max(sequence),0) FROM observability.governance_archive
            WHERE workspace_id='{self.workspace}' AND source_id='{self.source}'""").stdout.strip())
        mapping = f"{source}/mapping?container={container}&account=17&verifiedPrincipal={self.owner}&version="
        self.assertEqual(409, self.api("PUT", mapping + str(version + 10), subject="admin")[0])
        self.assertEqual(204, self.api("PUT", mapping + str(version), subject="admin")[0])
        rejected = f"{workspace}/reconciliation/{uuid.uuid4()}/receipts/{uuid.uuid4()}?version=1"
        self.assertEqual(404, self.api("POST", rejected, subject="admin")[0])

        def read(where):
            raw = self.sql("orchestrix_test", f"""SELECT governance::text FROM observability.governance_archive
                WHERE governance IS NOT NULL AND {where}""").stdout
            return [json.loads(line) for line in raw.splitlines()]

        (funding,) = read(f"source_id='{operation}' AND governance->>'rule'='13'")
        self.assertEqual((funding["actor"], funding["outcome"]), (self.admin, 1))
        self.assertRegex(funding["policyDigest"], r"^[a-f0-9]{64}$")
        (mapping_decision,) = read(f"""kind='source-authority' AND workspace_id='{self.workspace}'
            AND source_id='{self.source}' AND sequence>{before} AND governance->>'actor' IS NOT NULL""")
        self.assertEqual((mapping_decision["actor"], mapping_decision["rule"]), (self.admin, 11))
        decisions = read("kind='security-decision' AND governance->>'actor' IS NOT NULL")
        self.assertTrue({(11, 3), (13, 2)}.issubset({(row["rule"], row["outcome"]) for row in decisions}))


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([OperatorAttribution("test_operator_attribution")])
