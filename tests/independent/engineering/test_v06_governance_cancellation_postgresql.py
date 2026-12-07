"""The installed API records cancellation and denied cancellation without optional telemetry."""
import unittest
import uuid

import test_installed_runtime as installed


class GovernanceCancellation(installed.InstalledEngineeringWorker):
    log_directory = "v06/governance-cancellation"

    def test_governance_cancellation(self):
        self.start_worker()
        run = str(uuid.uuid4())
        path = f"/api/v1/workspaces/{self.workspace}/backlog/{self.task}/runs/{run}"
        self.assertEqual(202, self.api("POST", path + "?mode=Build")[0])
        # The owner is an authenticated principal but lacks authority over the fabricated run.
        unknown = path.rsplit("/", 1)[0] + "/" + str(uuid.uuid4())
        self.assertEqual(404, self.api("POST", unknown + "/cancel")[0])
        self.assertEqual(202, self.api("POST", path + "/cancel")[0])
        rows = self.sql("orchestrix_test", f"""SELECT count(*) FROM observability.governance_archive
            WHERE kind='job' AND run_id='{run}' AND workspace_id='{self.workspace}' AND source_id='{self.owner}'
                AND state=6""").stdout.strip()
        self.assertEqual("1", rows)
        denials = self.sql("orchestrix_test", """SELECT count(*) FROM observability.governance_archive
            WHERE kind='security-decision' AND state=2 AND run_id IS NULL""").stdout.strip()
        self.assertNotEqual("0", denials)


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([GovernanceCancellation("test_governance_cancellation")])
