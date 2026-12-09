"""Exercise the proposal and owner approval boundary using private synthetic inputs."""
from contextlib import redirect_stdout
from hashlib import sha256
import importlib.util
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

SCRIPT = Path(__file__).resolve().parents[2] / "scripts/visual-record.py"
spec = importlib.util.spec_from_file_location("visual_record", SCRIPT)
review = importlib.util.module_from_spec(spec)
spec.loader.exec_module(review)


class VisualReceiptTests(unittest.TestCase):
    def test_gallery_includes_both_states_for_every_reference_view(self):
        expected = review.names()
        self.assertEqual(len(expected), 22)
        gallery = (review.ROOT / "index.html").read_text()
        for name in expected:
            self.assertIn(f'data-file="darwin-arm64/{name}"', gallery)

    def test_missing_native_images_cannot_generate_evidence(self):
        with tempfile.TemporaryDirectory() as directory, patch.object(review, "IMAGES", Path(directory)), \
                patch.object(review.platform, "system", return_value="Darwin"), \
                patch.object(review.platform, "machine", return_value="arm64"):
            with self.assertRaisesRegex(ValueError, "complete set"):
                review.evidence()

    def test_exact_explicit_approval_and_unchanged_evidence_are_required(self):
        with tempfile.TemporaryDirectory() as directory:
            record, approval = [Path(directory, name) for name in ("proposal", "approval")]
            data = {"source": "synthetic", "images": {"example": "first digest"}}
            record.write_text(json.dumps({"revision": "a"*40, **data}))
            stamp = sha256(record.read_bytes()).hexdigest()
            with patch.object(review, "RECORD", record), patch.object(review, "APPROVAL", approval), \
                    patch.object(review, "evidence", return_value=data), redirect_stdout(io.StringIO()):
                with patch.object(sys, "argv", ["visual-record", "verify"]), self.assertRaises(FileNotFoundError):
                    review.main()
                with patch.object(sys, "argv", ["visual-record", "approve", "--sha256", "b"*64]), self.assertRaises(ValueError):
                    review.main()
                self.assertFalse(approval.exists())
                with patch.object(sys, "argv", ["visual-record", "approve", "--sha256", stamp]):
                    review.main()
                with patch.object(sys, "argv", ["visual-record", "verify"]):
                    review.main()
                    data["source"] = "changed"
                    with self.assertRaisesRegex(ValueError, "differ"):
                        review.main()
