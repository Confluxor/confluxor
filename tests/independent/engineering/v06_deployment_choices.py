"""Exercise explicit qualified routes and refuse capability and fallback grants on the installed host."""
import json
import unittest
import uuid

import qualified_runtime as wire
import test_installed_runtime as installed


class DeploymentChoices(installed.InstalledEngineeringWorker):
    log_directory = "v06/deployment-choices"

    def test_explicit_routes_and_refusals(self):
        revision = self.command("dotnet", str(self.seed), "routes", *self.seed_args, self.source_task,
                                data=self.password + "\n").stdout.strip()

        def exercise(case, catalog, env, run):
            stages = wire.installed_run(case, catalog, env, run)
            profile = json.loads(catalog.read_text())
            grants = profile["gateways"]["runs"]
            if {g["funding"] for g in grants} == {"MeteredMonetary"}:
                case.refuse_ineligible_routes(catalog, env, profile, run)
            return stages

        # Runtime-managed qualified HTTPS is the same installed product on Linux and macOS.
        wire.exercise_profiles(self, revision, exercise)

    def refuse_ineligible_routes(self, catalog, env, profile, predecessor):
        original = catalog.read_bytes()
        grants = profile["gateways"]["runs"]
        old_runs = {g["run"] for g in grants}
        self.assertEqual({predecessor}, old_runs)
        rejected = str(uuid.uuid4())
        for grant in grants:
            grant.update(run=rejected, minimumOutputTokens=4097)
        catalog.write_text(json.dumps(profile))
        try:
            opening = wire.installed_balances(self)
            self.start_worker(engineering_env=env)
            root = f"/api/v1/workspaces/{self.workspace}/backlog/{self.source_task}/runs/{rejected}"
            status, response = self.api("POST", root + "?mode=Build")
            self.assertEqual((422, "WorkUnavailable"), (status, response["reason"]))
            self.assertEqual("0", self.sql("orchestrix_test",
                             f"SELECT count(*) FROM orchestration.scheduled_jobs WHERE job_id='{rejected}'").stdout.strip())
            self.assertEqual(opening, wire.installed_balances(self))
            self.stop()

            for grant in grants:
                grant.pop("minimumOutputTokens")
                grant.update(fallbackFrom=predecessor)
            catalog.write_text(json.dumps(profile))
            with self.assertRaisesRegex(AssertionError, "before readiness"):
                self.start_worker(engineering_env=env)
            self.stop()
            self.assertEqual(opening, wire.installed_balances(self))
        finally:
            catalog.write_bytes(original)
            self.stop()


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([DeploymentChoices("test_explicit_routes_and_refusals")])
