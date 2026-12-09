"""Exercise exact epoch authority with a simulated database; no service or credentials are accessed."""
import hashlib
import importlib.util
import os
import pwd
import subprocess
from unittest import mock
from pathlib import Path
import tempfile
import unittest

REPO = Path(__file__).resolve().parents[4]
spec = importlib.util.spec_from_file_location("cutover", REPO / "deploy/recovery/postgres-login-cutover.py")
cutover = importlib.util.module_from_spec(spec)
spec.loader.exec_module(cutover)


class SyntheticDatabase:
    def __init__(self):
        self.sessions = {"original"}
        self.active = True
        self.version = "a" * 32
        self.calls = []

    def apply(self, plan, action):
        self.calls.append(action)
        if action == "withdraw":
            self.active = False
            self.sessions.clear()
        elif action == "replace":
            if self.active or self.sessions:
                raise ValueError("unfenced credential")
            self.version = plan["nextVersion" if plan["direction"] == "activate" else "priorVersion"]
        elif action == "admit":
            if self.sessions or self.version != plan["nextVersion" if plan["direction"] == "activate" else "priorVersion"]:
                raise ValueError("unconfirmed credential")
            self.active = True


class CredentialCutover(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name).resolve()
        self.state = {"version": 1, "generation": 2, "phase": "fenced", "approval": "d"*64, "proof": None}
        self.plan = {"version": 1, "operation": "postgres-login-cutover", "direction": "activate",
                     "cluster": "12345", "database": "orchestrix_test", "role": "orchestrix_test",
                     "admin": "operator", "operatorOsUser": pwd.getpwuid(os.geteuid()).pw_name, "peer": "postgres", "databaseOid": 9565, "roleOid": 3066,
                     "priorStageOid": 3077, "nextStageOid": 3088,
                     "priorVersion": "a"*32, "nextVersion": "b"*32,
                     "socket": str(self.root), "port": 15432, "psql": str(self.root/"psql"), "psqlSha256": "d"*64}
        for key, field in (("priorVersion", "priorArtifacts"), ("nextVersion", "artifacts")):
            binding = cutover.reference(self.plan["database"], self.plan["role"], self.plan[key])
            self.state[field] = {"postgres-login": hashlib.sha256(binding).hexdigest()}
        self.plan["epoch"] = cutover.epoch.seal(self.state)
        cutover.rotation.write_json(self.root/"credential-epoch.json", self.state)
        self.db = SyntheticDatabase()

    def call(self, apply=None, **change):
        path = self.root/"approval.json"
        data = self.plan | change
        cutover.rotation.write_json(path, data)
        return cutover.operate(self.root, path, cutover.epoch.seal(data), apply=apply or self.db.apply)

    def test_authorized_sequence_and_replay(self):
        receipt = self.call()
        self.assertEqual(receipt["confirmed"], 3)
        self.assertEqual(self.db.calls, ["withdraw", "replace", "admit"])
        self.assertTrue(self.db.active)
        self.assertEqual(self.db.sessions, set())
        self.assertEqual(self.db.version, "b"*32)
        self.assertEqual(self.call(), receipt)
        self.assertEqual(len(self.db.calls), 3)
        self.assertEqual(cutover.storage.load(self.root/"credential-epoch.json"), self.state)
        cutover.epoch.require_completed_login_cutover(self.root, self.state, "activate")

    def test_fixed_client_invocation_and_absent_backend_acknowledgement(self):
        client = Path(self.plan["psql"])
        client.write_bytes(b"synthetic, never executed")
        self.plan["psqlSha256"] = hashlib.sha256(client.read_bytes()).hexdigest()
        stale = subprocess.CompletedProcess([], 0, b"not a confirmed phase", b"")
        with mock.patch.object(cutover.subprocess, "run", return_value=stale) as invoke:
            with self.assertRaises(ValueError):
                self.call(cutover.execute)
        argv = invoke.call_args.args[0]
        opts = invoke.call_args.kwargs
        self.assertEqual(argv[argv.index("--host")+1], str(self.root))
        self.assertEqual(argv[argv.index("--dbname")+1], "dbname=orchestrix_test requirepeer=postgres require_auth=none")
        self.assertNotIn("PGPASSWORD", opts["env"])
        self.assertIn("withdraw=True", argv)
        self.assertNotIn("shell", opts)
        self.assertEqual(opts["input"], (REPO/"deploy/recovery/postgres-login-cutover.psql").read_bytes())
        receipt = cutover.storage.load(self.root/"credential-2-postgres-login-activate.json")
        self.assertEqual(receipt["confirmed"], 0)

    def test_wrong_fence_or_role_never_reaches_database(self):
        for change in ({"role":"postgres"}, {"epoch":"e"*64}, {"nextVersion":"c"*32}, {"database":"orchestrix"},
                       {"roleOid":3077}, {"socket":"relative"}, {"direction":"other"}):
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.call(**change)
        self.assertEqual(self.db.calls, [])

    def test_recover_lost_replacement_acknowledgement(self):
        def interrupted(plan, action):
            self.db.apply(plan, action)
            if action == "replace":
                raise TimeoutError()
        with self.assertRaises(TimeoutError):
            self.call(interrupted)
        self.assertFalse(self.db.active)
        self.assertEqual(self.db.sessions, set())
        with self.assertRaises(ValueError):
            cutover.epoch.require_completed_login_cutover(self.root, self.state, "activate")
        self.call()
        self.assertEqual(self.db.calls, ["withdraw", "replace", "replace", "admit"])

    def test_recover_lost_admission_acknowledgement(self):
        def interrupted(plan, action):
            self.db.apply(plan, action)
            if action == "admit":
                raise TimeoutError()
        with self.assertRaises(TimeoutError):
            self.call(interrupted)
        self.assertTrue(self.db.active)
        self.call()
        self.assertEqual(self.db.calls, ["withdraw", "replace", "admit", "admit"])

    def test_explicit_rollback_supersedes_pending_forward(self):
        def interrupted(plan, action):
            if action == "admit":
                raise TimeoutError()
            self.db.apply(plan, action)
        with self.assertRaises(TimeoutError):
            self.call(interrupted)
        self.call(direction="rollback")
        self.assertTrue(self.db.active)
        self.assertEqual(self.db.version, "a"*32)
        with self.assertRaises(ValueError):
            self.call()
        with self.assertRaises(ValueError):
            cutover.epoch.require_completed_login_cutover(self.root, self.state, "activate")
        cutover.epoch.require_completed_login_cutover(self.root, self.state, "rollback")

    def test_receipt_cannot_be_reused_for_other_backend_connection(self):
        self.call()
        with self.assertRaises(ValueError):
            self.call(port=6543)
        self.assertEqual(len(self.db.calls), 3)

    def test_rollback_cannot_target_a_different_cluster(self):
        self.call()
        with self.assertRaises(ValueError):
            self.call(direction="rollback", cluster="98765")
        self.assertEqual(len(self.db.calls), 3)

    def test_fence_lock_serializes_competing_operators(self):
        with cutover.rotation.rotation_lock(self.root), self.assertRaises(BlockingIOError):
            self.call()
        self.assertEqual(self.db.calls, [])
        self.call()
        self.assertEqual(len(self.db.calls), 3)


if __name__ == "__main__":
    unittest.main()
