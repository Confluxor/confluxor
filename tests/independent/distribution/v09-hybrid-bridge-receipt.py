"""Check approved reference bridge inputs reach the registered child namespace."""
import hashlib
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "scripts"))
import verification_receipts as receipts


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
                result = receipts.approved_hybrid_environment({library: str(self.bridge), digest: self.digest})
                self.assertEqual(result, {
                    receipts.CURRENT_HYBRID_LIBRARY: str(self.bridge),
                    receipts.CURRENT_HYBRID_SHA256: self.digest,
                    receipts.HYBRID_LIBRARY: str(self.bridge),
                    receipts.HYBRID_SHA256: self.digest,
                })

    def test_conflicting_declared_inputs_refuse(self):
        current = {receipts.CURRENT_HYBRID_LIBRARY: str(self.bridge),
                   receipts.CURRENT_HYBRID_SHA256: self.digest}
        for key, value in [(receipts.HYBRID_LIBRARY, "/other/https.dylib"), (receipts.HYBRID_SHA256, "0" * 64)]:
            with self.subTest(key=key), self.assertRaisesRegex(receipts.ReceiptError, "Conflicting"):
                receipts.approved_hybrid_environment({**current, key: value})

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
