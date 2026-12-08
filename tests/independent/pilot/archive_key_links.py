"""Reject linked recovery authority inputs before creating a destination."""
import os
import unittest

from test_v06_archive import ArchivePolicy, digest, run


class ArchiveKeyLinks(ArchivePolicy):
    def test_linked_recipient_and_recovery_key(self):
        second_cert_name = self.root / "recipient-link"
        os.link(self.cert, second_cert_name)
        result = run("protect", self.input, self.archive, self.cert, digest(self.cert))
        self.assertEqual(1, result.returncode)
        self.assertFalse(self.archive.exists())
        second_cert_name.unlink()
        self.protect()
        second_key_name = self.root / "recovery-link"
        os.link(self.key, second_key_name)
        result = run("recover", self.archive, self.recovered, self.key, digest(self.archive))
        self.assertEqual(1, result.returncode)
        self.assertFalse(self.recovered.exists())
        second_key_name.unlink()
        self.assertEqual(0, run("recover", self.archive, self.recovered, self.key, digest(self.archive)).returncode)
        self.assertEqual(digest(self.input), digest(self.recovered))


def load_tests(loader, tests, pattern):
    return unittest.TestSuite([ArchiveKeyLinks("test_linked_recipient_and_recovery_key")])
