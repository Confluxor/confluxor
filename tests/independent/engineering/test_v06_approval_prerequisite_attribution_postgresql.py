"""Verify an exact approval replay and persisted pure prerequisite decisions."""
import json
import time
import unittest
import uuid

import test_installed_runtime as installed


class ApprovalPrerequisiteAttribution(installed.InstalledEngineeringWorker):
    log_directory = "v06/approval-prerequisite-attribution"

    def test_exact_replay_and_prerequisites(self):
        self.start_worker()
        run = str(uuid.uuid4())
        ws = f"/api/v1/workspaces/{self.workspace}"
        path = f"{ws}/backlog/{self.task}/runs/{run}"
        self.assertEqual(202, self.api("POST", path + "?mode=Build")[0])
        question = next(q for q in self.api("GET", ws + "/questions")[1] if q["run"] == run)
        answer = {"version": question["version"], "scope": question["scope"], "values": {"acceptance": "reproduction"}}
        self.assertEqual(204, self.api("POST", f"/api/v1/runs/{run}/clarification/answer", answer)[0])
        review = path + "/candidate/publication"
        deadline = time.monotonic() + 45
        while time.monotonic() < deadline:
            status, candidate = self.api("GET", review)
            if status == 200:
                break
            time.sleep(.3)
        else:
            self.fail("Synthetic candidate failed to become reviewable.")
        seal = candidate["digest"]
        approve = review + f"/{seal}/approve"
        self.assertEqual(202, self.api("POST", approve)[0])
        status, repeated = self.api("POST", approve)
        self.assertEqual(202, status)
        self.assertEqual("AlreadyApplied", repeated["status"])
        rows = self.sql("orchestrix_test", f"""SELECT governance::text FROM observability.governance_archive
            WHERE run_id='{run}' AND governance->>'rule' IN ('4','20') ORDER BY sequence""").stdout
        events = list(map(json.loads, rows.splitlines()))
        approved = [g for g in events if g["rule"] == 4]
        self.assertEqual([1, 7], [g["outcome"] for g in approved])
        self.assertEqual(2, len({g["request"] for g in approved}))
        self.assertTrue(all(g["actor"] == self.owner and g["artifactDigest"] == seal for g in approved))
        checks = [g for g in events if g["rule"] == 20 and g["outcome"] == 1]
        self.assertTrue(checks, "A successful pure prerequisite evaluation must be retained.")
        self.assertTrue(all(g["actor"] == self.owner and len(g["policyDigest"]) == 64 for g in checks))


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([ApprovalPrerequisiteAttribution("test_exact_replay_and_prerequisites")])
