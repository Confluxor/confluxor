"""Storage authority contracts for website plans, imports, key custody and state recovery."""
import json
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "iam"))
import planned_key
import storage_permissions


ACCOUNT = "111111111111"
CONFIG = dict(account=ACCOUNT, region="eu-west-2", prefix="test-website", state_bucket="test-website-state")


def actions(statements):
    return {act for entry in statements for act in entry["Action"]}


class StorageAuthorityTests(unittest.TestCase):
    def test_planning_writes_only_exact_state_locks(self):
        statements = storage_permissions.policies(CONFIG)["plan"]
        writers = [s for s in statements if s["Effect"] == "Allow" and ("s3:PutObject" in s["Action"] or "s3:DeleteObject" in s["Action"])]
        self.assertEqual(len(writers), 1)
        self.assertEqual(writers[0]["Resource"], [f"arn:aws:s3:::test-website-state/website/{k}.tfstate.tflock" for k in
                                                  ("bootstrap", "zone", "production")])
        self.assertTrue({"s3:GetBucketPolicyStatus", "s3:GetEncryptionConfiguration"} <= actions(statements))
        ready = next(s for s in statements if s["Sid"] == "VerifyStagedOriginAndDeploymentEvidence")
        self.assertIn("arn:aws:s3:::test-website-archive/control/current.json", ready["Resource"])
        self.assertNotIn("arn:aws:s3:::test-website-archive/*", ready["Resource"])

    def test_recovery_can_restore_only_state_and_auditor_cannot_write(self):
        statements = storage_permissions.policies(CONFIG)
        writer = [s for s in statements["recovery"] if "s3:PutObject" in s["Action"]]
        self.assertEqual(writer[0]["Resource"], [f"arn:aws:s3:::test-website-state/website/{k}.tfstate" for k in
                                                ("bootstrap", "zone", "production")])
        self.assertNotIn("s3:DeleteObjectVersion", actions(statements["recovery"]))
        self.assertEqual(actions(statements["audit"]), {"s3:ListBucket", "s3:ListBucketVersions", "s3:GetObject", "s3:GetObjectVersion"})
        self.assertTrue(all("test-website-state/website/" not in resource for s in statements["audit"] for resource in s["Resource"]))

    def test_key_binding_and_privileged_creation_window(self):
        state = f"arn:aws:kms:eu-west-2:{ACCOUNT}:key/00000000-0000-0000-0000-000000000001"
        evidence = state[:-1] + "2"
        statements = storage_permissions.policies(dict(CONFIG, key_arns=dict(state=state, evidence=evidence)))
        self.assertEqual(actions(statements["custodian_create"]), {"kms:CreateKey"})
        self.assertEqual(statements["custodian_create"][0]["Condition"]["BoolIfExists"], {"kms:BypassPolicyLockoutSafetyCheck":"false"})
        for role in ("plan", "apply", "audit", "recovery"):
            self.assertTrue(actions(statements[role]).isdisjoint({"kms:CreateKey", "kms:PutKeyPolicy", "kms:CreateGrant", "kms:ScheduleKeyDeletion"}))
        crypto = [s for s in statements["audit"] if "kms:Decrypt" in s["Action"]][0]
        self.assertEqual(crypto["Resource"], [evidence])
        self.assertEqual(crypto["Condition"]["StringEquals"], {"kms:ViaService":"s3.eu-west-2.amazonaws.com"})
        for bad in (dict(state=state, evidence=state), dict(alerts=state), dict(state=state.replace(ACCOUNT, "222222222222"))):
            with self.assertRaises(ValueError):
                storage_permissions.policies(dict(CONFIG, key_arns=bad))

    def test_creation_export_requires_known_exact_create_and_lockout_safe_custodian(self):
        admin = f"arn:aws:iam::{ACCOUNT}:role/confluxor-website-key-custodian-role"
        policy = {"Statement":[{"Sid":"Custodians", "Effect":"Allow", "Action":["kms:PutKeyPolicy"], "Principal":{"AWS":[admin]}}]}
        after = {"enable_key_rotation":True, "description":"Synthetic", "policy":json.dumps(policy)}
        change = {"actions":["create"], "after":after}
        plan = {"format_version":"1.2","resource_changes":[{"address":"aws_kms_key.evidence", "type":"aws_kms_key", "change":change}]}
        self.assertEqual(planned_key.extract(plan, "evidence", ACCOUNT), ("Synthetic", policy))
        for patch in ({"policy":None}, {"policy":json.dumps(policy).replace("key-custodian-role","audit-role")},
                      {"bypass_policy_lockout_safety_check":True}):
            change["after"] = {**after, **patch}
            with self.assertRaises(ValueError):
                planned_key.extract(plan, "evidence", ACCOUNT)
        change["after"] = after
        change["actions"] = ["delete", "create"]
        with self.assertRaises(ValueError):
            planned_key.extract(plan, "evidence", ACCOUNT)
