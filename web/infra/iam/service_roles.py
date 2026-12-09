"""Render a website service role, or install the exact reviewed version as the account owner."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from string import Template

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "tools"))
from validate_inputs import validate_inputs


def document(name, **values):
    return json.loads(Template((HERE / "templates" / f"{name}.json.tftpl").read_text()).substitute(values))


def definition(kind, settings, distribution=None):
    account, prefix = settings["account_id"], settings["prefix"]
    region = settings.get("region", "eu-west-2")
    if kind == "alert":
        if distribution:
            raise ValueError("The bootstrap alert does not take a distribution.")
        name = f"{prefix}-evidence-access"
        trust = document("alert-trust", account=account, rule_arn=f"arn:aws:events:{region}:{account}:rule/{name}")
        permissions = document("alert-permissions", topic_arn=f"arn:aws:sns:{region}:{account}:{name}")
        policy = "publish-evidence-alert"
    else:
        if not re.fullmatch(r"E[A-Z0-9]{5,32}", distribution or "") or not settings.get("deployment"):
            raise ValueError("Supply the provisioned distribution ID and owner-reviewed deployment configuration.")
        config = settings["deployment"]
        actor, repo = config["owner_actor_id"], config["repository_id"]
        name_in_github = config.get("repository_name", "orchestrix")
        if name_in_github not in {"orchestrix", "confluxor"}:
            raise ValueError("Select the approved current or future repository name.")
        if config["controller_branch"] != "main" or not re.fullmatch(r"[0-9a-f]{40}", config["controller_sha"]):
            raise ValueError("Use main and the exact approved reusable website workflow commit.")
        workflow = f"mmeshref/{name_in_github}/.github/workflows/website-publish.yml@refs/heads/main"
        job = f"mmeshref/{name_in_github}/.github/workflows/website-delivery.yml@{config['controller_sha']}"
        subject = f"repo:mmeshref@{actor}/{name_in_github}@{repo}:actor_id:{actor}:event_name:workflow_dispatch:workflow_ref:{workflow}:workflow_sha:" + "?" * 40
        name, policy = f"{prefix}-deployment-role", "publish-static-output"
        trust = document("deploy-trust", account=account, subject=subject, job_workflow_ref=job)
        permissions = document("deploy-permissions", content=f"arn:aws:s3:::{prefix}-content",
                               archive=f"arn:aws:s3:::{prefix}-archive",
                               distribution=f"arn:aws:cloudfront::{account}:distribution/{distribution}")
    return dict(account=account, role=name, policy_name=policy, trust=trust, permissions=permissions)


def reserved(name):
    name = name.lower()
    return name in {"default", "orchestrix-operator", "orchestrix-app", "orchestrix-upload",
                    "orchestrix-verify", "orchestrix-retention"} or name.startswith(
                        ("orchestrix-verification", "orchestrix-website-", "confluxor-website-"))


def owner_identity(account, expected_role, identity):
    match = re.fullmatch(r"arn:aws:iam::([0-9]{12}):role/([A-Za-z0-9_+=,.@/-]+)", expected_role)
    if not match or match[1] != account:
        raise ValueError("Supply the exact approved non-root owner administrator role ARN.")
    # STS omits the IAM role path in assumed-role ARNs.
    name = match[2].rsplit("/", 1)[-1]
    if reserved(name) or identity["Account"] != account or not re.fullmatch(
            rf"arn:aws:sts::{account}:assumed-role/{re.escape(name)}/[^/]+", identity["Arn"]):
        raise ValueError("Explicit profile is not the separate owner administrator in the approved website account.")


def install(doc, profile, expected_role):
    if not profile or reserved(profile):
        raise ValueError("Select the separately authorised owner's temporary administrator profile.")
    if any(os.environ.get(k) for k in ("AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY", "AWS_SESSION_TOKEN",
                                       "AWS_SECURITY_TOKEN", "AWS_ROLE_ARN", "AWS_WEB_IDENTITY_TOKEN_FILE")) \
            or any(k.startswith("AWS_ENDPOINT_URL") for k in os.environ):
        raise ValueError("Clear credential and endpoint overrides before using the approved profile.")

    def aws(*args, absent_ok=False):
        cmd = ["aws", "--profile", profile, "--region", "eu-west-2", "--no-cli-pager", "--output", "json", *args]
        run = subprocess.run(cmd, capture_output=True, text=True, check=False)
        if run.returncode and absent_ok and "(NoSuchEntity)" in run.stderr:
            return None
        if run.returncode:
            raise ValueError(f"Owner operation {args[0]} {args[1]} failed. Inspect the private AWS evidence before retry.")
        return json.loads(run.stdout) if run.stdout.strip() else {}

    owner_identity(doc["account"], expected_role, aws("sts", "get-caller-identity"))
    name, policy = doc["role"], doc["policy_name"]
    existing = aws("iam", "get-role", "--role-name", name, absent_ok=True)
    if existing is None:
        # A racing owner receives EntityAlreadyExists. No policy write follows a failed create.
        aws("iam", "create-role", "--role-name", name, "--max-session-duration", "3600",
            "--assume-role-policy-document", json.dumps(doc["trust"]))
        aws("iam", "put-role-policy", "--role-name", name, "--policy-name", policy,
            "--policy-document", json.dumps(doc["permissions"]))
        print("Website service role created. Verify it before state import.")
        return
    role = existing["Role"]
    inline = aws("iam", "list-role-policies", "--role-name", name)["PolicyNames"]
    attached = aws("iam", "list-attached-role-policies", "--role-name", name)["AttachedPolicies"]
    if (role["Arn"] != f"arn:aws:iam::{doc['account']}:role/{name}"
            or role["AssumeRolePolicyDocument"] != doc["trust"] or role["MaxSessionDuration"] != 3600
            or "PermissionsBoundary" in role or attached or inline != [policy]
            or aws("iam", "get-role-policy", "--role-name", name, "--policy-name", policy)["PolicyDocument"] != doc["permissions"]):
        raise ValueError("Existing role differs from the reviewed role. Reconcile ownership and drift separately.")
    print("Existing service role matches. No IAM changes made.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("kind", choices=["alert", "deploy"])
    parser.add_argument("--aws-account", required=True)
    parser.add_argument("--vars", required=True, type=Path)
    parser.add_argument("--distribution-id")
    parser.add_argument("--out", type=Path)
    parser.add_argument("--owner-approved-sha256")
    parser.add_argument("--owner-profile")
    parser.add_argument("--owner-role-arn")
    args = parser.parse_args()
    os.umask(0o077)
    settings = validate_inputs("bootstrap" if args.kind == "alert" else "production",
                               args.vars, args.aws_account, "eu-west-2")
    doc = definition(args.kind, settings, args.distribution_id)
    raw = (json.dumps(doc, indent=2, sort_keys=True) + "\n").encode()
    sha = hashlib.sha256(raw).hexdigest()
    if args.owner_approved_sha256 is None:
        if not args.out or args.owner_profile or args.owner_role_arn:
            raise ValueError("Select a new private --out path for offline owner review.")
        with args.out.open("xb") as handle:
            handle.write(raw)
        print(f"Review the private IAM role document. SHA-256 {sha}")
    else:
        if args.out or args.owner_approved_sha256 != sha or not args.owner_profile or not args.owner_role_arn:
            raise ValueError("Explicit owner profile, owner role ARN and exact approved SHA-256 are required.")
        install(doc, args.owner_profile, args.owner_role_arn)


if __name__ == "__main__":
    try:
        main()
    except (KeyError, ValueError, OSError) as error:
        sys.exit(str(error))
