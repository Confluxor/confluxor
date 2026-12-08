"""Exercise resumable migration with the shipped CMS profile and two synthetic custodians."""
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from test_v06_archive import digest, key_pair, run


ROOT = Path(__file__).resolve().parents[3]
SCRIPT = ROOT / "deploy/recovery/rotate-cms.py"
spec = importlib.util.spec_from_file_location("rotate_cms", SCRIPT)
rotation = importlib.util.module_from_spec(spec)
spec.loader.exec_module(rotation)

# Exit in a separate process after a real durable write, before subsequent
# layers can clean up or persist a follow-on receipt.
INTERRUPT = """
import importlib.util, os, sys
target, step, *arguments = sys.argv[1:]
spec = importlib.util.spec_from_file_location("rotation", target)
rotation = importlib.util.module_from_spec(spec)
spec.loader.exec_module(rotation)
write = rotation.write_json
transform = rotation.archive.transform
def write_then_interrupt(path, value):
    write(path, value)
    if path.name == step:
        os._exit(67)
def transform_then_interrupt(action, source, path, key, digest):
    result = transform(action, source, path, key, digest)
    if path.name == step:
        os._exit(67)
    return result
rotation.write_json = write_then_interrupt
rotation.archive.transform = transform_then_interrupt
sys.argv = [target, *arguments]
sys.exit(rotation.main())
"""


class MigrationResume(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name).resolve()
        self.scratch = self.root / "scratch"
        self.scratch.mkdir(mode=0o700)
        self.old_cert, self.old_key = key_pair(self.root / "old")
        self.new_cert, self.new_key = key_pair(self.root / "new")
        payload = self.root / "snapshot"
        payload.write_bytes(os.urandom(8192))
        payload.chmod(0o600)
        self.source = self.root / "original.cms"
        result = run("protect", payload, self.source, self.old_cert, digest(self.old_cert))
        self.assertEqual(0, result.returncode, result.stderr)
        self.plan = self.root / "plan.json"
        self.plan.write_text(json.dumps({"version": 1, "profile": rotation.archive.PROFILE, "purpose": "database",
            "sourceCiphertextSha256": digest(self.source), "sourcePlaintextSha256": digest(payload),
            "previousKeySpkiSha256": rotation.public_key_pin(self.old_key),
            "replacementCertificateSha256": digest(self.new_cert)}))
        self.plan.chmod(0o600)
        self.pin = digest(self.plan)
        self.prior = digest(self.source)
        self.ciphertext = self.scratch / "replacement.cms"

    def invoke(self, action, *, interrupt=None, key=None, pin=None):
        args = [action, "--scratch", self.scratch, "--plan", self.plan, "--source", self.source,
                "--replacement-certificate", self.new_cert, "--approved-plan-sha256", self.pin,
                "--recovery-key", key or (self.old_key if action == "stage" else self.new_key)]
        if action == "confirm":
            args += ["--approved-replacement-sha256", pin or digest(self.ciphertext)]
        runner = [SCRIPT] if interrupt is None else ["-c", INTERRUPT, SCRIPT, interrupt]
        return subprocess.run([sys.executable, "-I", "-B", *runner, *args],
                              capture_output=True, text=True, timeout=30)

    def test_resume_after_intent_recovery_and_staging(self):
        for point in ("intent.json", "source.private", "staged.json"):
            with self.subTest(point=point):
                self.assertEqual(67, self.invoke("stage", interrupt=point).returncode)
        self.assertTrue((self.scratch / "source.private").exists())
        after = digest(self.ciphertext)
        result = self.invoke("stage")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual("staged", json.loads(result.stdout)["state"])
        self.assertEqual(after, digest(self.ciphertext))
        self.assertFalse((self.scratch / "source.private").exists())
        self.assertFalse((self.scratch / "verified.json").exists())
        self.assertEqual(self.prior, digest(self.source))

    def test_resume_after_ciphertext_and_verification_receipt(self):
        self.assertEqual(67, self.invoke("stage", interrupt="replacement.cms").returncode)
        self.assertEqual(1, self.invoke("stage").returncode)
        self.assertFalse((self.scratch / "staged.json").exists())
        self.assertEqual(1, self.invoke("confirm", key=self.old_key).returncode)
        self.assertEqual(1, self.invoke("confirm", pin="0" * 64).returncode)
        self.assertFalse((self.scratch / "verified.json").exists())
        before = self.ciphertext.read_bytes()
        self.assertEqual(67, self.invoke("confirm", interrupt="replacement.private").returncode)
        self.assertEqual(67, self.invoke("confirm", interrupt="verified.json").returncode)
        result = self.invoke("confirm")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual("verified", json.loads(result.stdout)["state"])
        self.assertEqual(before, self.ciphertext.read_bytes())
        self.assertFalse((self.scratch / "source.private").exists())
        self.assertFalse((self.scratch / "replacement.private").exists())
        self.assertEqual(self.prior, digest(self.source))

    def test_refuse_mismatched_metadata_and_key(self):
        self.assertEqual(1, self.invoke("stage", key=self.new_key).returncode)
        self.assertFalse(self.ciphertext.exists())
        self.assertEqual(0, self.invoke("stage").returncode)
        staged = self.scratch / "staged.json"
        original = staged.read_bytes()
        forged = json.loads(original)
        forged["version"] = True
        staged.write_text(json.dumps(forged, sort_keys=True) + "\n")
        self.assertEqual(1, self.invoke("confirm").returncode)
        staged.write_bytes(original)
        self.plan.write_bytes(self.plan.read_bytes() + b"\n")
        self.assertEqual(1, self.invoke("confirm").returncode)
        self.assertFalse((self.scratch / "verified.json").exists())
        self.assertEqual(self.prior, digest(self.source))
