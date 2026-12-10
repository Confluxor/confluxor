"""Exercise the installed Git adapter's filesystem, executable and Git guards."""
import json
import shutil
import unittest
import uuid

import test_installed_runtime as installed


class AdapterRefusals(installed.InstalledEngineeringWorker):
    log_directory = "v06/adapter-refusals"

    def test_adapter_refusals(self):
        settings = self.root / "engineering.json"
        original = settings.read_bytes()
        self.addCleanup(settings.write_bytes, original)
        executable = self.root / "fixture-git"
        shutil.copy2(shutil.which("git"), executable)
        executable.chmod(0o700)
        settings.write_text(json.dumps({**json.loads(original), "gitExecutable": str(executable)}))
        self.start_worker()
        ws = f"/api/v1/workspaces/{self.workspace}"

        def refused(adapter, outcome):
            job = str(uuid.uuid4())
            path = f"{ws}/backlog/{self.task}/runs/{job}?mode=Build"
            self.assertEqual(422, self.api("POST", path)[0])
            rows = self.sql("orchestrix_test", f"""SELECT governance::text FROM observability.governance_archive
                WHERE job_id='{job}' AND kind='security-decision' AND governance->>'rule'='17'""").stdout
            (decision,) = map(json.loads, rows.splitlines())
            if (self.owner, adapter, outcome) != (decision["actor"], decision["adapter"], decision["outcome"]):
                raise self.comparison_failure("adapter-refusal", actorMatches=self.owner == decision["actor"],
                    expectedAdapter=adapter, observedAdapter=decision["adapter"],
                    expectedOutcome=outcome, observedOutcome=decision["outcome"])
            uuid.UUID(decision["request"])
            self.assertEqual("0", self.sql("orchestrix_test", f"""SELECT count(*)
                FROM orchestration.scheduled_jobs WHERE job_id='{job}'""").stdout.strip())

        moved = self.bare.with_name("fixture-original.git")
        self.bare.rename(moved)
        try:
            self.bare.symlink_to(moved, target_is_directory=True)
            refused(1, 2)
        finally:
            self.bare.unlink(missing_ok=True)
            moved.rename(self.bare)

        executable.chmod(0o600)
        try:
            refused(2, 8)
        finally:
            executable.chmod(0o700)

        alternates = self.bare / "objects/info/alternates"
        with alternates.open("x"):
            pass
        try:
            refused(5, 2)
            job = str(uuid.uuid4())
            self.sql("orchestrix_test", f"""ALTER TABLE observability.governance_archive ADD CONSTRAINT fixture_adapter_journal_unavailable
                CHECK (job_id <> '{job}' OR governance->>'rule' <> '17')""")
            try:
                self.assertEqual(500, self.api("POST", f"{ws}/backlog/{self.task}/runs/{job}?mode=Build")[0])
                self.assertEqual("0", self.sql("orchestrix_test", f"""SELECT count(*)
                    FROM orchestration.scheduled_jobs WHERE job_id='{job}'""").stdout.strip())
            finally:
                self.sql("orchestrix_test", """ALTER TABLE observability.governance_archive
                    DROP CONSTRAINT fixture_adapter_journal_unavailable""")
        finally:
            alternates.unlink()


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([AdapterRefusals("test_adapter_refusals")])
