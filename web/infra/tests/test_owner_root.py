import json
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "iam"))
from terraform_owner import configuration, document_text

ACCOUNT = "1" * 12
ROLES = {"plan": "confluxor-website-infrastructure-role", "audit": "confluxor-website-audit-role",
         "recovery": "confluxor-website-recovery-role", "custodian": "confluxor-website-key-custodian-role"}
USER = "confluxor-website-operator"
TRUSTEES = {g: f"arn:aws:iam::{ACCOUNT}:{'user' if g == 'audit' else 'role'}/Example-{g}"
            for g in ["audit", "recovery", "custodian"]}
CONFIG = {"account": ACCOUNT, "region": "eu-west-2", "trustees": TRUSTEES}
EXAMPLE = {"Version": "2012-10-17", "Statement": [
    {"Effect": "Allow", "Action": "s3:ListBucket", "Resource": "arn:aws:s3:::example-website"}]}
DOCS = {g: [EXAMPLE] for g in [*ROLES, "apply", "custodian_create"]}


def root(until=None, creation=False):
    return configuration(CONFIG, documents=DOCS, role_names=ROLES, until=until, key_creation=creation)


class OwnerRootTests(unittest.TestCase):
    def test_local_provider_lock_and_owned_resource_inventory(self):
        result = root()
        self.assertEqual(set(result), {"terraform", "provider", "resource"})
        self.assertEqual(result["terraform"], {"required_version": "= 1.13.5", "required_providers": {
            "aws": {"source": "hashicorp/aws", "version": "= 6.30.0"}}})
        self.assertEqual(result["provider"], {"aws": {"region": "eu-west-2", "allowed_account_ids": [ACCOUNT]}})
        resources = result["resource"]
        self.assertEqual(set(resources), {"aws_iam_user", "aws_iam_user_policy", "aws_iam_role",
            "aws_iam_user_policy_attachment", "aws_iam_policy", "aws_iam_role_policy_attachment"})
        self.assertEqual(resources["aws_iam_user"], {"operator": {"name": USER}})
        self.assertEqual(resources["aws_iam_user_policy_attachment"]["login"]["policy_arn"],
                         "arn:aws:iam::aws:policy/SignInLocalDevelopmentAccess")
        self.assertEqual(document_text({"test": "${aws:username}"}), '{"test":"$${aws:username}"}')

    def test_initial_trust_uses_exact_principals_and_ordered_creation(self):
        resources = root()["resource"]
        user = "arn:aws:iam::" + ACCOUNT + ":user/" + USER
        assumption = json.loads(resources["aws_iam_user_policy"]["assume"]["policy"])["Statement"]
        self.assertEqual(len(assumption), 1)
        self.assertEqual(assumption[0]["Resource"], f"arn:aws:iam::{ACCOUNT}:role/{ROLES['plan']}")
        self.assertEqual(assumption[0]["Condition"]["Bool"], {"aws:MultiFactorAuthPresent": "true"})
        self.assertEqual(resources["aws_iam_role"]["plan"]["depends_on"], ["aws_iam_user.operator"])
        for group, name in ROLES.items():
            role = resources["aws_iam_role"][group]
            self.assertEqual((role["name"], role["max_session_duration"]), (name, 3600))
            stmts = json.loads(role["assume_role_policy"])["Statement"]
            self.assertEqual(len(stmts), 1)
            self.assertEqual(stmts[0]["Principal"]["AWS"], user if group == "plan" else TRUSTEES[group])
            self.assertEqual("Condition" in stmts[0], group in {"plan", "audit"})
        self.assertEqual(json.loads(resources["aws_iam_user_policy"]["password"]["policy"])["Statement"],
                         [{"Effect": "Allow", "Action": "iam:ChangePassword", "Resource": user},
                          {"Effect": "Allow", "Action": "iam:GetAccountPasswordPolicy", "Resource": "*"}])

    def test_windows_add_only_separated_dedicated_attachments_and_preserve_policy_identity(self):
        permanent = set(g+"_1" for g in ROLES)
        for until, creation, temporary in [(None, False, set()), (None, True, set()),
                                           ("window", False, {"apply_1"}),
                                           ("window", True, {"apply_1", "custodian_create_1"})]:
            resources = root(until, creation)["resource"]
            self.assertEqual(set(resources["aws_iam_policy"]), permanent | {"apply_1", "custodian_create_1"})
            attachments = resources["aws_iam_role_policy_attachment"]
            self.assertEqual(set(attachments), permanent | temporary)
            for label, props in attachments.items():
                group = label[:-2]
                name = resources["aws_iam_policy"][label]["name"]
                role = {"apply": "plan", "custodian_create": "custodian"}.get(group, group)
                self.assertEqual(props, {"role": ROLES[role], "policy_arn": f"arn:aws:iam::{ACCOUNT}:policy/{name}",
                    "depends_on": [f"aws_iam_role.{role}", f"aws_iam_policy.{label}"]})
