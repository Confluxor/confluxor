"""Owner IAM stack and production credential boundary, exercised entirely offline."""
from contextlib import ExitStack
from configparser import ConfigParser
from datetime import datetime, timedelta, timezone
from hashlib import sha256
import json
import os
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from unittest import TestCase, mock

INFRA = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(INFRA / "iam"))
import bootstrap
import website_profile as profile


def config():
    return json.loads((INFRA / "iam/config.example.json").read_text())


def permissions(stack, role):
    role_name = bootstrap.ROLE_NAMES[role]
    resources = stack["resource"]
    for key, attachment in resources["aws_iam_role_policy_attachment"].items():
        if attachment["role"] == role_name:
            doc = json.loads(resources["aws_iam_policy"][key]["policy"])
            yield from doc["Statement"]


class BootstrapTests(TestCase):
    def test_named_mfa_operator_only_and_no_credentials_created(self):
        resources = bootstrap.render(config())["resource"]
        self.assertEqual([r["name"] for r in resources["aws_iam_user"].values()], ["confluxor-website-operator"])
        for prohibited in ("aws_iam_access_key", "AdministratorAccess", "aws_iam_user_login_profile"):
            self.assertNotIn(prohibited, str(resources))
        trust = json.loads(resources["aws_iam_role"]["plan"]["assume_role_policy"])["Statement"][0]
        self.assertEqual(trust["Principal"]["AWS"],"arn:aws:iam::111111111111:user/confluxor-website-operator")
        self.assertEqual(trust["Condition"], {"Bool":{"aws:MultiFactorAuthPresent":"true"}})

    def test_explicit_single_owner_keeps_three_separate_roles_and_rejects_invalid_bindings(self):
        approved = config()
        roles = bootstrap.render(approved)["resource"]["aws_iam_role"]
        holders = [json.loads(roles[key]["assume_role_policy"])["Statement"][0]["Principal"]["AWS"]
                   for key in ("audit","custodian","recovery")]
        self.assertEqual(set(holders), {approved["trustees"]["audit"]})
        self.assertEqual(len({roles[k]["name"] for k in ("audit","custodian","recovery")}), 3)
        with self.assertRaises(ValueError):
            bootstrap.render(dict(approved, custody_model="separate-principals"))
        for value in ("arn:aws:iam::111111111111:role/DifferentHuman", "arn:aws:iam::111111111111:root",
                      "arn:aws:iam::111111111111:user/confluxor-website-operator",
                      "arn:aws:iam::111111111111:role/orchestrix-verification-operator",
                      "arn:aws:iam::999999999999:role/Foreign"):
            options = config()
            options["trustees"]["recovery"] = value
            with self.assertRaises(ValueError):
                bootstrap.render(options)

    def test_baseline_has_no_infrastructure_apply_or_key_creation_attached(self):
        stack = bootstrap.render(config())
        for role in ("plan", "custodian"):
            statements = list(permissions(stack, role))
            self.assertFalse(any("DateLessThan" in s.get("Condition", {}) for s in statements))
            text = json.dumps(statements)
            for action in ('"iam:PassRole"', '"s3:PutBucketPolicy"', '"kms:CreateKey"', '"s3:CreateBucket"'):
                self.assertNotIn(action, text)

    def test_temporary_apply_and_separate_key_window(self):
        expiry = "2030-01-01T12:00:00Z"
        stack = bootstrap.render(config(), expiry)
        infra = list(permissions(stack, "plan"))
        writes = [s for s in infra if "iam:PassRole" in s["Action"] or "s3:CreateBucket" in s["Action"]]
        self.assertEqual(len(writes),2)
        self.assertTrue(all(s["Condition"]["DateLessThan"]["aws:CurrentTime"]==expiry for s in writes))
        self.assertNotIn("kms:CreateKey", json.dumps(list(permissions(stack,"custodian"))))
        keys = bootstrap.render(config(), expiry, True)
        self.assertIn("kms:CreateKey",json.dumps(list(permissions(keys,"custodian"))))
        self.assertNotIn("kms:CreateKey",json.dumps(list(permissions(keys,"plan"))))

    def test_window_binds_plan_and_expires(self):
        with TemporaryDirectory() as d:
            p = Path(d)/"saved"; p.write_bytes(b"synthetic")
            future=(datetime.now(timezone.utc)+timedelta(hours=1)).strftime("%Y-%m-%dT%H:%M:%SZ")
            digest=sha256(p.read_bytes()).hexdigest()
            self.assertEqual(bootstrap.window(future,p,digest),future)
            for time, h in [(future,"0"*64),("2000-01-01T00:00:00Z",digest),("2100-01-01T00:00:00Z",digest)]:
                with self.assertRaises(ValueError):
                    bootstrap.window(time,p,h)

    def test_real_role_required_before_any_provider_operation(self):
        with TemporaryDirectory() as d, ExitStack() as mocks:
            c=config()
            path=Path(d)/"aws-config"
            cfg=ConfigParser()
            cfg.read_dict(profile.settings(c["account"]))
            with path.open("w") as f:
                cfg.write(f)
            path.chmod(0o600)
            env={"AWS_SHARED_CREDENTIALS_FILE":os.devnull,"AWS_PROFILE":profile.PROFILE,"AWS_CONFIG_FILE":str(path)}
            mocks.enter_context(mock.patch.dict(os.environ,env,clear=True))
            sts=mocks.enter_context(mock.patch.object(profile.subprocess,"check_output"))
            for field,value in [("AWS_PROFILE","default"),("AWS_PROFILE","orchestrix-operator"),
                                ("AWS_ACCESS_KEY_ID","synthetic"),("AWS_ENDPOINT_URL_STS","http://example.invalid")]:
                with mock.patch.dict(os.environ,{field:value}), self.assertRaises(ValueError):
                    profile.require_session(c["account"])
            sts.assert_not_called()
            sts.return_value="arn:aws:iam::111111111111:root"
            with self.assertRaises(ValueError):
                profile.require_session(c["account"])
            sts.return_value=f'arn:aws:sts::{c["account"]}:assumed-role/{profile.ROLE}/owner'
            profile.require_session(c["account"])
            path.write_text(path.read_text().replace(profile.USER,"unrelated"))
            with self.assertRaises(ValueError):
                profile.require_session(c["account"])
            self.assertEqual(sts.call_count,2)

    def test_quota_and_public_document_contains_no_unbounded_iam(self):
        c=config()
        uid="01234567-89ab-cdef-0123-456789abcdef"
        for i,key in enumerate(("state","evidence","alerts")):
            region="us-east-1" if key=="alerts" else c["region"]
            c["key_arns"][key]=f'arn:aws:kms:{region}:{c["account"]}:key/{i}{uid[1:]}'
        c["edge_ids"]={"distribution":"EXAMPLE123","cache_policy":uid,"headers_policy":uid,
                       "delivery":"ABCDE123","certificate":uid,"origin_access_control":"EXAMPLE321"}
        stack=bootstrap.render(c,"2030-01-01T12:00:00Z",True)
        for resource in stack["resource"]["aws_iam_policy"].values():
            doc=json.loads(resource["policy"])
            self.assertLessEqual(len(bootstrap.compact(doc)),6144)
            for item in doc["Statement"]:
                self.assertNotIn("iam:*",item["Action"])
                self.assertNotIn("sts:AssumeRole",item["Action"])

    def test_infrastructure_cannot_replace_trustees_or_read_terminal_logs(self):
        from importlib.util import spec_from_file_location, module_from_spec
        spec = spec_from_file_location("operate", INFRA/"tools/operate.py")
        op = module_from_spec(spec)
        spec.loader.exec_module(op)
        account = config()["account"]
        role = f"arn:aws:iam::{account}:role/confluxor-website-"
        inputs = {"state_access_roles": [role+"infrastructure-role",role+"recovery-role"],
                  "audit_reader_roles":[role+"audit-role"],"audit_key_admin_roles":[role+"key-custodian-role"]}
        op.check_website_holders("bootstrap", inputs, account)
        for field in inputs:
            with self.assertRaises(ValueError):
                op.check_website_holders("bootstrap", dict(inputs, **{field:[role+"infrastructure-role"]}), account)
        stack = bootstrap.render(config(), "2030-01-01T12:00:00Z")
        denials = [s for s in permissions(stack,"plan") if s["Effect"] == "Deny"]
        for action, suffix in [("s3:GetObject","logs"),("s3:PutObject","content"),("s3:DeleteObject","archive")]:
            resource = f"arn:aws:s3:::confluxor-website-{suffix}/*"
            self.assertTrue(any(action in s["Action"] and resource in s["Resource"] for s in denials))

    def test_log_verification_rejects_other_website_roles(self):
        from importlib.util import spec_from_file_location, module_from_spec
        spec = spec_from_file_location("logs", INFRA/"tools/verify_edge_logs.py")
        logs = module_from_spec(spec)
        spec.loader.exec_module(logs)
        account = config()["account"]
        with mock.patch.dict(os.environ, {"AWS_PROFILE":"default"}, clear=True), mock.patch.object(logs,"aws") as api:
            with self.assertRaises(ValueError):
                logs.require_auditor(account)
            api.assert_not_called()
            os.environ["AWS_PROFILE"] = "website-independent-auditor"
            api.return_value = {"Account":account,"Arn":f"arn:aws:sts::{account}:assumed-role/{profile.ROLE}/sample"}
            with self.assertRaises(ValueError):
                logs.require_auditor(account)
            api.return_value["Arn"] = f"arn:aws:sts::{account}:assumed-role/confluxor-website-audit-role/reviewer"
            logs.require_auditor(account)
