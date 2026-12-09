import importlib.util
import json
from unittest import mock
from pathlib import Path
import subprocess
import sys
import unittest

INFRA = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("hosting_permissions", INFRA / "iam/hosting_permissions.py")
hosting = importlib.util.module_from_spec(spec)
spec.loader.exec_module(hosting)
BASE = {"account": "1"*12, "region": "eu-west-2", "prefix": "example-website"}
UUID = "fee7121b-004e-45a2-85bb-71aa30ad33eb"


def grants(policy, action):
    return [s for s in policy if action in s["Action"]]


class HostingIdentityTests(unittest.TestCase):
    def test_plans_have_read_only_metadata_and_unknown_ids_cannot_acquire_update(self):
        policies = hosting.policies(BASE)
        for statement in policies["plan"]:
            for action in statement["Action"]:
                self.assertRegex(action, ":(Get|Describe|List|View)")
        for action in ["cloudfront:UpdateDistribution", "cloudfront:UpdateOriginAccessControl",
                       "cloudfront:UpdateCachePolicy", "cloudfront:UpdateResponseHeadersPolicy",
                       "cloudfront:AllowVendedLogDeliveryForResource", "logs:PutDeliverySource",
                       "logs:UpdateDeliveryConfiguration", "sns:Subscribe"]:
            self.assertFalse(grants(policies["apply"], action), action)
        self.assertEqual(grants(policies["apply"], "cloudfront:TagResource")[0]["Condition"]["Null"],
                         {"aws:TagKeys": "true"})

    def test_exact_enrolment_limits_log_source_and_update_to_reviewed_resources(self):
        ids = {"distribution": "E12345TEST", "origin_access_control": "E12345EXAMPLE",
               "headers_policy": UUID, "cache_policy": UUID, "delivery": "test-123", "certificate": UUID}
        policy = hosting.policies({**BASE, "edge_ids": ids})["apply"]
        dist = "arn:aws:cloudfront::111111111111:distribution/E12345TEST"
        self.assertEqual(grants(policy, "cloudfront:UpdateDistribution")[0]["Resource"], dist)
        self.assertEqual(grants(policy, "logs:PutDeliverySource")[0]["Condition"]["ForAllValues:ArnEquals"],
                         {"logs:LogGeneratingResourceArns": dist})
        self.assertTrue(all("*" not in arn for arn in grants(policy, "logs:UpdateDeliveryConfiguration")[0]["Resource"]))
        audit = hosting.policies({**BASE, "edge_ids": ids})["audit"]
        self.assertEqual(grants(audit, "cloudfront:GetDistribution")[0]["Resource"], dist)
        self.assertEqual(grants(audit, "logs:GetDelivery")[0]["Resource"],
                         "arn:aws:logs:us-east-1:111111111111:delivery:test-123")
        self.assertTrue(all("*" not in s["Resource"] for s in audit if s["Action"] != ["cloudtrail:ListPublicKeys"]))
        self.assertFalse(grants(policy, "cloudfront:CreateDistribution"))
        self.assertFalse(grants(policy, "logs:CreateDelivery"))
        for field in ids:
            with self.subTest(field=field), self.assertRaises(ValueError):
                hosting.policies({**BASE, "edge_ids": {field: "*"}})

    def test_domain_mailbox_and_alarm_routes_are_bounded(self):
        policy = hosting.policies({**BASE, "notification_email": "website@example.invalid"})["apply"]
        constraint = grants(policy, "acm:RequestCertificate")[0]["Condition"]
        self.assertEqual(set(constraint["ForAllValues:StringEquals"]["acm:DomainNames"]),
                         {"www.confluxor.io", "confluxor.io"})
        self.assertEqual(constraint["StringEquals"]["acm:ValidationMethod"], "DNS")
        self.assertEqual(grants(policy, "sns:Subscribe")[0]["Condition"]["StringEquals"],
                         {"sns:Protocol": "email", "sns:Endpoint": "website@example.invalid"})
        topic = "arn:aws:sns:eu-west-2:111111111111:example-website-evidence-access"
        self.assertEqual(grants(policy, "events:PutTargets")[0]["Condition"]["ForAllValues:ArnEquals"],
                         {"events:TargetArn": topic})
        self.assertTrue(grants(policy, "budgets:ModifyBudget")[0]["Resource"].endswith("budget/example-website-account-monthly"))

    def test_enrolment_plan_has_only_one_fixed_hosting_target(self):
        target = INFRA / "tools/operate.py"
        spec = importlib.util.spec_from_file_location("operate_site_plan", target)
        op = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(op)
        self.assertEqual(op.PLAN_TARGETS, {"plan-site": "module.site", "plan-certificate": "aws_acm_certificate_validation.viewer"})
        cli = subprocess.run([sys.executable, "-B", str(target), "plan-site", "--help"],
                             check=True, capture_output=True, text=True)
        self.assertIn("--vars", cli.stdout)
        self.assertNotIn("--target", cli.stdout)


    def test_first_distribution_and_v2_logging_require_separate_saved_plans(self):
        spec = importlib.util.spec_from_file_location("operate_stage", INFRA / "tools/operate.py")
        op = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(op)
        changes = [{"type": t, "mode": "managed", "change": {"actions": ["create"]}} for t in
                   ["aws_cloudfront_distribution", "aws_cloudwatch_log_delivery_source"]]
        with mock.patch.object(op.subprocess, "check_output", return_value=json.dumps(
                {"format_version": "1.2", "resource_changes": changes})), \
                mock.patch.object(op, "ensure_separate_edge") as dns, self.assertRaisesRegex(ValueError, "plan-site"):
            op.check_traffic_plan(Path("/synthetic"), Path("synthetic.plan"))
        dns.assert_not_called()


    def test_signed_evidence_validation_uses_only_regional_signing_keys_and_the_known_bucket(self):
        audit = hosting.policies(BASE)["audit"]
        public_keys = grants(audit, "cloudtrail:ListPublicKeys")
        self.assertEqual(len(public_keys), 1)
        self.assertEqual(public_keys[0]["Resource"], "*")
        self.assertEqual(public_keys[0]["Condition"]["StringEquals"], {"aws:RequestedRegion": "eu-west-2"})
        self.assertEqual(grants(audit, "s3:GetBucketLocation")[0]["Resource"],
                         "arn:aws:s3:::example-website-evidence")
        self.assertFalse(grants(audit, "cloudtrail:DescribeTrails"))
        self.assertFalse(grants(audit, "cloudtrail:UpdateTrail"))
