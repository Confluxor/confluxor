"""Extend one installed pilot run through disabled provider, replay and member removal."""
import hashlib
import unittest
import uuid

from test_v06_pilot_postgresql import IntegratedPilot


class JoinedPilotRefusals(IntegratedPilot):
    log_directory = "v06/joined-pilot-refusals"

    def test_joined_refusals(self):
        super().test_integrated_pilot()
        root = f"/api/v1/workspaces/{self.workspace}"
        run = self.build.rsplit("/", 1)[-1]
        publication = self.build + "/candidate/publication"
        status, prepared = self.api("GET", publication)
        self.assertEqual(200, status)
        destination = publication + "/" + prepared["digest"]
        pull = self.remote / "pull.json"
        digest = hashlib.sha256(pull.read_bytes()).digest()
        durable = self.state(run)
        workspace = uuid.UUID(self.workspace).hex
        member = uuid.UUID(self.owner).hex
        capacity = f"""
            SELECT resource_kind, consumed, reserved FROM accounting.capacity_accounts
            WHERE scope=2 AND scope_id IN ('@workspace:{workspace}','{workspace}:{member}')
            ORDER BY resource_kind
            """
        balances = self.sql("orchestrix_test", capacity).stdout
        revision = self.api("GET", root + "/membership")[1]["revision"]
        disable = f"{root}/members/{self.owner}/disabled?revision={revision}"
        self.assertIn(self.api("PUT", disable)[0], (401, 404))

        self.stop()
        self.start_worker(engineering_env={
            "CONFLUXOR_MANAGEMENT_PORTAL": "disabled",
            "CONFLUXOR_MANAGEMENT_DISABLED_PROVIDERS": "offline-rehearsal",
        })
        self.assertEqual(404, self.api("GET", "/team", subject=None)[0])
        self.assertEqual(200, self.api("GET", self.build)[0])
        self.assertEqual(self.api("GET", self.build + "/candidate/review")[1],
                         self.cli("candidate", "show", self.task, run))
        blocked = str(uuid.uuid4())
        new_run = f"{root}/backlog/{self.task}/runs/{blocked}"
        status, decision = self.api("POST", new_run + "?mode=Analyze")
        self.assertEqual((422, "PolicyDeferred"), (status, decision["reason"]))
        self.assertEqual("0", self.sql("orchestrix_test",
                        f"SELECT count(*) FROM orchestration.scheduled_jobs WHERE job_id='{blocked}'").stdout.strip())

        # A successful replay must return the prior receipt. The effect stays singular.
        self.assertEqual(200, self.api("POST", destination + "/publish", wait_for_publication=True)[0])
        self.assertEqual(204, self.api("PUT", disable, subject="admin")[0])
        self.assertEqual(404, self.api("GET", self.build + "/graph")[0])
        self.assertEqual(404, self.api("POST", self.build + "/continue")[0])
        self.assertEqual(409, self.api("POST", destination + "/publish")[0])

        self.assertEqual(digest, hashlib.sha256(pull.read_bytes()).digest())
        self.assertEqual(durable, self.state(run))
        self.assertEqual(balances, self.sql("orchestrix_test", capacity).stdout)


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([JoinedPilotRefusals("test_joined_refusals")])
