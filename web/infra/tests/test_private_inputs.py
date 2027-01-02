import importlib.util
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

spec = importlib.util.spec_from_file_location("validate_inputs", Path(__file__).resolve().parents[1]/"tools/validate_inputs.py")
inputs = importlib.util.module_from_spec(spec)
spec.loader.exec_module(inputs)


class PrivateVariableTests(unittest.TestCase):
    account = "111111111111"
    reader = f"arn:aws:iam::{account}:role/independent-reader"
    admin = f"arn:aws:iam::{account}:role/infra-admin"
    production = {"account_id": account, "cloudflare_account_id": "a"*32, "zone_id": "b"*32,
                  "prefix": "sample-host", "notification_email": "alerts@example.org", "audit_reader_roles": [reader]}
    bootstrap = {"account_id": account, "bucket_name": "sample-state", "state_access_roles": [admin],
                 "prefix": "sample-host", "notification_email": "ops@example.org",
                 "audit_key_admin_roles": [admin], "audit_reader_roles": [reader]}

    def check(self, root, value):
        with TemporaryDirectory() as directory:
            path = Path(directory)/"config.tfvars.json"
            path.write_text(value if isinstance(value, str) else json.dumps(value))
            return inputs.validate_inputs(root, path, self.account, "eu-west-2")

    def test_private_bootstrap_zone_and_initial_production(self):
        for root, values in (("bootstrap", self.bootstrap), ("zone", {"account_id": "a"*32, "zone_id": "b"*32}), ("production", self.production)):
            with self.subTest(root=root):
                self.assertEqual(self.check(root, values), values)

    def test_cross_account_role_and_merged_evidence_access_are_rejected(self):
        for roles in ([], [self.admin], [self.reader.replace(self.account, "222222222222")],
                      [f"arn:aws:iam::{self.account}:role/sample-host-deployment-role"]):
            with self.subTest(roles=roles), self.assertRaises(ValueError):
                self.check("bootstrap", {**self.bootstrap, "audit_reader_roles": roles})

    def test_hosting_account_target_budget_missing_or_ambiguous_inputs(self):
        for change in ({"account_id":"222222222222"}, {"domain":"elsewhere.invalid"}, {"region":"us-east-1"},
                       {"zone_id":"0"*32}, {"budget_usd":10}, {"notification_email":"replace@example.invalid"},
                       {"enable_dnssec":"false"}, {"typo": True}, {"ttl": True}, {"deployment":{"repository_id":"1"}}):
            with self.subTest(field=list(change)), self.assertRaises(ValueError):
                self.check("production", {**self.production, **change})
        with self.assertRaisesRegex(ValueError, "Missing.*bucket_name"):
            self.check("bootstrap", {key: value for key, value in self.bootstrap.items() if key != "bucket_name"})
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            self.check("zone", '{"account_id":"a","account_id":"b"}')

    def test_adjustable_waf_threshold_and_pinned_deployment_identity(self):
        values = {**self.production, "waf_requests_per_five_minutes": 2500, "deployment":{
            "owner_actor_id":"635129","repository_owner_id":"373548068","repository_id":"1481393647",
            "repository_name":"confluxor","controller_branch":"main","controller_sha":"a"*40}}
        self.assertEqual(self.check("production", values), values)
        for field, invalid in (("owner_actor_id", "373548068"), ("repository_owner_id", "635129"),
                               ("repository_id", "123456"), ("repository_name", "orchestrix"),
                               ("repository_name", "*"), ("controller_branch", "dev"),
                               ("controller_sha", "HEAD"), ("controller_sha", "a"*39 + "?")):
            with self.subTest(field=field, invalid=invalid), self.assertRaisesRegex(ValueError, "deployment"):
                self.check("production", {**values, "deployment": {**values["deployment"], field: invalid}})
        legacy = dict(values["deployment"])
        del legacy["repository_owner_id"]
        with self.assertRaisesRegex(ValueError, "deployment"):
            self.check("production", {**values, "deployment": legacy})
