"""Restore the installed import-to-draft pilot while its publication outcome is unknown."""
import importlib.util
import json
from pathlib import Path
import secrets
import tarfile
import unittest
import uuid

from v06_joined_pilot_refusals_postgresql import JoinedPilotRefusals

spec = importlib.util.spec_from_file_location(
    "archive_fixture", Path(__file__).resolve().parents[1] / "pilot/test_v06_archive.py")
archive = importlib.util.module_from_spec(spec)
spec.loader.exec_module(archive)


class JoinedPilotRecovery(JoinedPilotRefusals):
    log_directory = "v06/joined-pilot-recovery"
    extra_postgres_tools = ("pg_dump", "pg_restore")

    def stop(self):
        super().stop()
        if not getattr(self, "capture_cutoff", False) or not (self.remote / "pull.json").exists():
            return
        self.capture_cutoff = False
        self.cutoff_workflow = self.state(self.build.rsplit("/", 1)[-1])
        self.cutoff_balances = self.balances()
        self.cutoff_events = self.publication_events()
        self.assertEqual("1", self.sql("orchestrix_test", f"""
            SELECT count(*) FROM orchestration.draft_publication_events e
            JOIN orchestration.draft_publication_intents i USING(digest)
            WHERE i.job_id='{self.build.rsplit("/", 1)[-1]}' AND NOT e.has_receipt
            """).stdout.strip())
        self.assertEqual(1, len(self.cutoff_events.strip().splitlines()))

        cert, key = archive.key_pair(self.root / "recovery-custodian")
        self.recovery_key = key
        dump, assets = self.root / "cutoff.dump", self.root / "cutoff.tar"
        self.command("pg_dump", "-Fc", "--dbname=orchestrix_test", "--file", str(dump))
        with tarfile.open(assets, "x") as tar:
            tar.add(self.output, arcname="outputs")
        self.encrypted = []
        for source in (dump, assets):
            source.chmod(0o600)
            protected = source.with_suffix(".cms." + source.suffix[1:])
            result = archive.run("protect", source, protected, cert, archive.digest(cert))
            self.assertEqual(0, result.returncode, "Cutoff encryption failed")
            self.encrypted.append((protected, result.stdout.strip(), archive.digest(source)))
            source.unlink()

    def balances(self):
        return self.sql("orchestrix_test", """
            SELECT scope, scope_id, resource_kind, capacity, consumed, reserved
            FROM accounting.capacity_accounts ORDER BY account_id
            """).stdout

    def publication_events(self):
        run = self.build.rsplit("/", 1)[-1]
        return self.sql("orchestrix_test", f"""
            SELECT digest, has_receipt, payload FROM orchestration.draft_publication_events
            WHERE digest IN (SELECT digest FROM orchestration.draft_publication_intents
                             WHERE job_id='{run}') ORDER BY digest, has_receipt
            """).stdout

    def exhaust_output_quota(self):
        # OutputTokens (5) at provider scope (1). Leave the real scheduler to refuse the reservation.
        self.sql("orchestrix_test", """
            UPDATE accounting.capacity_accounts SET capacity=consumed+reserved
            WHERE scope=1 AND scope_id='offline-rehearsal' AND resource_kind=5
            """)
        balances = self.balances()
        run = str(uuid.uuid4())
        root = f"/api/v1/workspaces/{self.workspace}"
        path = f"{root}/backlog/{self.task}/runs/{run}"
        self.assertEqual(202, self.api("POST", path + "?mode=Analyze")[0])
        q = next(q for q in self.api("GET", root + "/questions")[1] if q["run"] == run)
        self.assertEqual(202, self.api("POST", f"/api/v1/runs/{run}/clarification/answer",
            dict(scope=q["scope"], version=q["version"], values={"acceptance": "regression"}))[0])
        status, decision = self.api("GET", path)
        self.assertEqual(200, status)
        self.assertEqual(("AwaitingClarification", "CapacityExhausted"), (decision["state"], decision["reason"]))
        follow_up, = (item for item in self.api("GET", root + "/questions")[1] if item["run"] == run)
        self.assertGreater(follow_up["version"], q["version"])
        self.assertEqual(["budget"], [gap["key"] for gap in follow_up["gaps"]])
        self.assertIn("dispatches=0", self.state(run))
        self.assertEqual(balances, self.balances())

    def api(self, method, path, body=None, subject="owner", *, wait_for_publication=False):
        if method == "PUT" and "/disabled?revision=" in path and subject == "admin":
            self.stop()
            self.start_worker()
            self.exhaust_output_quota()
        return super().api(method, path, body, subject, wait_for_publication=wait_for_publication)

    def test_joined_restore(self):
        self.capture_cutoff = True
        super().test_joined_refusals()
        durable_remote = archive.digest(self.remote / "pull.json")
        self.stop()
        cls = type(self)
        cls.stop_database()
        cls.password = secrets.token_hex(32)
        cls.new_cluster("joined-isolated")
        cls.create_database("orchestrix_test", "orchestrix_test_owner", "orchestrix_test_migrator", "orchestrix_test")

        restore = self.root / "verified-restore"
        restore.mkdir(mode=0o700)
        recovered = []
        for sealed, digest, plain_digest in self.encrypted:
            target = restore / sealed.suffix[1:]
            result = archive.run("recover", sealed, target, self.recovery_key, digest)
            self.assertEqual(0, result.returncode, "Cutoff authentication failed")
            self.assertEqual(plain_digest, archive.digest(target))
            recovered.append(target)
        self.command("pg_restore", "--single-transaction", "--exit-on-error",
                     "--dbname=orchestrix_test", str(recovered[0]))
        with tarfile.open(recovered[1], "r") as tar:
            tar.extractall(restore, filter="data")
        catalog_path = self.root / "engineering.json"
        settings = json.loads(catalog_path.read_text())
        settings["outputDirectory"] = str(restore / "outputs")
        catalog_path.write_text(json.dumps(settings))
        self.assertEqual(self.cutoff_workflow, self.state(self.build.rsplit("/", 1)[-1]))
        self.assertEqual(self.cutoff_balances, self.balances())
        self.assertEqual(self.cutoff_events, self.publication_events())

        # The withdrawal occurred after the dump. Its supervisor-supplied digest is separate from backup bytes.
        identity_path = self.root / "identity.json"
        identity = json.loads(identity_path.read_text())
        withdrawals = self.root / "current-withdrawals.json"
        identity["RevocationFile"] = str(withdrawals)
        identity_path.write_text(json.dumps(identity))
        current = json.dumps(dict(Version=1, Issuers=[], Keys=[], Principals=[self.owner]))
        stale = json.dumps(dict(Version=1, Issuers=[], Keys=[], Principals=[]))
        withdrawals.write_text(current)
        digest = archive.digest(withdrawals)
        withdrawals.write_text(stale)
        recovery = {"CONFLUXOR_MANAGEMENT_RECOVERY_REVOCATIONS_SHA256": digest}
        with self.assertRaisesRegex(AssertionError, "before readiness"):
            self.start_worker(engineering_env=recovery)
        self.assertIsNotNone(self.worker.poll())
        self.stop()
        withdrawals.write_text(current)
        recovery.update(CONFLUXOR_MANAGEMENT_ADMISSION="disabled",
                        CONFLUXOR_MANAGEMENT_DISPATCH="disabled", CONFLUXOR_MANAGEMENT_PUBLICATION="disabled")
        self.start_worker(engineering_env=recovery)
        workspace = f"/api/v1/workspaces/{self.workspace}"
        self.assertEqual(200, self.api("GET", workspace + "/membership", subject="admin")[0])
        self.assertEqual(401, self.api("GET", self.build)[0])
        self.assertEqual(401, self.api("POST", self.build + "/continue")[0])
        self.assertEqual(self.cutoff_events, self.publication_events())
        withdrawals.write_text(stale)
        self.assertEqual(401, self.api("GET", workspace + "/membership", subject="admin")[0])
        self.assertEqual(durable_remote, archive.digest(self.remote / "pull.json"))


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([JoinedPilotRecovery("test_joined_restore")])
