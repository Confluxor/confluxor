"""Offline tests for the dedicated owner IAM plan and identity boundary."""
import copy
import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

IAM = Path(__file__).resolve().parents[1] / "iam"
sys.path.insert(0, str(IAM))
import bootstrap
import owner_plan as guard

ACCOUNT = "111111111111"
OWNER = f"arn:aws:iam::{ACCOUNT}:role/OwnerSiteAdmin"
CONFIG = {"account": ACCOUNT, "prefix":"synthetic-site", "state_bucket":"synthetic-tf-state",
          "region":"eu-west-2", "trustees":{k:f"arn:aws:iam::{ACCOUNT}:role/human-{k}" for k in ("audit","recovery","custodian")}}


def change(address, data, actions=("create",)):
    kind, name = address.split(".")
    return {"address":address, "type":kind, "name":name, "mode":"managed",
            "provider_name":"registry.terraform.io/hashicorp/aws",
            "change":{"actions":list(actions), "before":data if "delete" in actions else None,
                      "after":None if actions==("delete",) else data}}


class OwnerPlanTests(unittest.TestCase):
    def setUp(self):
        self.source=bootstrap.render(CONFIG)
        self.wanted=guard.source_inventory(self.source,ACCOUNT)
        self.plan={"format_version":"1.2", "terraform_version":"1.13.5","complete":True,
                   "resource_changes":[change(k,v) for k,v in self.wanted.items()]}

    def test_only_exact_owner_identity_or_explicit_owner_root(self):
        session=f"arn:aws:sts::{ACCOUNT}:assumed-role/OwnerSiteAdmin/ephemeral"
        guard.identity({"Account":ACCOUNT,"Arn":session},ACCOUNT,OWNER,False)
        root={"Account":ACCOUNT,"Arn":f"arn:aws:iam::{ACCOUNT}:root"}
        guard.identity(root,ACCOUNT,None,True)
        with self.assertRaises(ValueError):
            guard.identity(root,ACCOUNT,OWNER,False)
        with self.assertRaises(ValueError):
            guard.identity({"Account":ACCOUNT,"Arn":session},ACCOUNT,None,True)
        with patch.dict(os.environ,{},clear=True):
            guard.environment("owner-admin",False,OWNER,ACCOUNT)
            guard.environment("default",True,None,ACCOUNT)
            for profile, name, flags in (("default",OWNER,False),("orchestrix-verify",OWNER,False),
                                        ("owner-admin","orchestrix-verification-operator",False),("other",None,True)):
                with self.assertRaises(ValueError):
                    guard.environment(profile,flags,name,ACCOUNT)
            for name in ("AWS_ACCESS_KEY_ID","AWS_SHARED_CREDENTIALS_FILE","AWS_ENDPOINT_URL","TF_CLI_ARGS","TF_WORKSPACE","TF_VAR_prefix"):
                with patch.dict(os.environ,{name:"synthetic"}), self.assertRaises(ValueError):
                    guard.environment("owner-admin",False,OWNER,ACCOUNT)

    def test_owner_session_is_ephemeral_and_credential_chain_fallback_is_disabled(self):
        process={"Version":1,"AccessKeyId":"fixture-id","SecretAccessKey":"fixture-secret","SessionToken":"fixture-token",
                 "Expiration":"2099-01-01T00:00:00Z"}
        env=guard.session_environment({"AWS_PROFILE":"default","HOME":"/test"},process)
        self.assertNotIn("AWS_PROFILE",env)
        self.assertEqual(env["AWS_CONFIG_FILE"],os.devnull)
        self.assertEqual(env["AWS_SHARED_CREDENTIALS_FILE"],os.devnull)
        self.assertEqual(env["AWS_EC2_METADATA_DISABLED"],"true")
        self.assertEqual(env["AWS_SESSION_TOKEN"],process["SessionToken"])
        for field,value in (("Expiration","2001-01-01T00:00:00Z"),("Expiration",""),("SessionToken",""),("Expiration","unparseable")):
            with self.assertRaises(ValueError):
                guard.session_environment({},dict(process,**{field:value}))

    def test_source_and_state_must_be_private_exact_website_only(self):
        with tempfile.TemporaryDirectory() as folder:
            p=Path(folder)
            for name,data in ((guard.SOURCE,json.dumps(self.source).encode()),(".terraform.lock.hcl",(IAM.parent/"bootstrap/.terraform.lock.hcl").read_bytes())):
                (p/name).write_bytes(data)
                (p/name).chmod(0o600)
            digest=guard.digest(p/guard.SOURCE)
            self.assertEqual(guard.verify_root(p,ACCOUNT,digest),self.wanted)
            with self.assertRaises(ValueError):
                guard.verify_root(p,ACCOUNT,"0"*64)
            (p/"override.tf").touch()
            with self.assertRaises(ValueError):
                guard.verify_root(p,ACCOUNT,digest)
            (p/"override.tf").unlink()
            (p/guard.SOURCE).chmod(0o644)
            with self.assertRaises(ValueError):
                guard.verify_root(p,ACCOUNT,digest)
            (p/guard.SOURCE).chmod(0o600)
            state=p/"terraform.tfstate"
            state.write_text(json.dumps({"version":4,"resources":[{
                "mode":"managed","type":"aws_iam_user","name":"operator","provider":'provider["registry.terraform.io/hashicorp/aws"]',
                "instances":[{"attributes":{"name":"someone-else"}}]}]}))
            state.chmod(0o600)
            with self.assertRaises(ValueError):
                guard.verify_root(p,ACCOUNT,digest)

    def test_configuration_rejects_backend_provisioners_and_unrelated_attachments(self):
        for field in ("backend","required_providers"):
            copy_ = copy.deepcopy(self.source)
            copy_["terraform"][field] = {"remote":{}}
            with self.assertRaises(ValueError):
                guard.source_inventory(copy_,ACCOUNT)
        role=self.source["resource"]["aws_iam_role"]["plan"]
        role["provisioner"] = {}
        with self.assertRaises(ValueError):
            guard.source_inventory(self.source,ACCOUNT)
        del role["provisioner"]
        self.source["resource"]["aws_iam_user_policy_attachment"]["login"]["policy_arn"] = "arn:aws:iam::aws:policy/AdministratorAccess"
        with self.assertRaises(ValueError):
            guard.source_inventory(self.source,ACCOUNT)

    def test_every_foreign_identity_replacement_or_permanent_detach_fails_closed(self):
        guard.check_plan(self.plan,self.wanted,ACCOUNT)
        original=self.plan["resource_changes"][0]
        for invalid in ({"actions":["delete","create"]},{"after":{"name":"orchestrix-verification-operator"}},
                        {"importing":{"id":"someone-else"}}):
            broken=copy.deepcopy(self.plan)
            broken["resource_changes"][0]["change"].update(invalid)
            with self.assertRaises(ValueError):
                guard.check_plan(broken,self.wanted,ACCOUNT)
        broken=copy.deepcopy(self.plan)
        broken["resource_changes"].remove(original)
        with self.assertRaises(ValueError):
            guard.check_plan(broken,self.wanted,ACCOUNT)
        extra=change("aws_iam_role_policy_attachment.plan_99",{"role":guard.ROLES["plan"],
                     "policy_arn":f"arn:aws:iam::{ACCOUNT}:policy/confluxor-website-plan-99"},("delete",))
        self.plan["resource_changes"].append(extra)
        with self.assertRaises(ValueError):
            guard.check_plan(self.plan,self.wanted,ACCOUNT)

    def test_window_can_close_and_owned_unused_shard_can_retire(self):
        for group, role in (("apply","plan"),("custodian_create","custodian")):
            policy="confluxor-website-"+group.replace("_","-")+"-1"
            self.plan["resource_changes"].append(change(f"aws_iam_role_policy_attachment.{group}_1", {
                "role":guard.ROLES[role],"policy_arn":f"arn:aws:iam::{ACCOUNT}:policy/{policy}"},("delete",)))
        guard.check_plan(self.plan,self.wanted,ACCOUNT)
        self.plan["resource_changes"].append(change("aws_iam_policy.plan_99",{"name":"confluxor-website-plan-99"},("delete",)))
        guard.check_plan(self.plan,self.wanted,ACCOUNT)
        self.plan["resource_changes"][-1]["change"]["before"]["name"]="other-policy"
        with self.assertRaises(ValueError):
            guard.check_plan(self.plan,self.wanted,ACCOUNT)
