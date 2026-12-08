"""Exercise pinned provenance, artifact redaction and package input validation."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
import zipfile


TOOL = Path(__file__).resolve().parents[3] / "tools/CryptoInventory/provenance.py"
MARKER = "synthetic-private-value"


class DistributionProvenance(unittest.TestCase):
    def test_distribution_evidence(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            package = root / (MARKER + ".zip")
            with zipfile.ZipFile(package, "w") as archive:
                archive.writestr(MARKER + "/managed.dll", MARKER)
            manifest = root / "inventory.json"
            payload = dict(version=1, revision="a"*40, profile="reference",
                           inputs=[dict(surface="package", path=package.name,
                                        sha256=hashlib.sha256(package.read_bytes()).hexdigest(),
                                        provenanceSha256="b"*64)])
            manifest.write_text(json.dumps(payload))
            pin = hashlib.sha256(manifest.read_bytes()).hexdigest()

            def run(digest):
                return subprocess.run([sys.executable, "-I", "-B", str(TOOL), str(root), str(manifest), digest],
                                      capture_output=True, text=True, timeout=10)

            first = run(pin)
            self.assertEqual(1, first.returncode)
            self.assertNotIn(MARKER, first.stdout + first.stderr)
            self.assertEqual(first.stdout, run(pin).stdout)
            report = json.loads(first.stdout)
            self.assertEqual("pending", report["independentReview"])
            self.assertIn("runtime-observation", report["missingSurfaces"])
            self.assertEqual(hashlib.sha256(MARKER.encode()).hexdigest(), report["inputs"][0]["members"][0]["sha256"])
            self.assertEqual(2, run("c"*64).returncode)
            with zipfile.ZipFile(package, "a") as archive:
                archive.writestr("../" + MARKER, MARKER)
            self.assertEqual(2, run(pin).returncode)
            payload["inputs"][0]["sha256"] = hashlib.sha256(package.read_bytes()).hexdigest()
            manifest.write_text(json.dumps(payload))
            rejected = run(hashlib.sha256(manifest.read_bytes()).hexdigest())
            self.assertEqual(2, rejected.returncode)
            self.assertNotIn(MARKER, rejected.stdout + rejected.stderr)


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([DistributionProvenance("test_distribution_evidence")])
