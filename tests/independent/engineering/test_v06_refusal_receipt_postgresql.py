"""Exercise registered-route refusals and the actual operator terminal-receipt path."""
import hashlib
import json
import time
import unittest
import uuid

import test_installed_runtime as installed


class RefusalAndReceipt(installed.InstalledEngineeringWorker):
    log_directory = "v06/refusal-receipt"

    def test_refusal_and_receipt(self):
        self.start_worker()
        ws = f"/api/v1/workspaces/{self.workspace}"
        db = "orchestrix_test"
        route = ws + "/work-sources"
        self.assertEqual(401, self.api("GET", route, subject="outsider")[0])
        self.assertEqual(401, self.api("GET", route, subject=None)[0])
        self.assertEqual(404, self.api("GET", ws + "/questions", subject="outsider")[0])
        template = "/api/v1/workspaces/{workspace:guid}/work-sources"
        digest = hashlib.sha256(f"orchestrix-route-scope-v1\nGET\n{template}".encode()).hexdigest()
        rows = self.sql(db, f"""SELECT governance::text FROM observability.governance_archive
            WHERE governance->>'policyDigest'='{digest}' AND governance->>'rule'='16' ORDER BY sequence""")
        self.assertEqual([(self.outsider, 401), (None, 401)],
                         [(g["actor"], g["after"]) for g in map(json.loads, rows.stdout.splitlines())])
        masked = self.sql(db, f"""SELECT count(*) FROM observability.governance_archive
            WHERE governance->>'rule'='16' AND governance->>'actor'='{self.outsider}'
              AND governance->>'after'='404' AND workspace_id='00000000-0000-0000-0000-000000000000'""")
        self.assertEqual("1", masked.stdout.strip())

        print("Registered-route refusals verified", flush=True)
        run = str(uuid.uuid4())
        path = f"{ws}/backlog/{self.task}/runs/{run}"
        self.assertEqual(202, self.api("POST", path + "?mode=Analyze")[0])
        question = next(q for q in self.api("GET", ws + "/questions")[1] if q["run"] == run)
        constraint = "fixture_block_scheduler_settlement"
        self.sql(db, f"""ALTER TABLE observability.governance_archive ADD CONSTRAINT {constraint}
            CHECK (job_id <> '{run}' OR kind <> 'settlement')""")
        try:
            status, _ = self.api("POST", f"/api/v1/runs/{run}/clarification/answer",
                {"version": question["version"], "scope": question["scope"], "values": {"acceptance": "regression"}})
            if status != 204:
                raise self.http_failure("clarification-answer", 204, status)
            deadline = time.monotonic() + 35
            while time.monotonic() < deadline:
                receipt = self.sql(db, f"""SELECT j.dispatch_id FROM orchestration.scheduled_jobs j
                    JOIN observability.execution_completions e ON e.execution_id=j.dispatch_id
                    WHERE j.job_id='{run}'""").stdout.strip()
                if receipt:
                    break
                time.sleep(.15)
            else:
                self.fail("No persisted synthetic provider receipt.")
            # A mandatory archive failure can stop the original installed worker.
            # Restart with dispatch stopped so only the explicit operator path may continue.
            print("Synthetic provider receipt persisted", flush=True)
            self.stop()
        finally:
            self.sql(db, f"ALTER TABLE observability.governance_archive DROP CONSTRAINT {constraint}")
        self.start_worker(engineering_env={"ORCHESTRIX_MANAGEMENT_DISPATCH": "disabled"})
        self.assertEqual(202, self.api("POST", path + "/cancel")[0])
        version = self.sql(db, f"SELECT version FROM orchestration.scheduled_jobs WHERE job_id='{run}' AND state=4").stdout.strip()
        self.assertTrue(version, "Cancellation must retain reconciliation-required state.")
        cancelled = self.sql(db, f"""SELECT count(*) FROM observability.governance_archive
            WHERE job_id='{run}' AND governance->>'rule'='7' AND governance->>'actor'='{self.owner}'
              AND governance->>'before'='3' AND governance->>'after'='4'""")
        self.assertEqual("1", cancelled.stdout.strip())
        reconcile = f"{ws}/reconciliation/{run}/receipts/{receipt}?version={version}"
        self.assertEqual(200, self.api("POST", reconcile, subject="admin")[0])
        settled = self.sql(db, f"""SELECT governance::text FROM observability.governance_archive
            WHERE kind='settlement' AND job_id='{run}'""").stdout.strip()
        completion = json.loads(settled)
        self.assertEqual((self.admin, 13, 5, 4, 5),
                         tuple(completion[field] for field in ("actor", "rule", "outcome", "before", "after")))
        requests = self.sql(db, f"""SELECT count(*) FROM observability.governance_archive
            WHERE kind='security-decision' AND governance->>'request'='{completion["request"]}'
              AND governance->>'actor'='{self.admin}' AND governance->>'outcome'='1'
              AND governance->>'rule'='13' AND governance->>'after'='2'
              AND governance->>'recipient' IS NULL AND job_id='{run}'""")
        self.assertEqual("1", requests.stdout.strip())
        # Response bytes can reach the client before the final handoff event commits.
        deadline = time.monotonic() + 5
        while True:
            handoff = self.sql(db, f"""SELECT governance->>'outcome' FROM observability.governance_archive
                WHERE kind='security-decision' AND governance->>'request'='{completion["request"]}'
                  AND governance->>'actor'='{self.admin}' AND governance->>'recipient'='{self.admin}'
                  AND governance->>'rule'='13' ORDER BY governance->>'outcome'""").stdout.splitlines()
            if handoff == ["1", "4", "5"] or time.monotonic() >= deadline:
                break
            time.sleep(.05)
        self.assertIn("4", handoff, "The initial response decision must record uncertainty.")
        self.assertIn("1", handoff, "The scoped response must record recipient authorization.")
        self.assertIn("5", handoff, "The completed response must record the handoff outcome.")
        self.assertEqual(["1", "4", "5"], handoff)
        self.assertEqual(200, self.api("POST", reconcile, subject="admin")[0])
        self.assertEqual("1", self.sql(db, f"""SELECT count(*) FROM observability.governance_archive
            WHERE kind='settlement' AND job_id='{run}'""").stdout.strip())


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([RefusalAndReceipt("test_refusal_and_receipt")])
