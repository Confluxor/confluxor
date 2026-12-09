import importlib.util
import json
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
from unittest import TestCase, mock

from test_operator import op

spec = importlib.util.spec_from_file_location("cutover", Path(__file__).resolve().parents[1]/"tools/cutover.py")
cutover = importlib.util.module_from_spec(spec)
spec.loader.exec_module(cutover)


class CutoverTests(TestCase):
    def setUp(self):
        work = TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.args = SimpleNamespace(plan=Path(work.name)/"traffic.json", command="activate",
                                    cf_account="a"*32, zone="b"*32, edge="d111111.cloudfront.net", ttl=300,
                                    revision="1"*40, digest="2"*64, distribution="D123456789",
                                    bucket="content-local", archive="archive-local", account="1"*12,
                                    region="eu-west-2", delivery_id="id", log_bucket="evidence-local",
                                    kms_key_arn="key", authorise_restore="confluxor.io")
        self.args.log_receipt = Path(work.name)/"log.json"
        self.args.log_receipt.write_text("{}")
        before = [("A", "192.0.2.1"), ("AAAA", "2001:db8::1")]
        self.before = [{"id": str(i), "record": dict(name="confluxor.io", type=t, content=c,
                         ttl=120, proxied=False, tags=["service:old"], comment="old site")} for i,(t,c) in enumerate(before)]
        self.state = list(self.before)
        self.calls = []
        def check(args, phase):
            self.calls.append(phase)
            return {"phase":phase}
        def batch(path, body):
            self.calls.append("batch")
            self.assertTrue(path.endswith("/dns_records/batch"))
            self.state = [r for r in self.state if {"id":r["id"]} not in body["deletes"]]
            self.state.extend({"id":str(i+10),"record":r} for i,r in enumerate(body["posts"]))
        for target, function in (("current",lambda *_: self.state),("operator_check",check),
                                 ("cf",batch),("check_logs",lambda *_: self.calls.append("log-recheck"))):
            patch = mock.patch.object(cutover,target,side_effect=function); patch.start(); self.addCleanup(patch.stop)
        cutover.plan_traffic(self.args)
        self.args.owner_approved_sha256 = cutover.digest(self.args.plan)
        self.calls.clear()

    def test_precedes_activation_and_independent_normal_dns_verification(self):
        cutover.execute(self.args)
        self.assertEqual(self.calls, ["log-recheck","pre-cutover","batch","post-cutover"])
        self.assertEqual({r["record"]["name"] for r in self.state}, set(cutover.HOSTS))
        self.assertTrue(all(r["record"]["content"] == self.args.edge for r in self.state))

    def test_readiness_or_log_failure_prevents_first_dns_write(self):
        for name in ("operator_check", "check_logs"):
            with self.subTest(name=name), mock.patch.object(cutover, name, side_effect=ValueError("gate failed")):
                with self.assertRaises(ValueError):
                    cutover.execute(self.args)
                self.assertNotIn("batch", self.calls)

    def test_restore_returns_original_rrsets_with_ttl_metadata_and_absence(self):
        cutover.execute(self.args)
        self.args.command="restore"
        cutover.execute(self.args)
        self.assertEqual([r["record"] for r in self.state], [r["record"] for r in self.before])
        count = self.calls.count("batch")
        cutover.execute(self.args)
        self.assertEqual(self.calls.count("batch"),count)

    def test_drift_and_wrong_approval_are_refused(self):
        self.state=[]
        with self.assertRaisesRegex(ValueError,"drifted"):
            cutover.execute(self.args)
        self.args.owner_approved_sha256="a"*64
        with self.assertRaisesRegex(ValueError,"digest"):
            cutover.execute(self.args)
        self.assertNotIn("batch",self.calls)

    def test_uncertain_post_check_can_retry_without_overwriting(self):
        def check(plan, phase):
            if phase=="post-cutover":
                raise ValueError("stale recursive DNS")
        with mock.patch.object(cutover,"operator_check",side_effect=check), self.assertRaisesRegex(ValueError,"stale"):
            cutover.execute(self.args)
        self.args.command="verify"
        self.assertEqual(cutover.execute(self.args),{"phase":"post-cutover"})
        self.assertEqual(self.calls.count("batch"),1)

    def test_saved_terraform_plan_cannot_create_or_retarget_website_records(self):
        for action in ("create","update","delete","no-op"):
            change = dict(type="cloudflare_dns_record",name="site",mode="managed",change={"actions":[action]})
            raw=json.dumps({"format_version":"1.2","resource_changes":[change]})
            with mock.patch.object(op.subprocess,"check_output",return_value=raw):
                if action=="no-op": op.check_traffic_plan(Path("."),self.args.plan)
                else:
                    with self.assertRaisesRegex(ValueError,"staged"):
                        op.check_traffic_plan(Path("."),self.args.plan)

    def test_acm_and_first_hosting_cannot_be_applied_together(self):
        types = ("aws_acm_certificate_validation", "aws_cloudfront_distribution")
        changes = [{"type": t, "mode": "managed", "change": {"actions": ["create"]}} for t in types]
        raw = json.dumps({"format_version": "1.2", "resource_changes": changes})
        with mock.patch.object(op.subprocess, "check_output", return_value=raw), self.assertRaisesRegex(ValueError, "ACM"):
            op.check_traffic_plan(Path("."), self.args.plan)

    def test_flattened_legacy_edge_address_blocks_hosting(self):
        import io
        ranges = {"prefixes":[{"service":"CLOUDFRONT","ip_prefix":"192.0.2.0/24"}],
                  "ipv6_prefixes":[{"service":"CLOUDFRONT","ipv6_prefix":"2001:db8::/32"}]}
        with mock.patch.object(op,"urlopen",return_value=io.StringIO(json.dumps(ranges))), \
             mock.patch.object(op.socket,"getaddrinfo",return_value=[(0,0,0,"",("2001:db8::5",443))]), \
             self.assertRaisesRegex(ValueError,"routes through CloudFront"):
            op.ensure_separate_edge()

class TrafficInventoryTests(TestCase):
    def records(self, address):
        zone, account = "a"*32, "b"*32
        zone_reply = {"result":{"name":cutover.DOMAIN,"account":{"id":account},"id":zone,
                                "status":"active","type":"full"}}
        rows = [dict(name=cutover.DOMAIN,id="m",type="MX",content="mail.example.org"),
                dict(name=cutover.DOMAIN,id="x",type="TXT",content="verification"),
                dict(name=cutover.DOMAIN,id="a",type="A",content="192.0.2.22",ttl=300,proxied=False,**address)]
        def response(records):
            return {"result_info":{"total_count":len(records),"count":len(records),"page":1,"total_pages":1},
                    "result":records}
        with mock.patch.object(cutover,"cf",side_effect=[zone_reply,response(rows),response([])]):
            return cutover.current(zone,account)

    def test_unrelated_records_cannot_enter_the_dns_batch(self):
        snapshot = self.records({})
        self.assertEqual([r["id"] for r in snapshot],["a"])
        self.assertEqual(cutover.replacement(snapshot,[])["deletes"],[{"id":"a"}])

    def test_glue_or_private_routing_requires_separate_migration(self):
        for special in ({"meta":{"is_glue":True}},{"private_routing":True}):
            with self.subTest(special=special),self.assertRaises(ValueError):
                self.records(special)
