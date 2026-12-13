"""A successful backend exit must not publish an empty CMS archive."""
import hashlib
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


SCRIPT = Path(__file__).resolve().parents[3] / "scripts/postgresql/backup_archive.py"


@unittest.skipUnless(os.name == "posix" and Path("/dev/fd").is_dir(), "POSIX archive adapter")
class ArchiveOutput(unittest.TestCase):
    def test_empty_cms_output_is_not_published(self):
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch).resolve()
            openssl = root / "openssl"
            openssl.write_text("#!/bin/sh\nexit 0\n", encoding="utf-8")
            openssl.chmod(0o700)
            source, certificate, archive = (root / name for name in ("source", "public.pem", "archive.cms"))
            for path, data in ((source, b"synthetic backup"), (certificate, b"synthetic certificate")):
                path.touch(mode=0o600)
                path.write_bytes(data)
            pin = hashlib.sha256(certificate.read_bytes()).hexdigest()
            result = subprocess.run(
                [sys.executable, "-I", "-B", SCRIPT, "protect",
                 "--profile", "cms-rsa-oaep-sha256-aes256gcm-v1",
                 "--input", source, "--output", archive,
                 "--key-material", certificate, "--approved-sha256", pin],
                env={**os.environ, "PATH": os.fspath(root)},
                capture_output=True, text=True, timeout=10,
            )
            self.assertEqual(1, result.returncode)
            self.assertEqual("", result.stdout)
            self.assertIn("OpenSSL produced no CMS archive", result.stderr)
            self.assertFalse(archive.exists())
