"""Check approved reference bridge inputs reach the registered child namespace."""
import hashlib
import importlib.util
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[3] / "scripts"
sys.path.insert(0, str(SCRIPTS))
import verification_receipts as receipts

SPEC = importlib.util.spec_from_file_location("verification_runner", SCRIPTS / "verify-v02.py")
runner = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(runner)


class HybridBridgeReceipt(unittest.TestCase):
    def setUp(self):
        self.directory = self.enterContext(TemporaryDirectory())
        self.bridge = Path(self.directory).resolve() / "https.dylib"
        self.bridge.write_bytes(b"synthetic reference fixture")
        self.bridge.chmod(0o500)
        self.digest = hashlib.sha256(self.bridge.read_bytes()).hexdigest()
        self.enterContext(patch.object(receipts, "REFERENCE_MAC_HYBRID_SHA256", self.digest))

    def test_reviewed_input_maps_both_supported_names(self):
        for library, digest in [
            (receipts.HYBRID_LIBRARY, receipts.HYBRID_SHA256),
            (receipts.CURRENT_HYBRID_LIBRARY, receipts.CURRENT_HYBRID_SHA256),
        ]:
            with self.subTest(library=library):
                with patch.dict(runner.os.environ, {library: str(self.bridge), digest: self.digest}, clear=True):
                    result = runner.native_hybrid_bridge()
                self.assertEqual(result, {
                    receipts.CURRENT_HYBRID_LIBRARY: str(self.bridge),
                    receipts.CURRENT_HYBRID_SHA256: self.digest,
                    receipts.HYBRID_LIBRARY: str(self.bridge),
                    receipts.HYBRID_SHA256: self.digest,
                })

        alternate = self.bridge.with_name("https-revocation.dylib")
        alternate.write_bytes(b"synthetic reviewed revocation fixture")
        alternate.chmod(0o500)
        pin = hashlib.sha256(alternate.read_bytes()).hexdigest()
        with patch.object(receipts, "REFERENCE_MAC_HYBRID_REVOCATION_SHA256", pin):
            for env in [
                {receipts.CURRENT_HYBRID_LIBRARY: str(alternate), receipts.CURRENT_HYBRID_SHA256: pin},
                {receipts.HYBRID_LIBRARY: str(alternate), receipts.HYBRID_SHA256: pin},
            ]:
                with self.subTest(alternate=env), patch.dict(runner.os.environ, env, clear=True):
                    self.assertEqual(runner.native_hybrid_bridge(), {
                        receipts.CURRENT_HYBRID_LIBRARY: str(alternate),
                        receipts.CURRENT_HYBRID_SHA256: pin,
                        receipts.HYBRID_LIBRARY: str(alternate),
                        receipts.HYBRID_SHA256: pin,
                    })
            for bridge, digest in ((self.bridge, pin), (alternate, self.digest)):
                with self.subTest(bridge=bridge), patch.dict(runner.os.environ, {
                    receipts.CURRENT_HYBRID_LIBRARY: str(bridge),
                    receipts.CURRENT_HYBRID_SHA256: digest,
                }, clear=True):
                    self.assertIsNone(runner.native_hybrid_bridge())

    def test_conflicting_declared_inputs_refuse(self):
        current = {receipts.CURRENT_HYBRID_LIBRARY: str(self.bridge),
                   receipts.CURRENT_HYBRID_SHA256: self.digest}
        for key, value in [(receipts.HYBRID_LIBRARY, "/other/https.dylib"), (receipts.HYBRID_SHA256, "0" * 64)]:
            with self.subTest(key=key), patch.dict(runner.os.environ, {**current, key: value}, clear=True):
                self.assertIsNone(runner.native_hybrid_bridge())
        with patch.dict(runner.os.environ, {}, clear=True):
            self.assertIsNone(runner.native_hybrid_bridge())

    def test_changed_bytes_and_writable_bridge_refuse(self):
        current = {receipts.CURRENT_HYBRID_LIBRARY: str(self.bridge),
                   receipts.CURRENT_HYBRID_SHA256: self.digest}
        self.bridge.chmod(0o520)
        with self.assertRaisesRegex(receipts.ReceiptError, "bridge differs"):
            receipts.approved_hybrid_environment(current)
        self.bridge.chmod(0o700)
        self.bridge.write_bytes(b"changed")
        self.bridge.chmod(0o500)
        with self.assertRaisesRegex(receipts.ReceiptError, "bridge differs"):
            receipts.approved_hybrid_environment(current)


if __name__ == "__main__":
    unittest.main()
