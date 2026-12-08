"""Focused guest ownership checks with a disposable state directory and a synthetic engine."""
import importlib.util
import io
import json
import os
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[4]
spec = importlib.util.spec_from_file_location("guest", ROOT / "deploy/engineering/windows-check-guest.py")
guest = importlib.util.module_from_spec(spec)
spec.loader.exec_module(guest)
POLICY = "a" * 64
ENGINE = "fixture-engine"
RUN = "b" * 32
NONCE = "c" * 32
IDENTITY = "d" * 64
NAME = "orchestrix-win-" + NONCE


class Engine(guest.Guest):
    def __init__(self, root):
        super().__init__({"engineId": ENGINE}, POLICY, root, None)
        self.container = None
        self.removals = []

    def docker(self, *argv, capture=True):
        if argv[:2] == ("container", "ls"):
            if self.container is None:
                return b""
            selected = argv[5] in ("name=^/" + self.container["Name"][1:] + "$", "id=" + self.container["Id"])
            return self.container["Id"].encode() + b"\n" if selected else b""
        if argv[:2] == ("container", "inspect"):
            self.assert_identity(argv[2])
            return json.dumps([self.container]).encode()
        if argv[:3] == ("container", "rm", "--force") and not capture:
            self.assert_identity(argv[3])
            self.removals.append(argv[3])
            self.container = None
            return 0
        raise AssertionError(argv)

    def assert_identity(self, identity):
        if self.container is None or identity != self.container["Id"]:
            raise AssertionError("Only the exact synthetic container ID is allowed.")


class Recovery(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.fd = guest.private(self.root, os.O_DIRECTORY)
        self.addCleanup(os.close, self.fd)
        self.engine = Engine(self.root)
        self.record = {"engine": ENGINE, "nonce": NONCE, "run": RUN, "policy": POLICY}
        self.intent = self.root / "attempt.json"
        self.identity = self.root / "container.id"

    def write(self, path, data):
        fd = os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
        with os.fdopen(fd, "w", encoding="ascii") as output:
            output.write(data)

    def acknowledge(self):
        self.write(self.intent, json.dumps(self.record))
        self.write(self.identity, IDENTITY)

    def existing(self, **overrides):
        labels = {guest.LABEL + key: value for key, value in self.record.items() if key != "engine"}
        self.engine.container = {"Id": IDENTITY, "Name": "/" + NAME, "Config": {"Labels": labels}, **overrides}

    def reconcile(self):
        self.engine.reconcile(self.fd)

    def test_interrupted_instance_and_idempotent_recovery(self):
        self.acknowledge()
        self.existing()
        self.reconcile()
        self.reconcile()
        self.assertEqual([IDENTITY], self.engine.removals)
        self.assertEqual([], list(self.root.iterdir()))

    def test_lost_create_acknowledgement_resolves_only_authenticated_labels(self):
        self.write(self.intent, json.dumps(self.record))
        self.existing()
        self.reconcile()
        self.assertEqual([IDENTITY], self.engine.removals)
        self.assertEqual([], list(self.root.iterdir()))

    def test_inflight_create_with_no_id_or_object_preserves_intent(self):
        self.write(self.intent, json.dumps(self.record))
        with self.assertRaises(guest.Refused):
            self.reconcile()
        self.assertTrue(self.intent.is_file())
        self.assertEqual([], self.engine.removals)

    def test_same_name_with_unrelated_labels_is_untouched(self):
        self.acknowledge()
        self.existing(Config={"Labels": {guest.LABEL + "nonce": NONCE}})
        with self.assertRaises(guest.Refused):
            self.reconcile()
        self.assertEqual([], self.engine.removals)

    def test_acknowledged_id_with_different_name_is_untouched(self):
        self.acknowledge()
        self.existing(Name="/fixture-unrelated")
        with self.assertRaises(guest.Refused):
            self.reconcile()
        self.assertEqual([], self.engine.removals)

    def test_changed_daemon_retains_intent(self):
        self.acknowledge()
        self.existing()
        self.engine.policy["engineId"] = "other-engine"
        with self.assertRaises(guest.Refused):
            self.reconcile()
        self.assertEqual([], self.engine.removals)
        self.assertTrue(self.intent.is_file())

    def test_interrupted_receipt_retirement_preserves_live_object(self):
        self.write(self.identity, IDENTITY)
        self.existing()
        with self.assertRaises(guest.Refused):
            self.reconcile()
        self.assertEqual([], self.engine.removals)
        self.assertTrue(self.identity.is_file())
        self.engine.container = None
        self.reconcile()
        self.assertFalse(self.identity.exists())

    def test_linked_receipt_is_refused(self):
        self.write(self.intent, json.dumps(self.record))
        alias = self.root / "other"
        os.link(self.intent, alias)
        with self.assertRaises(guest.Refused):
            self.reconcile()
        self.assertEqual([], self.engine.removals)

    def assert_frame_refused(self, frame):
        self.engine.policy.update(image="fixture", command=["/bin/true"])
        with patch.object(guest.sys, "stdin", SimpleNamespace(buffer=io.BytesIO(frame))):
            with self.assertRaises(guest.Refused):
                self.engine.check(RUN, 2, self.fd)
        self.assertEqual([], list(self.root.iterdir()))
        self.assertEqual([], self.engine.removals)

    def test_eof_does_not_authorize_start(self):
        self.assert_frame_refused(b"1024\n" + 1024 * b"x")

    def test_truncated_archive_does_not_authorize_start(self):
        self.assert_frame_refused(b"1024\n" + 1000 * b"x" + b"launch\n")

    def test_trailing_data_does_not_authorize_start(self):
        self.assert_frame_refused(b"1024\n" + 1024 * b"x" + b"launch\nextra")

    def test_active_lock_blocks_competing_recovery(self):
        second = guest.private(self.root, os.O_DIRECTORY)
        try:
            guest.fcntl.flock(self.fd, guest.fcntl.LOCK_EX | guest.fcntl.LOCK_NB)
            with self.assertRaises(BlockingIOError):
                guest.fcntl.flock(second, guest.fcntl.LOCK_EX | guest.fcntl.LOCK_NB)
        finally:
            os.close(second)


if __name__ == "__main__":
    unittest.main()
