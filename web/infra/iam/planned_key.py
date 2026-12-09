"""Export one exact KMS policy from an owner-reviewed binary Terraform creation plan."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys

RESOURCES = {
    "state": "aws_kms_key.state",
    "evidence": "aws_kms_key.evidence",
    "alerts": "module.monitoring.aws_kms_key.alerts",
}


def extract(plan, purpose, account):
    if not re.fullmatch(r"[0-9]{12}", account) or not plan.get("format_version", "").startswith("1."):
        raise ValueError("Select the intended account and a supported saved plan.")
    if plan.get("errored") or plan.get("deferred_changes"):
        raise ValueError("Plan contains errors or deferred changes.")
    expected = RESOURCES[purpose]
    proposed = [r["change"] for r in plan["resource_changes"] if r["address"] == expected and r["type"] == "aws_kms_key"]
    if len(proposed) != 1 or proposed[0]["actions"] != ["create"]:
        raise ValueError("This exact website key must have one planned create.")
    after = proposed[0]["after"]
    if not after.get("enable_key_rotation") or after.get("bypass_policy_lockout_safety_check") or not isinstance(after.get("policy"), str):
        raise ValueError("The exact rotating key policy must be known at plan time with the safety check enabled.")
    policy = json.loads(after["policy"])
    custodian = f"arn:aws:iam::{account}:role/confluxor-website-key-custodian-role"
    grants = [s for s in policy["Statement"] if s.get("Sid") in ("Custodians", "WebsiteKeyCustody")]
    if len(grants) != 1 or grants[0]["Effect"] != "Allow" or grants[0]["Principal"].get("AWS") not in (custodian, [custodian]) or "kms:PutKeyPolicy" not in grants[0]["Action"]:
        raise ValueError("The independent website custodian must retain policy administration.")
    return after["description"], policy


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("purpose", choices=RESOURCES)
    parser.add_argument("--account", required=True)
    parser.add_argument("--plan", required=True, type=Path)
    parser.add_argument("--approved-plan-sha256", required=True)
    parser.add_argument("--out", required=True, type=Path)
    args = parser.parse_args()
    raw_plan = args.plan.resolve()
    if hashlib.sha256(raw_plan.read_bytes()).hexdigest() != args.approved_plan_sha256:
        raise ValueError("The saved plan differs from the owner's approved digest.")
    data = subprocess.check_output(["terraform", "show", "-json", str(raw_plan)])
    desc, policy = extract(json.loads(data), args.purpose, args.account)
    os.umask(0o077)
    with args.out.open("x") as target:
        json.dump(policy, target, separators=(",", ":"))
        target.write("\n")
    print(desc)  # The printed description is passed verbatim to CreateKey.


if __name__ == "__main__":
    try:
        main()
    except (KeyError, OSError, ValueError, subprocess.CalledProcessError) as err:
        sys.exit(str(err))
