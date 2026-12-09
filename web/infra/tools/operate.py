"""Private operator entry point. Separate planning and explicit application of the reviewed binary plan."""
import argparse
import hashlib
import importlib.util
import json
import ipaddress
import socket
from urllib.request import urlopen
import os
from pathlib import Path
import re
import subprocess
import sys

BASE = Path(__file__).resolve().parents[1]
ROOTS = {"bootstrap": BASE/"bootstrap", "zone": BASE/"dns-bootstrap", "production": BASE/"environments/production"}
PLAN_TARGETS = {"plan-certificate": "aws_acm_certificate_validation.viewer", "plan-site": "module.site"}
PLAN_MODES = {"plan", *PLAN_TARGETS}
KEYS = {"bootstrap":"website/bootstrap.tfstate","zone":"website/zone.tfstate","production":"website/production.tfstate"}


def terraform(root, *args):
    subprocess.run(["terraform", f"-chdir={root}", *args], check=True)


def ensure_separate_edge():
    # CloudFront selects the distribution by Host. DNS can conceal an existing
    # CloudFront route behind an apex ALIAS or a third-party CNAME.
    with urlopen("https://ip-ranges.amazonaws.com/ip-ranges.json", timeout=15) as response:
        ranges = json.load(response)
    networks = [ipaddress.ip_network(item[key]) for group, key in
                (("prefixes", "ip_prefix"), ("ipv6_prefixes", "ipv6_prefix"))
                for item in ranges[group] if item["service"] == "CLOUDFRONT"]
    if {net.version for net in networks} != {4, 6}:
        raise ValueError("Cannot confirm the current public CloudFront edge ranges.")
    for host in ("confluxor.io", "www.confluxor.io"):
        try:
            addresses = socket.getaddrinfo(host, 443, type=socket.SOCK_STREAM)
        except socket.gaierror as err:
            if err.errno == socket.EAI_NONAME:
                continue
            raise
        if any(ipaddress.ip_address(addr[4][0]) in net for addr in addresses for net in networks):
            raise ValueError("A live hostname already routes through CloudFront. Review alias migration before provisioning.")


def check_traffic_plan(root, plan):
    raw = subprocess.check_output(["terraform", f"-chdir={root}", "show", "-json", str(plan)])
    document = json.loads(raw)
    if not document["format_version"].startswith("1."):
        raise ValueError("Review the Terraform plan format before proceeding.")
    mutations = [r for r in document["resource_changes"] if r["mode"] == "managed"
                 and r["change"]["actions"] != ["no-op"]]
    if document.get("errored") or document.get("deferred_changes"):
        raise ValueError("A failed or deferred plan cannot be authorised.")
    if any(r["type"].startswith("aws_iam_") for r in mutations):
        raise ValueError("Owner-managed IAM creation, updates, deletion and replacement require separate owner administration. Reconcile and import before planning.")
    new_distribution = any(r["type"] == "aws_cloudfront_distribution" and "create" in r["change"]["actions"]
                           for r in mutations)
    if new_distribution and any(r["type"] in ("aws_acm_certificate", "aws_acm_certificate_validation")
                                for r in mutations):
        raise ValueError("Apply the separately approved ACM validation plan before provisioning hosting.")
    if new_distribution and any(r["type"] == "aws_cloudwatch_log_delivery_source" for r in mutations):
        raise ValueError("Approve the separate plan-site and enrol the generated distribution before enabling v2 logs.")
    if new_distribution:
        ensure_separate_edge()
    for change in mutations:
        if change["type"] != "cloudflare_dns_record" or change["mode"] != "managed":
            continue
        state = change["change"]
        if state["actions"] == ["no-op"]:
            continue
        names = {(state.get(k) or {}).get("name") for k in ("before", "after")}
        if change["name"] == "site" or names & {"confluxor.io", "www.confluxor.io"}:
            raise ValueError("Use the approved staged traffic transaction for website routing, then import the resulting records.")
    for change in mutations:
        if change["change"]["actions"] not in (["create"], ["update"]):
            raise ValueError("Plan contains deletion, replacement or another unsupported action. Review separately.")
    return document


