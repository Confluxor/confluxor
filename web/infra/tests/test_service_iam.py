"""Independent offline checks for website IAM delegation and the owner-only import boundary."""
import importlib.util
import json
import os
from subprocess import CompletedProcess
from pathlib import Path
import unittest
from unittest.mock import patch

INFRA = Path(__file__).resolve().parents[1]


def module(name, file):
    spec = importlib.util.spec_from_file_location(name, INFRA / file)
    obj = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(obj)
    return obj


roles = module("service_roles", "iam/service_roles.py")
delegate = module("delegation_permissions", "iam/delegation_permissions.py")
operator = module("service_iam_operator", "tools/operate.py")
ACCOUNT = "111111111111"
PREFIX = "test-web"


class ServiceIdentityTests(unittest.TestCase):
    def test_passrole_only_for_the_exact_alert_service(self):
        policy = delegate.policies(dict(account=ACCOUNT, prefix=PREFIX))
        self.assertEqual(len(policy["apply"]), 1)
        grant = policy["apply"][0]
        self.assertEqual((grant["Action"], grant["Resource"], grant["Condition"]),
                         ("iam:PassRole", f"arn:aws:iam::{ACCOUNT}:role/{PREFIX}-evidence-access",
                          {"StringEquals": {"iam:PassedToService": "events.amazonaws.com"}}))
        for item in policy["plan"]:
            actions = item["Action"] if isinstance(item["Action"], list) else [item["Action"]]
            self.assertTrue(all(action.startswith(("iam:Get", "iam:List", "iam:Simulate")) for action in actions))
            self.assertNotIn("*", str(item["Resource"]))

    def test_imported_roles_match_expected_subject_rule_and_object_scope(self):
        base = {"account_id": ACCOUNT, "prefix": PREFIX, "deployment": {
            "owner_actor_id": "635129", "repository_owner_id": "373548068", "repository_id": "1481393647",
            "repository_name": "confluxor", "controller_branch": "main", "controller_sha": "a"*40}}
        alert = roles.definition("alert", base)
        trust = alert["trust"]["Statement"][0]
        self.assertEqual(trust["Principal"], {"Service": "events.amazonaws.com"})
        self.assertEqual(trust["Condition"]["ArnEquals"]["aws:SourceArn"],
                         f"arn:aws:events:eu-west-2:{ACCOUNT}:rule/test-web-evidence-access")
        deploy = roles.definition("deploy", base, "EXAMPLE123")
        conditions = deploy["trust"]["Statement"][0]["Condition"]
        self.assertEqual(conditions["StringEquals"]["token.actions.githubusercontent.com:job_workflow_ref"],
                         "Confluxor/confluxor/.github/workflows/website-delivery.yml@" + "a"*40)
        claim = conditions["StringLike"]["token.actions.githubusercontent.com:sub"]
        self.assertEqual(claim, "repo:Confluxor@373548068/confluxor@1481393647:actor_id:635129:event_name:workflow_dispatch:"
                         "workflow_ref:Confluxor/confluxor/.github/workflows/website-publish.yml@refs/heads/main:workflow_sha:"+"?"*40)
        self.assertEqual(conditions["StringEquals"]["token.actions.githubusercontent.com:aud"], "sts.amazonaws.com")
        for field, invalid in (("owner_actor_id", "373548068"), ("repository_owner_id", "635129"),
                               ("repository_id", "*"), ("repository_name", "orchestrix"),
                               ("repository_name", "*"), ("controller_branch", "dev"), ("controller_sha", "main")):
            with self.subTest(field=field, invalid=invalid), self.assertRaises(ValueError):
                roles.definition("deploy", {**base, "deployment": {**base["deployment"], field: invalid}}, "EXAMPLE123")
        perms = deploy["permissions"]["Statement"]
        self.assertEqual(perms[3]["Resource"], f"arn:aws:cloudfront::{ACCOUNT}:distribution/EXAMPLE123")
        self.assertEqual(set(perms[2]["Resource"]), {f"arn:aws:s3:::test-web-archive/{p}" for p in
                                                   ("control/current.json", "records/*", "releases/*")})
        self.assertNotIn("DeleteObject", str(perms[2]))

    def test_infrastructure_plans_reject_iam_writes(self):
        for resource in ("aws_iam_role", "aws_iam_role_policy", "aws_iam_openid_connect_provider"):
            for action in ("create", "update", "delete"):
                plan = {"format_version": "1.2", "resource_changes": [
                    {"type": resource, "mode": "managed", "change": {"actions": [action]}}]}
                with self.subTest(resource=resource, action=action), patch.object(operator.subprocess, "check_output",
                        return_value=json.dumps(plan)), self.assertRaisesRegex(ValueError, "Owner-managed IAM"):
                    operator.check_traffic_plan(INFRA, "synthetic")

    def test_privileged_installation_requires_exact_owner_role(self):
        iam = f"arn:aws:iam::{ACCOUNT}"
        sts = f"arn:aws:sts::{ACCOUNT}:assumed-role/"
        expected = iam + ":role/owner/WebsiteBootstrapAdmin"
        roles.owner_identity(ACCOUNT, expected, {"Account": ACCOUNT, "Arn": sts+"WebsiteBootstrapAdmin/owner"})
        for arn in (iam+":root", iam+":user/confluxor-website-operator", sts+"orchestrix-verification-operator/test",
                    sts+"OtherAdministrator/owner"):
            with self.subTest(arn=arn), self.assertRaisesRegex(ValueError, "separate owner administrator"):
                roles.owner_identity(ACCOUNT, expected, {"Account": ACCOUNT, "Arn": arn})
        for profile in ("default", "orchestrix-operator"):
            with patch.object(roles.subprocess, "run") as run, self.assertRaises(ValueError):
                roles.install({}, profile, expected)
            run.assert_not_called()

        # An already-used resource name must never result in a put-role-policy call.
        doc = roles.definition("alert", {"account_id": ACCOUNT, "prefix": PREFIX})
        inputs = [
            {"Account": ACCOUNT, "Arn": sts+"WebsiteBootstrapAdmin/owner"},
            {"Role": {"Arn": iam+":role/"+doc["role"], "AssumeRolePolicyDocument": {"Statement": []},
                      "MaxSessionDuration": 3600}},
            {"PolicyNames": []}, {"AttachedPolicies": []},
        ]
        responses = [CompletedProcess([], 0, json.dumps(row), "") for row in inputs]
        with patch.dict(os.environ, {}, clear=True), patch.object(roles.subprocess, "run", side_effect=responses) as run, \
                self.assertRaisesRegex(ValueError, "Existing role differs"):
            roles.install(doc, "owner-admin", expected)
        for call in run.call_args_list:
            self.assertFalse(set(call.args[0]) & {"create-role", "put-role-policy", "update-assume-role-policy"})
