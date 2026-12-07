"""Verify an exact approval replay and persisted pure prerequisite decisions."""
from concurrent.futures import ThreadPoolExecutor
import json
import select
import subprocess
import time
import unittest
import uuid

import test_installed_runtime as installed


class ApprovalPrerequisiteAttribution(installed.InstalledEngineeringWorker):
    log_directory = "v06/approval-prerequisite-attribution"

    def test_exact_replay_and_prerequisites(self):
        revocations = self.root / "approval-revocations.json"
        self.write_revocations(revocations, [])
        identity = self.root / "identity.json"
        original = identity.read_bytes()
        self.addCleanup(identity.write_bytes, original)
        identity.write_text(json.dumps({**json.loads(original), "RevocationFile": str(revocations)}))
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
        self.stop()
        self.start_worker(engineering_env={"ORCHESTRIX_MANAGEMENT_DISPATCH": "disabled"})
        self.assertEqual(422, self.approval_revoked_while_waiting(approve, revocations))
        rows = self.sql("orchestrix_test", f"""SELECT governance::text FROM observability.governance_archive
            WHERE run_id='{run}' AND governance->>'rule' IN ('4','20') ORDER BY sequence""").stdout
        events = list(map(json.loads, rows.splitlines()))
        approved = [g for g in events if g["rule"] == 4]
        self.assertEqual([1, 7, 2], [g["outcome"] for g in approved])
        self.assertEqual(3, len({g["request"] for g in approved}))
        self.assertTrue(all(g["actor"] == self.owner and g["artifactDigest"] == seal for g in approved))
        checks = [g for g in events if g["rule"] == 20 and g["outcome"] == 1]
        self.assertTrue(checks, "A successful pure prerequisite evaluation must be retained.")
        self.assertTrue(all(g["actor"] == self.owner and len(g["policyDigest"]) == 64 for g in checks))

    def approval_revoked_while_waiting(self, approve, revocations):
        env = {**self.env, "PGDATABASE": "orchestrix_test"}
        with subprocess.Popen([self.tools["psql"], "-X", "-qAt", "-v", "ON_ERROR_STOP=1"],
                              env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                              stderr=subprocess.DEVNULL, text=True) as holder:
            holder.stdin.write("BEGIN; DO $$ BEGIN PERFORM singleton FROM orchestration.scheduler_state "
                               "WHERE singleton FOR UPDATE; END $$; SELECT pg_backend_pid();\n")
            holder.stdin.flush()
            self.assertTrue(select.select([holder.stdout], [], [], 5)[0], "Scheduler lock was unavailable.")
            pid = int(holder.stdout.readline())
            with ThreadPoolExecutor(max_workers=1) as executor:
                request = executor.submit(self.api, "POST", approve)
                try:
                    deadline = time.monotonic() + 4
                    while time.monotonic() < deadline and not request.done():
                        waiting = self.sql("orchestrix_test", f"""SELECT count(*) FROM pg_stat_activity
                            WHERE {pid} = ANY(pg_blocking_pids(pid))
                              AND query LIKE 'SELECT format_version FROM orchestration.scheduler_state%'""").stdout
                        if waiting.strip() == "1":
                            break
                        time.sleep(.08)
                    else:
                        self.fail("Approval did not reach the serialized scheduling decision.")
                    self.write_revocations(revocations, [self.owner])
                finally:
                    holder.stdin.write("ROLLBACK;\n")
                    holder.stdin.close()
                return request.result(timeout=6)[0]

    @staticmethod
    def write_revocations(path, principals):
        temporary = path.with_suffix(".next")
        temporary.write_text(json.dumps(dict(Version=1, Issuers=[], Keys=[], Principals=principals)))
        temporary.chmod(0o600)
        temporary.replace(path)


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([ApprovalPrerequisiteAttribution("test_exact_replay_and_prerequisites")])
