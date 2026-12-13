"""Use system tar and an isolated restore to verify managed candidate archive coverage."""

import io
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import tarfile
import tempfile
import unittest


verify = runpy.run_path(str(Path(__file__).with_name("v09-managed-artifact-custody.py")))["verify"]


class ArtifactCustody(unittest.TestCase):
    def setUp(self):
        self.scratch = tempfile.TemporaryDirectory()
        self.addCleanup(self.scratch.cleanup)
        root = Path(self.scratch.name)
        self.original = root / "original"
        self.restored = root / "restored"
        self.archive = root / "archive.tar"
        for name in ("artifacts", "outputs"):
            (self.original / name).mkdir(parents=True)
        (self.original / "artifacts/frozen.source").write_bytes(b"frozen source")
        (self.original / "outputs/exact.json").write_bytes(b"candidate metadata")
        (self.original / "outputs/exact.remote-review").write_bytes(b"protected result")
        (self.original / "outputs/exact.diff").write_bytes(b"reviewed diff")

    def make_archive(self, *names):
        subprocess.run(["/usr/bin/tar", "-C", self.original, "-cf", self.archive, *names],
                       env={**os.environ, "COPYFILE_DISABLE": "1"}, check=True)

    def restore_archive(self):
        self.restored.mkdir()
        subprocess.run(["/usr/bin/tar", "-C", self.restored, "-xf", self.archive], check=True)

    def test_exact_round_trip(self):
        self.make_archive("artifacts", "outputs")
        self.restore_archive()
        self.assertEqual(verify(self.original, self.archive, self.restored), 4)

    def test_original_sources_only_packet_refused(self):
        self.make_archive("artifacts")
        self.restore_archive()
        with self.assertRaisesRegex(ValueError, "Archive paths or bytes"):
            verify(self.original, self.archive, self.restored)

    def test_restored_review_changed(self):
        self.make_archive("artifacts", "outputs")
        self.restore_archive()
        (self.restored / "outputs/exact.remote-review").write_bytes(b"changed result")
        with self.assertRaisesRegex(ValueError, "Restored paths or bytes"):
            verify(self.original, self.archive, self.restored)

    def test_restored_missing_diff(self):
        self.make_archive("artifacts", "outputs")
        self.restore_archive()
        (self.restored / "outputs/exact.diff").unlink()
        with self.assertRaisesRegex(ValueError, "Restored paths or bytes"):
            verify(self.original, self.archive, self.restored)

    def test_archive_rejects_duplicate_traversal_and_sidecar(self):
        for bad in ("outputs/exact.diff", "outputs/../unrelated", "outputs/._exact.diff"):
            with self.subTest(path=bad):
                self.make_archive("artifacts", "outputs")
                with tarfile.open(self.archive, "a") as archive:
                    archive.addfile(tarfile.TarInfo(bad), io.BytesIO())
                with self.assertRaisesRegex(ValueError, "Unexpected archive"):
                    verify(self.original, self.archive, self.restored)

    @unittest.skipUnless(hasattr(os, "symlink"), "system symlink required")
    def test_archive_and_snapshot_refuse_links(self):
        self.make_archive("artifacts", "outputs")
        self.restore_archive()
        (self.restored / "outputs/link").symlink_to("../artifacts/frozen.source")
        with self.assertRaisesRegex(ValueError, "Unexpected link"):
            verify(self.original, self.archive, self.restored)
        with tarfile.open(self.archive, "a") as archive:
            link = tarfile.TarInfo("outputs/link")
            link.type = tarfile.SYMTYPE
            link.linkname = "../artifacts/frozen.source"
            archive.addfile(link)
        with self.assertRaisesRegex(ValueError, "Unexpected archive"):
            verify(self.original, self.archive, self.restored)

    def test_empty_candidate_snapshot_refused(self):
        shutil.rmtree(self.original / "outputs")
        (self.original / "outputs").mkdir()
        with self.assertRaisesRegex(ValueError, "snapshot directory is empty"):
            verify(self.original, self.archive, self.restored)


if __name__ == "__main__":
    unittest.main()
