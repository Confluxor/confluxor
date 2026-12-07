"""Verify deployment predecessor, early refusal and bounded source-read evidence."""
import json
import unittest
import uuid
from urllib.parse import urlencode

import test_installed_runtime as installed


class DeploymentSourceAttribution(installed.InstalledEngineeringWorker):
    log_directory = "v06/deployment-source-attribution"

    def test_deployment_and_source(self):
        db = "orchestrix_test"
        ws = f"/api/v1/workspaces/{self.workspace}"
        deployment = str(uuid.uuid4())
        settings = {"ORCHESTRIX_MANAGEMENT_GOVERNANCE_DEPLOYMENT_ID": deployment}
        self.start_worker(engineering_env=settings)
        run = f"{ws}/backlog/{self.task}/runs/{uuid.uuid4()}"
        self.assertEqual(202, self.api("POST", run + "?mode=Analyze")[0])
        self.assertEqual(400, self.api("POST", run + "?mode=unsupported")[0])
        self.stop()
        self.start_worker(engineering_env={**settings, "ORCHESTRIX_MANAGEMENT_ADMISSION": "disabled",
                                         "ORCHESTRIX_MANAGEMENT_DISPATCH": "disabled"})
        self.assertEqual(422, self.api("POST", run + "/continue")[0])
        blocked = f"{ws}/backlog/{self.task}/runs/{uuid.uuid4()}"
        self.assertEqual(422, self.api("POST", blocked + "?mode=Analyze")[0])

        task = f"{ws}/backlog/{self.task}"
        status, item = self.api("GET", task)
        self.assertEqual(200, status)
        assignment_evidence = f"""SELECT count(*) FROM observability.governance_archive
            WHERE kind='source-authority' AND task_id='{self.task}' AND governance->>'actor'='{self.admin}'
              AND governance->>'outcome'='6'"""
        original_count = int(self.sql(db, assignment_evidence).stdout)
        selection = urlencode({"revision": item["revision"], "owner": self.owner})
        self.assertEqual(204, self.api("PUT", task + "/assignment?" + selection, subject="admin")[0])
        self.assertEqual(original_count + 1, int(self.sql(db, assignment_evidence).stdout))
        source = f"{ws}/work-sources/{self.source}"
        self.assertEqual(200, self.api("POST", source + "/sync?container=team/release", subject="admin")[0])
        export = self.sql(db, (installed.ROOT / "scripts/postgresql/export-governance.sql").read_text()).stdout
        rows = [json.loads(line) for line in export.splitlines() if line.startswith("{")]
        controls = [r["governance"] for r in rows if r.get("kind") == "control-profile"]
        self.assertEqual(2, len(controls))
        self.assertEqual([deployment, deployment], [entry["deployment"] for entry in controls])
        self.assertEqual(controls[0]["after"], controls[1]["before"])
        self.assertEqual(controls[0]["policyDigest"], controls[1]["previousPolicyDigest"])
        self.assertNotEqual(controls[0]["policyDigest"], controls[1]["policyDigest"])
        sync = [r["governance"] for r in rows if (r.get("governance") or {}).get("rule") == 11 and
                r.get("source") == self.source and (r.get("governance") or {}).get("actor") == self.admin
                and r["governance"].get("policyDigest")]
        self.assertEqual(2, len(sync))
        self.assertEqual([1, 5], [entry["outcome"] for entry in sync])
        self.assertEqual(sync[0]["request"], sync[1]["request"])
        self.assertEqual(sync[0]["policyDigest"], sync[1]["policyDigest"])
        denied = [(g["rule"], g["after"]) for r in rows if (g := r.get("governance")) and
                  g.get("actor") == self.owner and g.get("outcome") == 2]
        self.assertTrue({(1, 13), (2, 13), (16, 400)}.issubset(set(denied)), denied)


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([DeploymentSourceAttribution("test_deployment_and_source")])
