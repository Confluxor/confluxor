"""Contract tests without a cloud account or any remote side effects."""
from dataclasses import replace
from datetime import datetime, timedelta, timezone
import hashlib
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch
from subprocess import CompletedProcess

sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "scripts/postgresql"))
from governance_custody import RetainedVersion, S3CustodyStore, verify_custody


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

    def test_s3_adapter_reads_only_the_owner_pinned_version(self):
        until = datetime.now(timezone.utc) + timedelta(days=2)
        data = b"sealed object"
        owner = "000000000001"
        version = "pinned-version"

        def aws(command, **options):
            self.assertEqual("true", options["env"]["AWS_IGNORE_CONFIGURED_ENDPOINT_URLS"])
            self.assertEqual(command[command.index("--version-id") + 1], version)
            self.assertEqual(command[command.index("--expected-bucket-owner") + 1], owner)
            self.assertEqual(command[command.index("--profile") + 1], "custodian-test")
            if "get-object-retention" in command:
                return CompletedProcess(command, 0,
                    '{"Retention":{"Mode":"COMPLIANCE","RetainUntilDate":"' + until.isoformat() + '"}}', "")
            self.assertIn("get-object", command)
            Path(command[-1]).write_bytes(data)
            return CompletedProcess(command, 0, '{"VersionId":"' + version + '"}', "")

        with tempfile.TemporaryDirectory() as tmp, patch("governance_custody.shutil.which", return_value="/fake/aws"), \
                patch("governance_custody.subprocess.run", side_effect=aws) as calls:
            store = S3CustodyStore("custody-test", owner, "eu-west-2", "custodian-test")
            proof = verify_custody(store, "governance/test", version, hashlib.sha256(data).hexdigest(),
                                   until, Path(tmp).resolve())
            self.assertTrue(proof.non_shortenable)
            self.assertEqual(2, calls.call_count)
