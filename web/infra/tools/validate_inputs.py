"""Validate private website Terraform variables offline before a provider or backend is contacted."""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile

REQUIRED = {
    "bootstrap": {"account_id", "bucket_name", "prefix", "state_access_roles",
                  "audit_key_admin_roles", "audit_reader_roles", "notification_email"},
    "zone": {"account_id", "zone_id"},
    "production": {"account_id", "cloudflare_account_id", "zone_id", "prefix",
                   "notification_email", "audit_reader_roles"},
}
OPTIONAL = {
    "bootstrap": {"region"},
    "zone": {"domain"},
    "production": {"domain", "region", "budget_usd", "ttl", "manage_site_records", "enable_dnssec",
                   "deployment", "create_github_oidc_provider", "waf_requests_per_five_minutes"},
}


def unique_fields(pairs):
    data = {}
    for key, value in pairs:
        if key in data:
            raise ValueError("Duplicate field in private variable file.")
        data[key] = value
    return data


def load_inputs(path, fields):
    if path.name.endswith(".json"):
        try:
            return json.loads(path.read_text(), object_pairs_hook=unique_fields)
        except json.JSONDecodeError:
            raise ValueError("Private variable file contains invalid JSON.") from None
    # Use Terraform's own HCL parser. The scratch root has no providers, backend or state.
    with tempfile.TemporaryDirectory() as directory:
        schema = "".join(f'variable "{key}" {{\n  default = null\n}}\n' for key in sorted(fields))
        Path(directory, "main.tf").write_text(schema)
        expression = "jsonencode({" + ",".join(f"{k}=var.{k}" for k in sorted(fields)) + "})"
        cli_config = Path(directory, "private.tfrc")
        cli_config.write_text("disable_checkpoint = true\n")
        env = {k: os.environ[k] for k in ("PATH", "TMPDIR", "SYSTEMROOT") if k in os.environ}
        env.update(HOME=directory, TF_CLI_CONFIG_FILE=str(cli_config), CHECKPOINT_DISABLE="1")
        result = subprocess.run(
            ["terraform", "console", "-no-color", f"-var-file={path.resolve()}"],
            cwd=directory, input=expression+"\n", text=True, capture_output=True, env=env, check=False,
        )
        if result.returncode or result.stderr.strip():
            raise ValueError("Terraform could not read the private HCL variables without diagnostics.")
        data = json.loads(json.loads(result.stdout))
        return {key: value for key, value in data.items() if value is not None}


def validate_deployment(deployment):
    # The manual publisher is a person. Ownership of this repository belongs to an organisation.
    identity = {
        "owner_actor_id": "635129",
        "repository_owner_id": "373548068",
        "repository_id": "1481393647",
        "repository_name": "confluxor",
        "controller_branch": "main",
    }
    if (not isinstance(deployment, dict) or deployment.keys() != identity.keys() | {"controller_sha"}
            or any(deployment[key] != value for key, value in identity.items())
            or not isinstance(deployment["controller_sha"], str)
            or not re.fullmatch(r"[0-9a-f]{40}", deployment["controller_sha"])):
        raise ValueError("Check deployment identity and the approved website-delivery.yml commit.")


def validate_inputs(root_name, vars_path, aws_account, region):
    if (root_name not in REQUIRED or not re.fullmatch(r"[0-9]{12}", aws_account)
            or aws_account == "0"*12 or region != "eu-west-2"):
        raise ValueError("Select the approved website root, AWS account and London region.")
    fields = REQUIRED[root_name] | OPTIONAL[root_name]
    data = load_inputs(Path(vars_path), fields)
    if not isinstance(data, dict) or data.keys() - fields:
        raise ValueError("Private variables contain unsupported fields for this Terraform root.")
    missing = sorted(REQUIRED[root_name] - data.keys())
    if missing:
        raise ValueError("Missing private input fields: " + ", ".join(missing))

    def require(condition, field):
        if not condition:
            raise ValueError(f"Check private input '{field}' against the approved website configuration.")

    def matches(pattern, value):
        return isinstance(value, str) and bool(re.fullmatch(pattern, value))

    def check_cf_id(key):
        require(matches(r"[a-f0-9]{32}", data[key]) and data[key] != "0"*32, key)

    require(data.get("domain", "confluxor.io") == "confluxor.io", "domain")
    if root_name == "zone":
        check_cf_id("account_id")
        check_cf_id("zone_id")
        return data
    require(data["account_id"] == aws_account, "account_id")
    require(data.get("region", region) == region, "region")
    prefix = data["prefix"]
    require(matches(r"[a-z][a-z0-9-]{3,35}[a-z0-9]", prefix) and not prefix.startswith("replace-with-"), "prefix")
    mailbox = data["notification_email"]
    require(matches(r"[^\s@]+@[^\s@]+\.[^\s@]+", mailbox) and not mailbox.lower().endswith(".invalid"), "notification_email")
    role_pattern = rf"arn:aws:iam::{aws_account}:role/[a-zA-Z0-9+=,.@_/-]+"
    deploy_role = f"arn:aws:iam::{aws_account}:role/{prefix}-deployment-role"
    for key in ("state_access_roles", "audit_key_admin_roles", "audit_reader_roles"):
        if key in data:
            roles = data[key]
            require(isinstance(roles, list) and roles and all(matches(role_pattern, r) for r in roles)
                    and len(roles) == len(set(roles)) and deploy_role not in roles, key)
    if root_name == "bootstrap":
        bucket = data["bucket_name"]
        require(matches(r"[a-z0-9][a-z0-9-]{1,55}[a-z0-9]", bucket) and not bucket.startswith("replace-with-"), "bucket_name")
        require(set(data["audit_reader_roles"]).isdisjoint(data["audit_key_admin_roles"]), "audit_reader_roles")
        return data

    check_cf_id("cloudflare_account_id")
    check_cf_id("zone_id")
    require(data.get("budget_usd", 75) == 75, "budget_usd")
    for key, default, lower, upper in (("ttl", 300, 60, 86400), ("waf_requests_per_five_minutes", 2000, 10, 2000000000)):
        value = data.get(key, default)
        require(type(value) is int and lower <= value <= upper, key)
    for key in ("enable_dnssec", "manage_site_records", "create_github_oidc_provider"):
        require(type(data.get(key, False)) is bool, key)
    require(data.get("create_github_oidc_provider", False) is False, "create_github_oidc_provider")
    deployment = data.get("deployment")
    if deployment is not None:
        validate_deployment(deployment)
    return data


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", choices=REQUIRED)
    parser.add_argument("--vars", type=Path, required=True)
    parser.add_argument("--aws-account", required=True)
    parser.add_argument("--region", default="eu-west-2")
    args = parser.parse_args()
    try:
        validate_inputs(args.root, args.vars, args.aws_account, args.region)
    except (ValueError, OSError) as exc:
        parser.exit(1, f"{exc}\n")
    print("Private input validation passed. No cloud or DNS requests were made.")
