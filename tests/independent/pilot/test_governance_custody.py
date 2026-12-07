"""Contract tests without a cloud account or any remote side effects."""
from dataclasses import replace
from datetime import datetime, timedelta, timezone
import hashlib
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "scripts/postgresql"))
from governance_custody import RetainedVersion, verify_custody


class CustodyStore:
    def __init__(self, retention, data):
        self.retention = retention
        self.data = data
        self.reads = []

    def get_retention(self, key, version):
        self.reads.append((key, version))
        return self.retention

    def retrieve(self, key, version, destination):
        self.reads.append((key, version))
        destination.write_bytes(self.data)
        return self.retention.version


class CustodyContract(unittest.TestCase):
    def test_exact_version_retention_and_bytes(self):
        version = "immutable-version"
        key = "governance/synthetic"
        data = b"sealed synthetic archive"
        approved = hashlib.sha256(data).hexdigest()
        minimum = datetime.now(timezone.utc) + timedelta(days=1)
        retention = RetainedVersion(version, minimum, True)
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp).resolve()
            store = CustodyStore(retention, data)
            self.assertEqual(retention, verify_custody(store, key, version, approved, minimum, work))
            self.assertEqual([(key, version), (key, version)], store.reads)
            self.assertEqual([], list(work.iterdir()))
            for evidence, ciphertext in (
                (replace(retention, version="latest"), data),
                (replace(retention, non_shortenable=False), data),
                (replace(retention, retain_until=minimum - timedelta(seconds=1)), data),
                (retention, b"modified archive"),
            ):
                with self.subTest(evidence=evidence):
                    with self.assertRaises(ValueError):
                        verify_custody(CustodyStore(evidence, ciphertext), key, version, approved, minimum, work)
                    self.assertEqual([], list(work.iterdir()))
