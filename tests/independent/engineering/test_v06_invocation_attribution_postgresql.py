"""Verify the synthetic provider fence and actual audit-write failure on native PostgreSQL."""
import json
import time
import unittest
import uuid

import test_installed_runtime as installed


class InvocationAttribution(installed.InstalledEngineeringWorker):
    log_directory = "v06/invocation-attribution"

    def test_provider_gate_attributes_the_evaluation_and_fails_closed(self):
        self.start_worker()
        scoped = f"/api/v1/workspaces/{self.workspace}"
        database = "orchestrix_test"

        def prepare():
            run = str(uuid.uuid4())
            path = f"{scoped}/backlog/{self.task}/runs/{run}"
            self.assertEqual(202, self.api("POST", path + "?mode=Analyze")[0])
            question = next(q for q in self.api("GET", scoped + "/questions")[1] if q["run"] == run)
            return run, {"version": question["version"], "scope": question["scope"],
                         "values": {"acceptance": "regression"}}

        def complete(run, answer):
            self.assertEqual(204, self.api("POST", f"/api/v1/runs/{run}/clarification/answer", answer)[0])
            deadline = time.monotonic() + 20
            while time.monotonic() < deadline:
                # A denied invocation is terminal with zero consumption. The legacy
                # positive-run inspector intentionally requires nonzero output.
                terminal = self.sql(database, f"""SELECT terminal_confirmed FROM orchestration.scheduled_jobs
                    WHERE job_id='{run}'""").stdout.strip()
                if terminal == "t":
                    return
                time.sleep(.1)
            self.fail("The synthetic run did not settle.")

        def attempts(run):
            return self.sql(database, f"""SELECT count(*) FROM orchestration.execution_attempts e
                JOIN orchestration.scheduled_jobs j ON j.dispatch_id=e.execution_id
                WHERE j.job_id='{run}'""").stdout.strip()

        run, answer = prepare()
        complete(run, answer)
        events = self.sql(database, f"""SELECT jsonb_build_object('dispatch',dispatch_id,'entry',governance)::text
            FROM observability.governance_archive WHERE run_id='{run}' AND kind='dispatch-input'
                AND source_id IS NULL AND governance->>'rule'='14' ORDER BY sequence""").stdout
        decisions = [json.loads(line) for line in events.splitlines()]
        self.assertEqual(2, len(decisions))  # Acquisition and pre-invocation.
        for row in decisions:
            self.assertEqual((row["entry"]["actor"], row["entry"]["request"], row["entry"]["outcome"]),
                             (self.owner, row["dispatch"], 1))
            self.assertRegex(row["entry"]["policyDigest"], r"^[a-fA-F0-9]{64}$")
        self.assertEqual("1", attempts(run))

        blocked, answer = prepare()
        constraint = "fixture_deny_invocation_journal"
        self.sql(database, f"""ALTER TABLE observability.governance_archive ADD CONSTRAINT {constraint}
            CHECK (job_id <> '{blocked}' OR kind <> 'dispatch-input' OR source_id IS NOT NULL
                OR governance->>'rule' <> '14')""")
        try:
            complete(blocked, answer)
            self.assertEqual("0", attempts(blocked))
        finally:
            self.sql(database, f"ALTER TABLE observability.governance_archive DROP CONSTRAINT {constraint}")


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([InvocationAttribution("test_provider_gate_attributes_the_evaluation_and_fails_closed")])
