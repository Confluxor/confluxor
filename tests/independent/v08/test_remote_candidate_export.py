"""Read the exact candidate through the shipped CLI and the disposable SCM journey."""

import base64
import hashlib
import importlib.util
import struct
import unittest
from pathlib import Path


spec = importlib.util.spec_from_file_location(
    "remote_candidate_export_fixture", Path(__file__).with_name("test_execution_journeys.py")
)
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)


class RemoteCandidateExport(fixture._StockRemoteJourney, unittest.TestCase):
    runtime_log_directory = "v02/v08-remote-candidate-export"

    def test_exact_export_and_unauthorized_reads(self):
        runtime = self.runtime
        # The CLI checks membership before it can exercise the export route.
        # Join the workspace without granting access to the owner's personal project.
        runtime.command("dotnet", str(runtime.seed), "v08-developer", *runtime.seed_args,
                        runtime.outsider, data=runtime.password + "\n")
        profiles, project = self.select()
        operation, intent = self.submit(profiles["owner"], project)
        command = ("run", "export-intent", operation)
        self.cli(*command, expected=404)
        sealed = self.begin(operation, intent, "owner")
        self.start(operation, "owner")
        displayed = self.review(operation, sealed, "owner")
        self.cli(*command, subject="outsider", expected=404)
        export = self.cli(*command)
        self.assertEqual(displayed["evidence"], export["evidence"])
        self.assertEqual(displayed["reportDigest"], export["reportDigest"])
        self.assertEqual((1, self.peer["commit"], self.peer["tree"], "100644"),
                         (export["version"], export["baseCommit"], export["baseTree"], export["fileMode"]))
        diff = base64.b64decode(export["diff"], validate=True)
        self.assertEqual(export["evidence"]["diffDigest"], hashlib.sha256(diff).hexdigest().upper())
        change, = displayed["changes"]
        path = b"src/range.py"
        before = change["before"]["content"].encode("utf-8")
        after = change["after"]["content"].encode("utf-8")
        self.assertEqual(struct.pack("<iiB", 1, 1, len(path)) + path +
                         struct.pack("<i", len(before)) + before +
                         struct.pack("<i", len(after)) + after, diff)
