"""Rehearse controlled backup recipient migration after a real interruption between phases."""
import hashlib
import multiprocessing
import os
from pathlib import Path
import tempfile
import unittest

from test_v06_archive import digest, key_pair, run


def recover_then_wait(archive, staged, prior_key, approved, ready):
    result = run("recover", archive, staged, prior_key, approved)
    ready.send(result.returncode == 0)
    ready.recv()


class RecipientRotation(unittest.TestCase):
    def test_resume_from_private_staging_and_revoke_old_reader(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            original = os.urandom(32768)
            plain = root / "snapshot"
            plain.write_bytes(original)
            plain.chmod(0o600)
            old_cert, old_key = key_pair(root / "initial-custodian")
            new_cert, new_key = key_pair(root / "replacement-custodian")
            prior, migrated = root / "initial.cms", root / "replacement.cms"
            self.assertEqual(0, run("protect", plain, prior, old_cert, digest(old_cert)).returncode)
            plain.unlink()
            approved = digest(prior)
            staged = root / "private-staging"
            ctx = multiprocessing.get_context("spawn")
            receiver, sender = ctx.Pipe()
            process = ctx.Process(target=recover_then_wait, args=(prior, staged, old_key, approved, sender))
            process.start()
            try:
                self.assertTrue(receiver.poll(30) and receiver.recv())
                process.kill()
                process.join(timeout=10)
                self.assertFalse(process.is_alive())
                self.assertLess(process.exitcode, 0)
            finally:
                if process.is_alive():
                    process.kill()
                    process.join(timeout=10)
                receiver.close()
                sender.close()
            self.assertFalse(migrated.exists())
            self.assertEqual(approved, digest(prior))
            self.assertEqual(0, staged.stat().st_mode & 0o077)
            expected = hashlib.sha256(original).hexdigest()
            self.assertEqual(expected, digest(staged))
            self.assertEqual(0, run("protect", staged, migrated, new_cert, digest(new_cert)).returncode)
            staged.unlink()
            replacement_digest = digest(migrated)
            self.assertNotEqual(0, run("recover", migrated, staged, old_key, replacement_digest).returncode)
            self.assertFalse(staged.exists())
            # Prior key is now unavailable. Recover only from the new custodian's material.
            old_key.unlink()
            self.assertEqual(0, run("recover", migrated, staged, new_key, replacement_digest).returncode)
            self.assertEqual(expected, digest(staged))
            self.assertEqual(approved, digest(prior))


if __name__ == "__main__":
    unittest.main()
