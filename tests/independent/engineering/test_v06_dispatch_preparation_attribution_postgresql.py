"""Verify a resolver refusal before provider invocation and retained capacity use."""
import json
import time
import unittest
import uuid

import test_installed_runtime as installed


class DispatchPreparationAttribution(installed.InstalledEngineeringWorker):
    log_directory = "v06/dispatch-preparation-attribution"

    def test_dispatch_preparation(self):
        self.start_worker()
        ws = f"/api/v1/workspaces/{self.workspace}"
        run = str(uuid.uuid4())
        path = f"{ws}/backlog/{self.task}/runs/{run}"
        self.assertEqual(202, self.api("POST", path + "?mode=Analyze")[0])
        question = next(q for q in self.api("GET", ws + "/questions")[1] if q["run"] == run)
        hidden = self.bare.with_name("unavailable-fixture.git")
        self.bare.rename(hidden)
        try:
            answer = {"version": question["version"], "scope": question["scope"],
                      "values": {"acceptance": "regression"}}
            self.assertEqual(204, self.api("POST", f"/api/v1/runs/{run}/clarification/answer", answer)[0])
            deadline = time.monotonic() + 25
            while time.monotonic() < deadline:
                entries = self.sql("orchestrix_test", f"""SELECT governance::text
                    FROM observability.governance_archive WHERE run_id='{run}' AND kind='security-decision'
                        AND governance->>'rule'='14' ORDER BY sequence""").stdout
                if entries:
                    break
                time.sleep(.25)
            else:
                self.fail("The provider preparation refusal did not reach the archive.")
            refusal = json.loads(entries.splitlines()[0])
            self.assertEqual((self.owner, 2, 10), (refusal["actor"], refusal["outcome"], refusal["after"]))
            self.assertEqual(64, len(refusal["policyDigest"]))
            self.assertEqual("0", self.sql("orchestrix_test", f"""SELECT count(*)
                FROM orchestration.scheduled_jobs WHERE job_id='{run}' AND dispatch_id IS NOT NULL""").stdout.strip())
        finally:
            self.stop()
            hidden.rename(self.bare)


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([DispatchPreparationAttribution("test_dispatch_preparation")])
