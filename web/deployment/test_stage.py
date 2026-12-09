import copy
import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import MagicMock, patch

import artifact
import publish
import readiness
import smoke
from test_delivery import fixture, MemoryStore


class StagedDelivery(unittest.TestCase):
    region = "eu-west-2"
    account = "123456789012"
    revision = "4" * 40
    edge = "d123test.cloudfront.net"
    distribution = "ESTAGED123"
    site = "stage-content"
    archive = "stage-archive"

    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.files = fixture(Path(work.name))
        self.payload = artifact.pack(Path(work.name), self.revision)
        self.digest = artifact.sha(self.payload)
        self.api = MemoryStore()
        self.api.site, self.api.archive, self.api.distribution = self.site, self.archive, self.distribution
        self.api.load_record = lambda key: self.api.records[key]
        self.api.check_initial_origin = lambda: artifact.require(not self.api.objects, "empty dedicated origin")
        self.checked = []

    def dispatch(self, action, *, digest=None, public_check=None, edge_check=None):
        publish.dispatch(self.api, action, self.revision, digest or self.digest,
                         public_check or (lambda doc: self.checked.append("public")),
                         edge_check or (lambda doc: self.checked.append("pinned")), self.payload)

    def test_empty_site_can_only_be_staged_before_canonical_dns_publication(self):
        with self.assertRaisesRegex(ValueError, "requires stage"):
            self.dispatch("publish")
        with self.assertRaises(ValueError):
            self.dispatch("activate")
        self.api.objects["unrelated.txt"] = b"existing"
        with self.assertRaisesRegex(ValueError, "empty dedicated"):
            self.dispatch("stage")
        self.assertEqual({"unrelated.txt": b"existing"}, self.api.objects)
        self.api.objects.clear()
        self.assertEqual(0, self.api.syncs)
        real = publish.AWS(self.site, self.archive, self.distribution)
        config = {"Enabled": True, "Aliases": {"Items": ["www.confluxor.io", "confluxor.io"]},
                  "Origins": {"Items": [{"DomainName": f"{self.site}.s3.{self.region}.amazonaws.com",
                                        "Id": "origin", "OriginAccessControlId": "oac"}]},
                  "DefaultCacheBehavior": {"TargetOriginId": "origin"}}
        model = {"Status": "InProgress", "Id": self.distribution, "DomainName": self.edge, "DistributionConfig": config}
        listing = {"KeyCount": 0}
        real.cli = lambda service, command, *args: {"Distribution": model} if command == "get-distribution" else listing
        with patch.dict("os.environ", {"AWS_REGION": self.region}):
            with self.assertRaisesRegex(ValueError, "deployed distribution"):
                real.check_initial_origin()
            model["Status"] = "Deployed"
            real.check_initial_origin()
            listing["KeyCount"] = 1
            with self.assertRaisesRegex(ValueError, "empty dedicated"):
                real.check_initial_origin()
            config["Origins"]["Items"][0]["DomainName"] = "wrong-origin.s3.eu-west-2.amazonaws.com"
            with self.assertRaisesRegex(ValueError, "content bucket"):
                real.check_initial_origin()
        self.dispatch("stage")
        self.assertEqual(self.api.objects, self.files)
        self.assertEqual(self.checked, ["pinned"])
        self.assertEqual(self.api.state["staged"], {"digest": self.digest, "revision": self.revision})

    def test_frozen_stage_refuses_intervening_publish_rollback_recovery_and_different_artifact(self):
        self.dispatch("stage")
        initial = copy.deepcopy(self.api.state)
        for action in ("publish", "rollback", "recover"):
            with self.subTest(action=action), self.assertRaisesRegex(ValueError, "frozen"):
                self.dispatch(action)
        for action in ("stage", "activate"):
            with self.subTest(action=action), self.assertRaisesRegex(ValueError, "frozen"):
                self.dispatch(action, digest="1" * 64)
        self.dispatch("stage")
        self.assertEqual(self.api.syncs, 1)
        self.assertEqual(self.api.state, initial)
        self.assertEqual(self.checked, ["pinned", "pinned"])

    def test_public_activation_failure_leaves_full_stage_frozen_and_can_be_retried(self):
        self.dispatch("stage")
        with self.assertRaisesRegex(ValueError, "old origin"):
            self.dispatch("activate", public_check=lambda doc: artifact.require(False, "old origin"))
        self.assertIn("staged", self.api.state)
        self.dispatch("activate")
        self.assertEqual(self.checked, ["pinned", "public"])
        publish.require_activated(self.api, self.api.state, self.revision, self.digest)
        self.dispatch("activate")
        self.assertEqual(self.checked, ["pinned", "public", "public"])
        self.assertEqual(self.api.syncs, 1)

    def test_interrupted_initial_stage_recovers_on_edge_while_dns_stays_untouched(self):
        def interrupt(doc):
            raise KeyboardInterrupt()
        with self.assertRaises(KeyboardInterrupt):
            self.dispatch("stage", edge_check=interrupt)
        self.assertEqual("stage", self.api.state["pending"]["action"])
        self.dispatch("recover")
        self.assertEqual(self.checked, ["pinned"])
        self.assertEqual(self.api.objects, {})
        self.assertEqual(self.api.state, {"current": None, "previous": None})

    def prepare_operator(self):
        self.dispatch("stage")
        arn = f"arn:aws:cloudfront::{self.account}:distribution/{self.distribution}"
        origin = f"{self.site}.s3.{self.region}.amazonaws.com"
        self.config = {"Aliases": {"Items": ["confluxor.io", "www.confluxor.io"]},
                       "Origins": {"Items": [{"DomainName": origin, "Id": "private-origin",
                                             "S3OriginConfig": {"OriginAccessIdentity": ""}, "OriginAccessControlId": "oac"}]},
                       "CacheBehaviors": {"Quantity": 0},
                       "DefaultCacheBehavior": {"TargetOriginId": "private-origin", "ViewerProtocolPolicy": "redirect-to-https"}}
        self.api.distribution_info = lambda: {"ARN": arn, "DomainName": self.edge, "DistributionConfig": self.config}
        self.grant = {"Effect": "Allow", "Principal": {"Service": "cloudfront.amazonaws.com"},
                      "Action": "s3:GetObject", "Resource": f"arn:aws:s3:::{self.site}/*",
                      "Condition": {"StringEquals": {"AWS:SourceArn": arn}}}
        self.oac = {"OriginAccessControlOriginType": "s3", "SigningProtocol": "sigv4", "SigningBehavior": "always"}
        self.block = dict.fromkeys(("BlockPublicAcls", "IgnorePublicAcls", "BlockPublicPolicy", "RestrictPublicBuckets"), True)
        def cli(service, action, *args):
            if action == "get-bucket-policy":
                return {"Policy": json.dumps({"Statement": [self.grant]})}
            return {"get-caller-identity": {"Account": self.account}, "head-bucket": {},
                    "list-objects-v2": {"Contents": [{"Key": k} for k in self.api.objects]},
                    "get-origin-access-control": {"OriginAccessControl": {"Id": "oac", "OriginAccessControlConfig": self.oac}},
                    "get-public-access-block": {"PublicAccessBlockConfiguration": self.block},
                    "get-bucket-policy-status": {"PolicyStatus": {"IsPublic": False}}}[action]
        self.api.cli = cli
        self.api.read = lambda bucket, key: (self.api.objects[key], "ETag")

    def gate(self, phase, *, check=None):
        return readiness.readiness(self.api, phase, self.revision, self.digest, self.region, self.account,
                                   check_endpoint=check or (lambda doc, origin, edge: self.checked.append(edge)))

    def test_read_only_gates_match_sealed_bytes_at_origin_edge_then_public_dns(self):
        self.prepare_operator()
        initial = self.api.journal()
        pre, post = self.gate("pre-cutover"), self.gate("post-cutover")
        self.assertEqual(pre["publication_state"], "public-prelaunch")
        self.assertEqual(self.checked, ["pinned", self.edge, None])
        self.assertEqual(post["objects_verified"], len(self.files))
        self.assertEqual(initial, self.api.journal())
        self.dispatch("activate")
        self.gate("post-cutover")
        with self.assertRaisesRegex(ValueError, "frozen"):
            self.gate("pre-cutover")
        self.api.records[self.api.state["activation_record"]]["digest"] = "0" * 64
        with self.assertRaisesRegex(ValueError, "identity differs"):
            self.gate("post-cutover")

    def test_wrong_origin_bytes_extra_file_or_missing_freeze_fail_gate(self):
        self.prepare_operator()
        self.api.objects["index.html"] = b"old origin"
        with self.assertRaisesRegex(ValueError, "Origin bytes"):
            self.gate("pre-cutover")
        self.api.objects["index.html"] = self.files["index.html"]
        self.api.objects["extra.html"] = b"unapproved"
        with self.assertRaisesRegex(ValueError, "inventory"):
            self.gate("pre-cutover")
        self.api.state.pop("staged")
        with self.assertRaisesRegex(ValueError, "frozen"):
            self.gate("pre-cutover")

    def test_gate_rejects_wrong_grant_incomplete_block_or_unsigned_origin(self):
        self.prepare_operator()
        self.grant["Condition"]["StringEquals"]["AWS:SourceArn"] += "OTHER"
        with self.assertRaisesRegex(ValueError, "exclusive"):
            self.gate("pre-cutover")
        self.oac["SigningBehavior"] = "never"
        with self.assertRaisesRegex(ValueError, "SigV4"):
            self.gate("pre-cutover")
        self.oac["SigningBehavior"] = "always"
        self.block["IgnorePublicAcls"] = False
        with self.assertRaisesRegex(ValueError, "public-access"):
            self.gate("pre-cutover")
        self.config["Origins"]["Items"][0]["OriginPath"] = "/another-site"
        with self.assertRaisesRegex(ValueError, "private HTTPS-controlled"):
            self.gate("pre-cutover")

    def test_journal_generation_change_after_endpoint_check_invalidates_result(self):
        self.prepare_operator()
        def race(doc, origin, edge):
            self.api.etag += 1
        with self.assertRaisesRegex(ValueError, "journal changed"):
            self.gate("pre-cutover", check=race)

    def test_pinned_transport_uses_original_http_host_and_validates_original_tls_name(self):
        import io
        sent = []
        with patch("smoke.socket.create_connection") as dial, patch("smoke.ssl.create_default_context") as secure:
            sock = MagicMock()
            sock.makefile.return_value = io.BytesIO(b"HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok")
            sock.sendall.side_effect = sent.append
            secure.return_value.wrap_socket.return_value = sock
            status, _, data = smoke.request("https://confluxor.io/features/?x=1", edge=self.edge)
            self.assertEqual((status, data), (200, b"ok"))
            dial.assert_called_once_with((self.edge, 443), timeout=20)
            secure.return_value.wrap_socket.assert_called_once_with(dial.return_value, server_hostname="confluxor.io")
            self.assertIn(b"Host: confluxor.io\r\n", b"".join(sent))
            self.assertIn(b"GET /features/?x=1 HTTP/1.1", b"".join(sent))
        with self.assertRaisesRegex(ValueError, "distribution hostname"):
            smoke.request("https://confluxor.io/", edge="127.0.0.1")

    def test_staging_uses_same_qualification_workflow_provenance_as_routine_publish(self):
        path = Path(__file__).resolve().parents[2] / ".github/workflows"
        workflow = next(path.glob("website-publish.yml*")).read_text()
        gates = ["Check qualification provenance", "Fetch immutable qualified envelope",
                 "Check the exact owner-reviewed artifact before requesting AWS credentials"]
        for name in gates:
            section = workflow.split("name: " + name, 1)[1].split("\n      - name:", 1)[0]
            self.assertIn("if: inputs.operation == 'publish' || inputs.operation == 'stage'", section)
        self.assertIn('if [[ "$ACTION" = publish || "$ACTION" = stage ]]', workflow)