def backend(args):
    if not args.state_bucket or not re.fullmatch(r"[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]", args.state_bucket):
        raise ValueError("Supply the dedicated approved state bucket name.")
    key_arn = os.environ.get("TFSTATE_KMS_KEY_ARN", "")
    expected = rf"arn:aws:kms:{re.escape(args.region)}:{re.escape(args.aws_account)}:key/[a-f0-9]{{8}}(?:-[a-f0-9]{{4}}){{3}}-[a-f0-9]{{12}}"
    if not re.fullmatch(expected, key_arn):
        raise ValueError("Set TFSTATE_KMS_KEY_ARN to the bootstrap state key ARN for this account and region.")
    return ["-backend-config=" + setting for setting in [
        f"bucket={args.state_bucket}", f"key={KEYS[args.root]}", f"region={args.region}", f"kms_key_id={key_arn}",
        f'allowed_account_ids=["{args.aws_account}"]',
    ]]


def verify_bucket_owner(args):
    subprocess.run(["aws", "s3api", "list-objects-v2", "--bucket", args.state_bucket,
                    "--expected-bucket-owner", args.aws_account, "--region", args.region,
                    "--prefix", KEYS[args.root], "--no-paginate"],
                   check=True, stdout=subprocess.DEVNULL)


def check_operator_environment(root):
    if any(key.startswith(("TF_VAR_", "TF_CLI_ARGS")) for key in os.environ):
        raise ValueError("Clear implicit Terraform variables and CLI arguments before using the reviewed plan workflow.")
    if os.environ.get("TF_DATA_DIR") or os.environ.get("TF_WORKSPACE", "default") != "default":
        raise ValueError("Use the website root's default Terraform data directory and workspace.")
    workspace = root / ".terraform/environment"
    if workspace.is_file() and workspace.read_text().strip() != "default":
        raise ValueError("The selected workspace differs from the website's default workspace.")
    if any(p.name in {"terraform.tfvars", "terraform.tfvars.json"} or
           p.name.endswith((".auto.tfvars", ".auto.tfvars.json")) for p in root.iterdir()):
        raise ValueError("Remove automatically loaded variables from the root and supply a private --vars file.")


def check_website_holders(root, inputs, account):
    role = f"arn:aws:iam::{account}:role/confluxor-website-"
    holders = {"audit_reader_roles": {role + "audit-role"}}
    if root == "bootstrap":
        holders.update({
            "state_access_roles": {role + "infrastructure-role", role + "recovery-role"},
            "audit_key_admin_roles": {role + "key-custodian-role"},
        })
    if any(set(inputs.get(field, [])) != expected for field, expected in holders.items()):
        raise ValueError("Private Terraform variables must use the dedicated website role for each authority.")


def require_website_session(account):
    spec = importlib.util.spec_from_file_location("website_profile", BASE / "iam/website_profile.py")
    profile = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(profile)
    profile.require_session(account)


def verify_cloudflare(account, zone_id):
    spec = importlib.util.spec_from_file_location("cloudflare_preflight", BASE / "tools/cloudflare_preflight.py")
    preflight = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(preflight)
    preflight.verify(account, zone_id)


