import gzip
import importlib.util
import json
from datetime import datetime, timedelta, timezone
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
from unittest import TestCase, mock


spec = importlib.util.spec_from_file_location("verify_edge_logs", Path(__file__).resolve().parents[1]/"tools/verify_edge_logs.py")
logs = importlib.util.module_from_spec(spec)
spec.loader.exec_module(logs)


class EdgeLogTests(TestCase):
    def setUp(self):
        folder = TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.args = SimpleNamespace(account="111111111111", distribution_id="E123EXAMPLE",
                                    delivery_id="ABCDE", bucket="synthetic-evidence", region="eu-west-2",
                                    kms_key_arn="arn:aws:kms:eu-west-2:111111111111:key/test-key",
                                    wait_minutes=1, recheck=None, receipt=Path(folder.name)/"proof.json")
        self.sent = datetime.now(timezone.utc).replace(microsecond=0)
        self.ident = "test-request-id-synthetic="
        self.edge = "d12345.cloudfront.net"
        self.arn = "arn:aws:cloudfront::111111111111:distribution/E123EXAMPLE"
        self.key = "AWSLogs/111111111111/CloudFront/synthetic.gz"
        dest = "arn:aws:logs:us-east-1:111111111111:delivery-destination:example"
        self.fields = "date time cs-method sc-status sc-bytes x-edge-result-type time-taken x-edge-request-id"
        self.configuration = {
            "get-distribution": {"Distribution": {"ARN": self.arn, "Status": "Deployed", "DomainName": self.edge,
                                                 "DistributionConfig": {"Enabled": True, "Aliases": {"Items": ["confluxor.io"]}}}},
            "get-delivery": {"delivery": {"id": "ABCDE", "deliveryDestinationArn": dest, "deliverySourceName": "example",
                                          "recordFields": self.fields.split(), "fieldDelimiter": "\t"}},
            "get-delivery-source": {"deliverySource": {"resourceArns": [self.arn], "logType": "ACCESS_LOGS"}},
            "get-delivery-destination": {"deliveryDestination": {"arn": dest, "deliveryDestinationType": "S3",
                                         "outputFormat": "w3c", "deliveryDestinationConfiguration": {
                                         "destinationResourceArn": "arn:aws:s3:::synthetic-evidence"}}},
        }
        self.header = "#Fields: " + self.fields
        self.line = "\t".join([self.sent.date().isoformat(), self.sent.strftime("%H:%M:%S"), "GET", "200", "42",
                                "Hit", "0.001", "test-request-id-synthetic%3D"])
        self.calls = []

    def api(self, region, service, command, *args):
        self.calls.append((command, args))
        if command in self.configuration:
            self.assertEqual(region, "us-east-1")
            return self.configuration[command]
        self.assertEqual(region, "eu-west-2")
        self.assertIn("--expected-bucket-owner", args)
        if command == "list-objects-v2":
            if "--continuation-token" not in args:
                return {"IsTruncated": True, "NextContinuationToken": "second"}
            return {"Contents": [{"Key": self.key, "Size": 100, "ETag": '"expected"', "LastModified": self.sent.isoformat()}]}
        payload = gzip.compress((self.header + "\n" + self.line + "\n").encode(), mtime=0)
        if command == "head-object":
            return {"ContentLength":len(payload), "VersionId":"first", "ServerSideEncryption":"aws:kms",
                    "SSEKMSKeyId":"arn:aws:kms:eu-west-2:111111111111:key/test-key"}
        self.assertEqual(command, "get-object")
        self.assertIn("--version-id", args)
        Path(args[-1]).write_bytes(payload)
        return {}

    def test_matching_realistic_w3c_and_version_recheck(self):
        with mock.patch.object(logs, "aws", self.api), mock.patch.object(logs, "probe", return_value=(self.sent, self.ident)) as probe:
            logs.verify(self.args)
            entry = json.loads(self.args.receipt.read_text())
            self.assertEqual(entry["object"]["version"], "first")
            self.assertEqual(entry["object"]["key"], self.key)
            self.args.recheck = self.args.receipt
            logs.verify(self.args)
            probe.assert_called_once_with(self.edge)
            self.assertEqual([r[0] for r in self.calls].count("get-object"), 2)

    def test_wrong_source_or_delivery_field_blocks_before_probe(self):
        with mock.patch.object(logs, "aws", self.api), mock.patch.object(logs, "probe") as probe:
            self.configuration["get-delivery-source"]["deliverySource"]["resourceArns"] = [self.arn+"7"]
            with self.assertRaisesRegex(ValueError, "does not log"): logs.verify(self.args)
            self.configuration["get-delivery-source"]["deliverySource"]["resourceArns"] = [self.arn]
            self.configuration["get-delivery"]["delivery"]["recordFields"].append("c-ip")
            with self.assertRaisesRegex(ValueError, "minimized"): logs.verify(self.args)
            probe.assert_not_called()

    def test_other_request_wrong_time_status_or_private_fields(self):
        path = self.args.receipt.parent/"log"
        path.write_text(self.header+"\n"+self.line+"\n")
        self.assertFalse(logs.log_matches(path, "another-request-id", self.sent))
        with self.assertRaisesRegex(ValueError, "time or response"):
            logs.log_matches(path, self.ident, self.sent - timedelta(hours=2))
        path.write_text(self.header+"\n"+self.line.replace("\t200\t", "\t404\t")+"\n")
        with self.assertRaisesRegex(ValueError, "time or response"): logs.log_matches(path, self.ident, self.sent)
        path.write_text(self.header+" c-ip\n")
        with self.assertRaisesRegex(ValueError, "Unexpected log fields"): logs.log_matches(path, self.ident, self.sent)

    def test_reject_foreign_prefix_wrong_key_and_stale_or_tampered_receipt(self):
        with mock.patch.object(logs, "aws", self.api), mock.patch.object(logs, "probe", return_value=(self.sent,self.ident)):
            with self.assertRaisesRegex(ValueError, "outside"):
                logs.inspect_object(self.args, "trail/AWSLogs/wrong", "", self.sent, self.ident)
            with mock.patch.object(self.args, "kms_key_arn", self.args.kms_key_arn + "different"), self.assertRaisesRegex(ValueError, "encryption key"):
                logs.verify(self.args)
            logs.verify(self.args)
            self.args.recheck = self.args.receipt
            entry = json.loads(self.args.receipt.read_text())
            entry["object"]["sha256"] = "0"*64
            self.args.receipt.write_text(json.dumps(entry))
            with self.assertRaisesRegex(ValueError, "differs"): logs.verify(self.args)
            entry["sent"] = (self.sent-timedelta(days=2)).isoformat()
            self.args.receipt.write_text(json.dumps(entry))
            with self.assertRaisesRegex(ValueError, "24 hours"): logs.verify(self.args)

    def test_timeout_does_not_create_evidence(self):
        self.args.wait_minutes = 0
        with mock.patch.object(logs, "aws", self.api), mock.patch.object(logs, "probe", return_value=(self.sent,"other")):
            with self.assertRaisesRegex(ValueError, "has not delivered"): logs.verify(self.args)
        self.assertFalse(self.args.receipt.exists())

    def test_tls_probe_uses_apex_name_and_mapped_transport(self):
        reply = SimpleNamespace(stdout=b"HTTP/1.1 200 OK\r\nX-Amz-Cf-Id: test-request-id\r\n\r\n")
        with mock.patch.object(logs.subprocess, "run", return_value=reply) as invoke:
            _, ident = logs.probe(self.edge)
            self.assertEqual(ident, "test-request-id")
            argv = invoke.call_args.args[0]
            self.assertIn(f"confluxor.io:443:{self.edge}:443", argv)
            self.assertEqual(argv[-1], "https://confluxor.io/robots.txt")
            self.assertNotIn("--insecure", argv)
            reply.stdout = b"HTTP/1.1 404 Not Found\r\nX-Amz-Cf-Id: test-request-id\r\n\r\n"
            with self.assertRaisesRegex(ValueError, "HTTP 200"): logs.probe(self.edge)
