"""Exercise the actual archive CLI with synthetic, separately held recovery keys."""
import hashlib
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[3]
SCRIPT = ROOT / "scripts/postgresql/backup_archive.py"
PROFILE = "cms-rsa-oaep-sha256-aes256gcm-v1"


def key_pair(folder):
    folder.mkdir(mode=0o700)
    cert, key = folder / "cert.pem", folder / "recovery.pem"
    subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:3072", "-nodes",
                    "-subj", "/CN=synthetic-recovery", "-days", "1",
                    "-keyout", key, "-out", cert], stdout=subprocess.DEVNULL,
                   stderr=subprocess.DEVNULL, check=True, timeout=60)
    cert.chmod(0o600)
    key.chmod(0o600)
    return cert, key


def run(action, source, destination, key, digest):
    return subprocess.run([sys.executable, "-I", "-B", SCRIPT, action, "--profile", PROFILE,
                           "--input", source, "--output", destination, "--key-material", key,
                           "--approved-sha256", digest], capture_output=True, text=True, timeout=60)


def digest(path):
    with path.open("rb") as file:
        return hashlib.file_digest(file, "sha256").hexdigest()


class ArchivePolicy(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.root = Path(self.directory.name).resolve()
        self.cert, self.key = key_pair(self.root / "custodian")
        self.input = self.root / "snapshot"
        self.input.write_bytes(os.urandom(524288))
        self.input.chmod(0o600)
        self.archive, self.recovered = self.root / "archive", self.root / "recovered"

    def protect(self):
        result = run("protect", self.input, self.archive, self.cert, digest(self.cert))
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(digest(self.archive), result.stdout.strip())

    def test_recover_exact_archive_without_overwrite(self):
        self.protect()
        result = run("recover", self.archive, self.recovered, self.key, digest(self.archive))
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(digest(self.input), digest(self.recovered))
        self.assertEqual(0, self.recovered.stat().st_mode & 0o077)
        for action, source, destination, material, pin in [
                ("protect", self.input, self.archive, self.cert, digest(self.cert)),
                ("recover", self.archive, self.recovered, self.key, digest(self.archive))]:
            before = digest(destination)
            self.assertNotEqual(0, run(action, source, destination, material, pin).returncode)
            self.assertEqual(before, digest(destination))

    def test_wrong_recipient_modified_bytes_and_untrusted_digest_deny(self):
        self.assertNotEqual(0, run("protect", self.input, self.archive, self.cert, "0"*64).returncode)
        self.assertFalse(self.archive.exists())
        self.protect()
        _, wrong = key_pair(self.root / "other")
        for material, pin in [(wrong, digest(self.archive)), (self.key, "0"*64)]:
            self.assertNotEqual(0, run("recover", self.archive, self.recovered, material, pin).returncode)
            self.assertFalse(self.recovered.exists())
        corrupted = bytearray(self.archive.read_bytes())
        corrupted[len(corrupted)//2] ^= 0x40
        self.archive.write_bytes(corrupted)
        self.assertNotEqual(0, run("recover", self.archive, self.recovered, self.key, digest(self.archive)).returncode)
        self.assertFalse(self.recovered.exists())

    def test_writable_ancestor_denied(self):
        shared = self.root / "shared"
        shared.mkdir()
        shared.chmod(0o777)
        destination = shared / "private"
        destination.mkdir(mode=0o700)
        output = destination / "archive"
        self.assertNotEqual(0, run("protect", self.input, output, self.cert, digest(self.cert)).returncode)
        self.assertFalse(output.exists())

    def test_redirected_or_readable_key_denied(self):
        self.protect()
        link = self.key.with_suffix(".link")
        link.symlink_to(self.key)
        self.assertNotEqual(0, run("recover", self.archive, self.recovered, link, digest(self.archive)).returncode)
        self.key.chmod(0o644)
        self.assertNotEqual(0, run("recover", self.archive, self.recovered, self.key, digest(self.archive)).returncode)
        self.assertFalse(self.recovered.exists())


if __name__ == "__main__":
    unittest.main()