def run(args):
    root = ROOTS[args.root]
    check_operator_environment(root)
    if not re.fullmatch(r"[0-9]{12}", args.aws_account):
        raise ValueError("Expected the approved AWS account.")
    if args.operation in PLAN_TARGETS and args.root != "production":
        raise ValueError("Certificate and site targets belong to the production root.")
    if args.operation in PLAN_MODES:
        spec = importlib.util.spec_from_file_location("validate_inputs", BASE / "tools/validate_inputs.py")
        validator = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(validator)
        inputs = validator.validate_inputs(args.root, args.vars, args.aws_account, args.region)
        if args.root != "zone":
            check_website_holders(args.root, inputs, args.aws_account)
        if args.root in {"zone", "production"}:
            verify_cloudflare(inputs.get("cloudflare_account_id", inputs.get("account_id")), inputs["zone_id"])
    bootstrap_remote = root / "backend.local.tf"
    if args.operation in {"migrate-bootstrap", "attach-bootstrap"}:
        if args.root != "bootstrap":
            raise ValueError("This operation is only for the bootstrap state.")
        if args.operation == "migrate-bootstrap" and not (root/"terraform.tfstate").is_file():
            raise ValueError("Existing bootstrap state must be present and backed up before migration.")
        if args.operation == "attach-bootstrap" and (root/"terraform.tfstate").is_file():
            raise ValueError("A local state is present. Review and migrate it first.")
        settings = backend(args)
        require_website_session(args.aws_account)
        verify_bucket_owner(args)
        body = 'terraform {\n  backend "s3" {\n    use_lockfile = true\n    encrypt = true\n  }\n}\n'
        if bootstrap_remote.exists() and bootstrap_remote.read_text() != body:
            raise ValueError("Existing backend file differs from expected contents.")
        bootstrap_remote.write_text(body)
        mode = "-migrate-state" if args.operation == "migrate-bootstrap" else "-reconfigure"
        terraform(root, "init", mode, "-lockfile=readonly", *settings)
        return
    remote = args.root != "bootstrap" or bootstrap_remote.exists()
    if not remote and args.state_bucket:
        raise ValueError("Attach or migrate bootstrap before using remote state.")
    settings = backend(args) if remote else []
    plan = args.plan.resolve()
    if args.operation == "apply" and hashlib.sha256(plan.read_bytes()).hexdigest() != args.owner_approved_sha256:
        raise ValueError("The plan differs from the explicitly approved digest.")
    require_website_session(args.aws_account)
    if remote:
        verify_bucket_owner(args)
    terraform(root, "init", "-input=false", "-lockfile=readonly", *settings)
    if args.operation in PLAN_MODES:
        if plan.exists():
            raise ValueError("Choose a new private plan path.")
        plan.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
        variables = [f"-var-file={args.vars.resolve()}"]
        if args.root != "zone":
            variables.append(f"-var=account_id={args.aws_account}")
        if args.operation in PLAN_TARGETS:
            variables.append(f"-target={PLAN_TARGETS[args.operation]}")
        terraform(root, "plan", "-input=false", "-lock-timeout=2m", f"-out={plan}", *variables)
        check_traffic_plan(root, plan)
        print("Review privately with terraform show. Plan SHA-256", hashlib.sha256(plan.read_bytes()).hexdigest())
        return
    actual = hashlib.sha256(plan.read_bytes()).hexdigest()
    if actual != args.owner_approved_sha256:
        raise ValueError("The plan differs from the explicitly approved digest.")
    document = check_traffic_plan(root, plan)
    spec = importlib.util.spec_from_file_location("kms_plan_guard", BASE / "tools/kms_plan_guard.py")
    kms = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(kms)
    kms.guard(document, args.root, plan, root / ".terraform.lock.hcl", args.key_enrollment)
    terraform(root, "apply", "-input=false", "-lock-timeout=2m", str(plan))


def main():
    os.umask(0o077)
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_subparsers(dest="operation", required=True)
    for mode in ("plan", *PLAN_TARGETS, "apply", "migrate-bootstrap", "attach-bootstrap"):
        sub = modes.add_parser(mode)
        sub.add_argument("root", choices=ROOTS)
        sub.add_argument("--aws-account", required=True)
        sub.add_argument("--state-bucket")
        sub.add_argument("--region", default="eu-west-2")
        if mode in PLAN_MODES | {"apply"}:
            sub.add_argument("--plan", required=True, type=Path)
        if mode in PLAN_MODES:
            sub.add_argument("--vars", required=True, type=Path)
        if mode == "apply":
            sub.add_argument("--owner-approved-sha256", required=True)
            sub.add_argument("--key-enrollment", type=Path, help="Private custody enrollment required for import defaults")
    try:
        run(parser.parse_args())
    except (OSError, ValueError, subprocess.CalledProcessError) as err:
        sys.exit(str(err))


if __name__ == "__main__":
    main()
