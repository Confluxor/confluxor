"""Independent audit, fencing and recovery checks using public synthetic material."""
import importlib.util
from pathlib import Path
import subprocess
import sys
import unittest
from unittest import mock

HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("cutover_fixture", HERE / "test_cutover.py")
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)
cutover = fixture.cutover


class ExternalStaging(unittest.TestCase):
    def setUp(self):
        self.fixture = fixture.CredentialCutover()
        self.fixture.setUp()
        self.addCleanup(self.fixture.doCleanups)

    def test_sql_only_observes_staged_material_and_keeps_audit_settings(self):
        script = (fixture.REPO / "deploy/recovery/postgres-login-cutover.psql").read_text()
        replace = script.split(r"\elif :replace", 1)[1].split(r"\elif :admit", 1)[0]
        self.assertNotRegex(replace.upper(), r"\b(?:ALTER|UPDATE|DELETE|INSERT|EXECUTE|DO)\b")
        self.assertNotIn("set_config", script.lower())
        commands = [line.strip().rstrip(";").upper() for line in script.splitlines()
                    if line.lstrip().upper().startswith("SET ")]
        self.assertEqual(commands, ["SET SEARCH_PATH TO PG_CATALOG", "SET LOCK_TIMEOUT TO '5S'",
                                    "SET STATEMENT_TIMEOUT TO '125S'", "SET SYNCHRONOUS_COMMIT TO ON",
                                    'SET LOCAL ROLE :"ROLE"'])
        self.assertIn("WHERE NOT enabled AND (has_previous OR has_replacement)", replace)
        self.assertIn("NOT EXISTS (SELECT FROM pg_stat_activity WHERE usesysid", replace)
        self.assertIn("SELECT has_replacement AS replacement_observed", replace)
        self.assertIn("ORCHESTRIX_LOGIN_REPLACEMENT_PENDING", replace)

    def test_pending_replacement_cannot_advance_or_release_the_epoch(self):
        db = self.fixture.db
        def observe(plan, phase):
            if phase == "replace":
                if db.active or db.sessions or db.version != plan["nextVersion"]:
                    raise cutover.ReplacementPending()
            else:
                db.apply(plan, phase)
        with self.assertRaises(cutover.ReplacementPending):
            self.fixture.call(observe)
        root, state = self.fixture.root, self.fixture.state
        receipt = root / "credential-2-postgres-login-activate.json"
        self.assertEqual(cutover.storage.load(receipt)["confirmed"], 1)
        self.assertFalse(db.active)
        self.assertFalse(db.sessions)
        self.assertEqual(db.version, self.fixture.plan["priorVersion"])
        with self.assertRaises(ValueError):
            cutover.epoch.require_completed_login_cutover(root, state, "activate")
        db.version = self.fixture.plan["nextVersion"]
        db.sessions.add("late-login")
        with self.assertRaises(cutover.ReplacementPending):
            self.fixture.call(observe)
        self.assertEqual(cutover.storage.load(receipt)["confirmed"], 1)
        db.sessions.clear()
        result = self.fixture.call(observe)
        self.assertEqual(result["confirmed"], 3)
        self.assertEqual(db.calls, ["withdraw", "admit"])
        cutover.epoch.require_completed_login_cutover(root, state, "activate")

    def test_rollback_must_reconcile_at_the_same_verified_socket(self):
        self.fixture.call()
        with self.assertRaises(ValueError):
            self.fixture.call(direction="rollback", port=6543)
        self.assertEqual(self.fixture.db.calls, ["withdraw", "replace", "admit"])

    def test_historical_phase_count_cannot_authorize_new_protocol(self):
        receipt = self.fixture.call().copy()
        del receipt["observation"]
        cutover.rotation.write_json(self.fixture.root / "credential-2-postgres-login-activate.json", receipt)
        with self.assertRaises(ValueError):
            self.fixture.call()
        with self.assertRaises(ValueError):
            cutover.epoch.require_completed_login_cutover(self.fixture.root, self.fixture.state, "activate")

    def test_independent_process_cannot_operate_while_epoch_is_locked(self):
        code = """import importlib.util, pathlib, sys
spec = importlib.util.spec_from_file_location("controller", sys.argv[1])
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)
try:
    with module.rotation.rotation_lock(pathlib.Path(sys.argv[2])):
        sys.exit(0)
except BlockingIOError:
    sys.exit(73)
"""
        args = [sys.executable, "-I", "-B", "-c", code, str(cutover.__file__), str(self.fixture.root)]
        with cutover.rotation.rotation_lock(self.fixture.root):
            self.assertEqual(subprocess.run(args, capture_output=True, timeout=10).returncode, 73)
        self.assertEqual(subprocess.run(args, capture_output=True, timeout=10).returncode, 0)

    def test_only_the_exact_observation_marker_signals_waiting_for_operator(self):
        plan = self.fixture.plan.copy()
        tool = self.fixture.root / "psql"
        tool.write_bytes(b"synthetic, never executed")
        plan["psqlSha256"] = fixture.hashlib.sha256(tool.read_bytes()).hexdigest()
        for status, marker, expected in [(0, b"ORCHESTRIX_LOGIN_REPLACEMENT_PENDING", cutover.ReplacementPending),
                                         (1, b"ORCHESTRIX_LOGIN_REPLACEMENT_PENDING", ValueError),
                                         (0, b"unknown", ValueError)]:
            with self.subTest(status=status, marker=marker):
                process = subprocess.CompletedProcess([], status, marker + b"\n", b"")
                with mock.patch.object(cutover.subprocess, "run", return_value=process), self.assertRaises(ValueError) as error:
                    cutover.execute(plan, "replace")
                self.assertIs(type(error.exception), expected)


if __name__ == "__main__":
    unittest.main()
