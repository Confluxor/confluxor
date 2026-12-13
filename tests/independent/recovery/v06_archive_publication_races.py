"""Exercise real CMS protection and recovery competing for one private output name."""
from concurrent.futures import ThreadPoolExecutor
import hashlib
import importlib.util
import os
from pathlib import Path
import stat
import subprocess
import tempfile
from threading import Barrier, Lock
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[3]
SPEC = importlib.util.spec_from_file_location("archive_runtime", ROOT / "scripts/postgresql/backup_archive.py")
ARCHIVE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(ARCHIVE)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


class PublicationWitness:
    def __init__(self, destination, on_ready):
        self.destination = destination
        self.on_ready = on_ready
        self.stages = []
        self.lock = Lock()

    def __getattr__(self, name):
        return getattr(os, name)

    def link(self, stage, destination):
        stage = Path(stage)
        if destination != self.destination or stage.parent != destination.parent or stage == destination:
            raise AssertionError("Publication escaped its exact private destination.")
        if not stage.is_file() or not stage.stat().st_size:
            raise AssertionError("Publication attempted before staging a complete fixture payload.")
        with self.lock:
            self.stages.append(stage)
        self.on_ready()
        return os.link(stage, destination)


class ArchivePublicationRaces(unittest.TestCase):
    def setUp(self):
        self.scratch = tempfile.TemporaryDirectory(prefix="confluxor-v06-archive-race-")
        self.addCleanup(self.scratch.cleanup)
        self.root = Path(self.scratch.name).resolve(strict=True)
        self.cert = self.root / "recipient.pem"
        self.key = self.root / "retained-key.pem"
        subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:3072", "-nodes", "-subj",
                        "/CN=synthetic-archive-race", "-days", "1", "-out", self.cert, "-keyout", self.key],
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=True, timeout=30)
        for item in (self.cert, self.key):
            item.chmod(0o600)
        self.sources = [self.private_file(f"source-{index}", byte * 65536)
                        for index, byte in enumerate((b"a", b"b"))]
        self.output = self.root / "exact-destination"
        self.unrelated = self.private_file("unrelated", b"retained synthetic marker")
        self.opening = set(self.root.iterdir())

    def private_file(self, name, contents):
        path = self.root / name
        with path.open("xb") as stream:
            stream.write(contents)
        path.chmod(0o600)
        return path

    def compete(self, submit):
        gate = Barrier(2)
        witness = PublicationWitness(self.output, lambda: gate.wait(timeout=10))

        def entry(index):
            try:
                return index, submit(index)
            except FileExistsError:
                return index, None

        with patch.object(ARCHIVE, "os", witness), ThreadPoolExecutor(max_workers=2) as pool:
            results = [pool.submit(entry, index) for index in range(2)]
            accepted = [(index, pin) for index, pin in (task.result() for task in results) if pin is not None]
        self.assertEqual(1, len(accepted))
        self.assertEqual(2, len(set(witness.stages)), "Both real operations must complete staging before racing.")
        winner, pin = accepted[0]
        self.assertEqual(digest(self.output), pin)
        self.confirm_custody(self.opening | {self.output}, witness)
        return winner, pin

    def confirm_custody(self, paths, witness):
        info = self.output.stat()
        self.assertEqual(0o600, stat.S_IMODE(info.st_mode))
        self.assertEqual(os.getuid(), info.st_uid)
        self.assertEqual(1, info.st_nlink)
        self.assertEqual(paths, set(self.root.iterdir()))
        self.assertTrue(all(not path.exists() for path in witness.stages))
        self.assertEqual(b"retained synthetic marker", self.unrelated.read_bytes())

    def test_protect_publish_has_one_winner_with_distinct_actual_ciphertext_inputs(self):
        pin = digest(self.cert)
        winner, approved = self.compete(lambda index:
            ARCHIVE.transform("protect", self.sources[index], self.output, self.cert, pin))
        recovered = self.root / "independent-recovery"
        ARCHIVE.transform("recover", self.output, recovered, self.key, approved)
        self.assertEqual(self.sources[winner].read_bytes(), recovered.read_bytes())
        self.assertNotEqual(self.sources[1 - winner].read_bytes(), recovered.read_bytes())
        self.assertEqual(approved, digest(self.output))

    def test_recover_publish_has_one_winner_for_different_approved_archives(self):
        certificates = digest(self.cert)
        archives = [self.root / f"sealed-{index}" for index in range(2)]
        digests = [ARCHIVE.transform("protect", source, destination, self.cert, certificates)
                   for source, destination in zip(self.sources, archives, strict=True)]
        self.opening.update(archives)
        winner, plaintext = self.compete(lambda index:
            ARCHIVE.transform("recover", archives[index], self.output, self.key, digests[index]))
        self.assertEqual(self.sources[winner].read_bytes(), self.output.read_bytes())
        self.assertNotEqual(digest(self.sources[1 - winner]), plaintext)
        self.assertEqual(digests, [digest(archived) for archived in archives])

    def test_completed_stage_cannot_replace_destination_claimed_before_publication(self):
        approved = digest(self.cert)
        claimed = []

        def claim():
            path = self.private_file(self.output.name, b"owner's earlier committed generation")
            claimed.append((path.stat().st_ino, digest(path)))

        witness = PublicationWitness(self.output, claim)
        with patch.object(ARCHIVE, "os", witness), self.assertRaises(FileExistsError):
            ARCHIVE.transform("protect", self.sources[0], self.output, self.cert, approved)
        self.assertEqual([(self.output.stat().st_ino, digest(self.output))], claimed)
        self.assertEqual(b"owner's earlier committed generation", self.output.read_bytes())
        self.confirm_custody(self.opening | {self.output}, witness)


if __name__ == "__main__":
    unittest.main(verbosity=2)
