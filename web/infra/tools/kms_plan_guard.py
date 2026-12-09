"""Allow only pinned AWS provider 6.30.0 website key import bookkeeping."""
import json
import re
import sys
from pathlib import Path
from zipfile import BadZipFile, ZipFile

DEFAULTS = {"bypass_policy_lockout_safety_check": False, "deletion_window_in_days": 30}
KEYS = {"bootstrap": {"aws_kms_key.state": ("state", "eu-west-2"),
                      "aws_kms_key.evidence": ("evidence", "eu-west-2")},
        "production": {"module.monitoring.aws_kms_key.alerts": ("alerts", "us-east-1")}}
PROVIDER = "registry.terraform.io/hashicorp/aws"


def canonical(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":"))


def guard(document, root, plan_path, lock_path, identity_path):
    if not document.get("format_version", "").startswith("1.") or document.get("errored"):
        raise ValueError("Unusable Terraform plan.")
    changes = [
        resource for resource in document.get("resource_changes", [])
        if resource["type"] == "aws_kms_key" and resource["change"]["actions"] != ["no-op"]
    ]
    if not changes:
        return 0
    if root not in KEYS or document.get("terraform_version") != "1.13.5":
        raise ValueError("KMS changes may only be import bookkeeping in a pinned website root.")
    if document.get("deferred_changes") or document.get("complete") is not True:
        raise ValueError("Incomplete KMS bootstrap plan.")
    # The wrapper already compares the workspace lock to the frozen checkout.
    # Bind the provider used by the saved plan to that exact lock as well.
    with ZipFile(plan_path) as saved:
        lock = lock_path.read_bytes()
        if (saved.read(".terraform.lock.hcl") != lock or
                not re.search(rb'provider "registry\.terraform\.io/hashicorp/aws"\s*\{\s*version\s*=\s*"6\.30\.0"', lock)):
            raise ValueError("The saved plan must use the frozen AWS 6.30.0 provider lock.")

    if identity_path is None:
        raise ValueError("Supply the private custody enrollment for KMS import bookkeeping.")
    enrollment = json.loads(identity_path.read_bytes())
    account = enrollment["account"]
    drift = {entry["address"] for entry in document.get("resource_drift", [])}
    for resource in changes:
        address = resource["address"]
        change = resource["change"]
        key = KEYS[root].get(address)
        if (key is None or address in drift or resource["provider_name"] != PROVIDER or
                resource["mode"] != "managed" or resource.get("previous_address") or resource.get("deposed") or
                change["actions"] != ["update"] or change["after_unknown"] != {} or
                change.get("replace_paths") or change.get("importing")):
            raise ValueError(f"KMS change is outside the import bookkeeping exception: {address}.")

        name, region = key
        arn = enrollment["key_arns"][name]
        key_pattern = rf"arn:aws:kms:{region}:{re.escape(account)}:key/[0-9a-f]{{8}}(?:-[0-9a-f]{{4}}){{3}}-[0-9a-f]{{12}}"
        before, after = change["before"], change["after"]
        key_id = arn.rsplit("/", 1)[-1]
        expected_identity = {"account_id": account, "id": key_id, "region": region}
        if (not re.fullmatch(key_pattern, arn) or before["arn"] != arn or after["arn"] != arn or
                change["before_identity"] != expected_identity or change["after_identity"] != expected_identity or
                before["is_enabled"] is not True or before["enable_key_rotation"] is not True):
            raise ValueError(f"KMS identity, enabled status or custody differs: {address}.")

        expected_after = {**before, **DEFAULTS}
        if (any(before.get(field) is not None for field in DEFAULTS) or
                canonical(after) != canonical(expected_after)):
            raise ValueError(f"KMS fields differ beyond the two post-import defaults: {address}.")
    return len(changes)


if __name__ == "__main__":
    try:
        root, plan, lock, identity = sys.argv[1:]
        count = guard(json.load(sys.stdin), root, Path(plan), Path(lock), Path(identity))
    except (ValueError, TypeError, KeyError, OSError, BadZipFile) as error:
        sys.exit(str(error))
    if count:
        print(f"Verified {count} enrolled KMS updates limited to the two provider import defaults.")
