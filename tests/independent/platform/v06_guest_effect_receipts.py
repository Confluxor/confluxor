"""Guest-broker restart and replay against a synthetic engine."""
import importlib.util
import io
import json
import os
from pathlib import Path
import subprocess
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[3]
spec = importlib.util.spec_from_file_location("guest", ROOT / "deploy/engineering/windows-check-guest.py")
guest = importlib.util.module_from_spec(spec)
spec.loader.exec_module(guest)
RUN, POLICY, OPERATION, IDENTITY = "b" * 32, "a" * 64, "c" * 64, "d" * 64
ENGINE = "fixture-engine"


class Engine(guest.Guest):
    def __init__(self, root):
        super().__init__({"engineId": ENGINE, "image": "fixture", "command": ["/bin/true"]}, POLICY, root, None)
        self.container = None
        self.calls = []
        self.mode = "normal"

    def validate_engine(self):
        pass

    def docker(self, *args, capture=True, **kwargs):
        if args[:2] == ("container", "create"):
            record = json.loads((self.directory / "attempt.json").read_bytes())
            self.calls.append("create")
            self.container = {"Id": IDENTITY, "Name": "/" + args[3],
                "Config": {"Labels": {guest.LABEL + k: v for k, v in record.items() if k != "engine"}},
                "State": {"Status": "created", "ExitCode": 0, "OOMKilled": False, "Error": ""}}
            if self.mode == "lost-create":
                raise subprocess.TimeoutExpired("synthetic", 1)
            return IDENTITY.encode()
        if args[:2] == ("container", "ls"):
            if self.container is not None and args[5] in (
                    "name=^/" + self.container["Name"][1:] + "$", "id=" + IDENTITY):
                return IDENTITY.encode()
            return b""
        if args[:2] == ("container", "inspect"):
            assert args[2] == IDENTITY
            return json.dumps([self.container]).encode()
        if args[:2] == ("container", "start"):
            assert (self.directory / "container.id").read_text() == args[-1] == IDENTITY
            assert (self.directory / "start.id").read_text() == IDENTITY
            self.calls.append("start")
            self.container["State"]["Status"] = "running" if self.mode == "unknown" else "exited"
            if self.mode != "normal":
                raise subprocess.TimeoutExpired("synthetic", 1)
            return 0
        if args[:3] == ("container", "rm", "--force"):
            assert args[-1] == IDENTITY
            self.calls.append("remove")
            self.container = None
            return 0
        raise AssertionError("Unexpected synthetic guest operation")


class GuestReceipts(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.fd = guest.private(self.root, os.O_DIRECTORY)
        self.addCleanup(os.close, self.fd)
        self.engine = Engine(self.root)

    def check(self):
        with patch.object(guest.sys, "stdin", SimpleNamespace(buffer=io.BytesIO(b"1024\n" + b"x" * 1024 + b"launch\n"))):
            return self.engine.check(RUN, 2, self.fd, OPERATION)

    def test_completed_work_survives_lost_helper_acknowledgement(self):
        self.engine.mode = "lost-start"
        self.assertEqual("passed", self.check())
        self.engine.reconcile(self.fd)
        self.assertEqual("passed", self.check())
        self.assertEqual(["create", "start", "remove"], self.engine.calls)

    def test_unknown_work_is_not_replayed(self):
        self.engine.mode = "unknown"
        self.assertEqual("unknown", self.check())
        self.engine.reconcile(self.fd)
        self.assertEqual("unknown", self.check())
        self.assertEqual(["create", "start", "remove"], self.engine.calls)

    def test_lost_create_has_no_authority_to_start(self):
        self.engine.mode = "lost-create"
        self.assertEqual("unknown", self.check())
        self.assertEqual(["create", "remove"], self.engine.calls)
        self.assertIsNone(self.engine.read_result(OPERATION))


if __name__ == "__main__":
    unittest.main()
